package com.aegis.node

import android.Manifest
import android.app.Activity
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.SystemClock
import android.service.voice.VoiceInteractionService
import android.view.View
import android.view.ViewGroup
import android.webkit.WebView
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** Actual bundled WebView -> Tauri ACL -> Rust -> JNI -> Android state, including R8 APKs. */
@RunWith(AndroidJUnit4::class)
class NodeHandsFreeStateIpcTest {
    private val instrumentation=InstrumentationRegistry.getInstrumentation()
    private val context=instrumentation.targetContext
    private fun find(view:View):WebView? {
        if(view is WebView)return view
        if(view is ViewGroup)for(i in 0 until view.childCount)find(view.getChildAt(i))?.let{return it}
        return null
    }
    private fun evaluate(view:WebView,script:String):String {
        val done=CountDownLatch(1);var result="null"
        instrumentation.runOnMainSync{view.evaluateJavascript(script){result=it;done.countDown()}}
        check(done.await(10,TimeUnit.SECONDS)){"hands_free_webview_callback_timeout"}
        return result
    }
    private fun invokeObject(view:WebView,command:String,args:String):JSONObject {
        // Call only the distributed API. Do not replace invoke, permission checks or native state.
        evaluate(view,"window.__aegisHandsFreeStateTest=null;window.__TAURI_INTERNALS__.invoke('$command',$args).then(function(value){window.__aegisHandsFreeStateTest={ok:true,value:value};}).catch(function(){window.__aegisHandsFreeStateTest={ok:false};});null")
        val until=SystemClock.elapsedRealtime()+15000
        while(SystemClock.elapsedRealtime()<until) {
            val raw=evaluate(view,"window.__aegisHandsFreeStateTest")
            if(raw!="null") {
                val response=JSONObject(raw)
                assertTrue("hands_free_real_ipc_must_be_authorized",response.getBoolean("ok"))
                return response.getJSONObject("value")
            }
            SystemClock.sleep(50)
        }
        error("hands_free_real_ipc_timeout")
    }
    private fun state(view:WebView,operation:String="state"):JSONObject =
        invokeObject(view,"node_hands_free","{operation:'$operation'}")
    private fun providerMajor():Int = if(Build.VERSION.SDK_INT>=26)
        WebView.getCurrentWebViewPackage()?.versionName?.substringBefore('.')?.toIntOrNull()?:-1
    else -1
    private fun uiDiagnostics(view:WebView):String {
        // Report only the provider major version and fixed DOM/capability flags.
        // No arbitrary page text, URL, conversation, user agent or logcat is printed.
        val providerMajor=providerMajor()
        val dom=evaluate(view,"""
            (function(){
                var root=document.getElementById('app');
                var engine=navigator.userAgent.match(/Chrome\/([0-9]+)/);
                return {
                    engineMajor:engine?Number(engine[1]):-1,
                    readyState:document.readyState,
                    appPresent:!!root,
                    appMounted:!!root&&root.hasAttribute('data-v-app'),
                    appChildren:root?root.children.length:-1,
                    appHasText:!!root&&!!root.textContent.trim(),
                    backendRejected:!!root&&root.textContent==='URL do backend inválida. Verifique AEGIS_NODE_API_BASE_URL.',
                    moduleScripts:document.querySelectorAll('script[type="module"]').length,
                    resizeObserver:typeof ResizeObserver==='function',
                    intersectionObserver:typeof IntersectionObserver==='function',
                    abortController:typeof AbortController==='function',
                    mediaQueryEvents:typeof matchMedia('(min-width: 0px)').addEventListener==='function',
                    arrayAt:typeof Array.prototype.at==='function',
                    objectHasOwn:typeof Object.hasOwn==='function',
                    vueMount:!!document.querySelector('.app-shell')
                };
            })()
        """.trimIndent())
        return "providerMajor=$providerMajor dom=$dom"
    }
    private fun waitFor(view:WebView,script:String,phase:String,diagnoseUi:Boolean=false) {
        val deadline=SystemClock.elapsedRealtime()+15000
        while(evaluate(view,script)!="true") {
            check(SystemClock.elapsedRealtime()<deadline) {
                if(diagnoseUi) "$phase ${uiDiagnostics(view)}" else phase
            };SystemClock.sleep(50)
        }
    }
    @Test fun initialSetupStateIsReachableWithoutModelMicrophoneRoleOrBackend() {
        // Host runner restricts this to a disposable emulator and revokes microphone before launch.
        assertFalse("fixture_requires_no_model",java.io.File(context.filesDir,"hands-free/aegis.int8.tflite").exists())
        assertFalse("fixture_requires_disabled_hands_free",context.getSharedPreferences("aegis-hands-free-v1",0).getBoolean("enabled",false))
        assertEquals(PackageManager.PERMISSION_DENIED,context.checkSelfPermission(Manifest.permission.RECORD_AUDIO))
        assertFalse(VoiceInteractionService.isActiveService(context,ComponentName(context,"com.aegis.node.NodeVoiceInteractionService")))
        val scenario=ActivityScenario.launch<Activity>(Intent().setClassName(context.packageName,"com.aegis.node.MainActivity").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        var webview:WebView?=null
        val deadline=SystemClock.elapsedRealtime()+30000
        while(webview==null && SystemClock.elapsedRealtime()<deadline) {
            scenario.onActivity{activity->webview=find(activity.window.decorView)}
            if(webview==null)SystemClock.sleep(100)
        }
        val view=checkNotNull(webview){"hands_free_real_webview_missing"}
        while(evaluate(view,"Boolean(window.__TAURI_INTERNALS__ && window.__TAURI_INTERNALS__.invoke)")!="true") {
            check(SystemClock.elapsedRealtime()<deadline){"hands_free_real_ipc_bootstrap_timeout"};SystemClock.sleep(100)
        }
        // The same distributed ACL/JNI path also exposes only replayable invalidations,
        // before microphone permission, model import, pairing or assistant activation.
        val changes=state(view,"conversationChanges")
        assertEquals(2,changes.length())
        val generation=changes.getString("generation")
        assertEquals(generation,java.util.UUID.fromString(generation).toString())
        assertEquals(0,changes.getJSONArray("changes").length())
        assertFalse(changes.has("credential"));assertFalse(changes.has("transcript"));assertFalse(changes.has("audio"))
        val runtime=invokeObject(view,"runtime_info","{}")
        assertEquals("android",runtime.getString("platform"))
        assertFalse("hands_free_fixture_backend_configuration_missing",runtime.isNull("backendUrl"))
        assertFalse("hands_free_fixture_backend_configuration_empty",runtime.getString("backendUrl").isBlank())
        repeat(2) {
            val result=state(view)
            for(key in listOf("enabled","assistantSelected","permissionGranted","modelReady","captureConfirmed"))
                assertFalse("initial_setup_flag_$key",result.getBoolean(key))
            assertTrue(result.getString("status").isNotBlank())
            assertTrue(result.getString("message").isNotBlank())
            // A fresh installation has no private model bytes. Identity describes the
            // installed package only, not the historical baseline supported by the importer.
            // Require each field to be explicitly null (absent keys are a broken contract).
            for(key in listOf("modelName","modelVersion","modelSha256")) {
                assertTrue("initial_setup_model_identity_missing_$key",result.has(key))
                assertTrue("initial_setup_model_identity_not_null_$key",result.isNull(key))
            }
        }
        val major=providerMajor()
        assertTrue("hands_free_webview_provider_version_unavailable",major>0)
        android.util.Log.i("AegisNodeNativeTest","phase=hands_free_webview_provider_major version=$major")
        android.util.Log.i("AegisNodeNativeTest","phase=hands_free_real_ipc_initial_state errorType=Checkpoint")
        if(major<107) {
            // The stock API 26 CI image runs WebView 69, below the Vite 7
            // bundle target. Require visible guidance, not a blank page or a
            // successful timeout; all the real native IPC assertions above ran.
            waitFor(view,"(function(){var n=document.getElementById('aegis-webview-unsupported');return Boolean(n && !n.hidden && n.getClientRects().length && getComputedStyle(n).visibility==='visible' && document.getElementById('app').getAttribute('data-aegis-webview-unsupported')==='true');})()","hands_free_unsupported_webview_warning_timeout",diagnoseUi=true)
            assertEquals("true",evaluate(view,"(function(){var n=document.getElementById('aegis-webview-unsupported');return n.getAttribute('role')==='alert' && n.textContent.indexOf('Atualize o Android System WebView')>=0 && n.textContent.indexOf('reabra a Aegis')>=0 && !document.querySelector('.app-shell');})()"))
            assertEquals(PackageManager.PERMISSION_DENIED,context.checkSelfPermission(Manifest.permission.RECORD_AUDIO))
            assertFalse(context.getSharedPreferences("aegis-hands-free-v1",0).getBoolean("enabled",false))
            android.util.Log.i("AegisNodeNativeTest","phase=hands_free_unsupported_webview_warning errorType=Checkpoint")
            return
        }
        waitFor(view,"Boolean(document.querySelector('button[aria-label=\"Abrir histórico\"]') || document.querySelector('.global-settings-trigger'))","hands_free_real_ui_bootstrap_timeout",diagnoseUi=true)
        assertEquals("true",evaluate(view,"(function(){var n=document.getElementById('aegis-webview-unsupported');return !n || n.hidden;})()"))
        evaluate(view,"var button=document.querySelector('button[aria-label=\"Abrir histórico\"]');if(button)button.click();null")
        waitFor(view,"Boolean(document.querySelector('.global-settings-trigger'))","hands_free_real_settings_trigger_timeout")
        evaluate(view,"document.querySelector('.global-settings-trigger').click();null")
        waitFor(view,"Boolean(document.querySelector('.settings-dialog[open]'))","hands_free_real_settings_dialog_timeout")
        evaluate(view,"Array.from(document.querySelectorAll('.settings-navigation button')).find(function(b){return b.textContent.trim()==='Áudio e voz';}).click();null")
        val handsFreePanel = """section[aria-labelledby="hands-free-title"]"""
        waitFor(view,"Boolean(document.querySelector('$handsFreePanel input[type=checkbox]:enabled'))","hands_free_real_settings_state_timeout")
        val controls=JSONObject(evaluate(view,"(function(){var e=document.querySelector('$handsFreePanel');return {labels:Array.from(e.querySelectorAll('button')).filter(function(b){return !b.disabled;}).map(function(b){return b.textContent.trim();}),checked:e.querySelector('input[type=checkbox]').checked,error:Boolean(e.querySelector('[role=alert]')),loading:e.textContent.includes('Consultando escuta…')};})()"))
        val labels=controls.getJSONArray("labels")
        for(label in listOf("Importar modelo privado","Permitir microfone","Selecionar assistente no Android","Atualizar estado"))
            assertTrue("initial_setup_control_missing: $label",(0 until labels.length()).any{labels.getString(it)==label})
        assertFalse(controls.getBoolean("checked"));assertFalse(controls.getBoolean("error"));assertFalse(controls.getBoolean("loading"))
        assertEquals(PackageManager.PERMISSION_DENIED,context.checkSelfPermission(Manifest.permission.RECORD_AUDIO))
        assertFalse(context.getSharedPreferences("aegis-hands-free-v1",0).getBoolean("enabled",false))
        android.util.Log.i("AegisNodeNativeTest","phase=hands_free_real_setup_ui errorType=Checkpoint")
        // Tao exits when its final Activity is destroyed. The host force-stops after results,
        // with waitForActivitiesToComplete=false, as in the existing live WebView tests.
    }
}
