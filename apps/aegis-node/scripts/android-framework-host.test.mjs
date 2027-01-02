// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {adbFailure,frameworkCleanup,waitForAndroidFrameworkReady,ensureAndroidFrameworkRoot,AdbOperationError,handsFreeWebViewEvidence} from './android-framework-host.mjs';

test('hands-free always requires real native IPC and the matching visible UI evidence',()=>{
  const ipc='phase=hands_free_real_ipc_initial_state errorType=Checkpoint';
  const warning='phase=hands_free_unsupported_webview_warning errorType=Checkpoint';
  const setup='phase=hands_free_real_setup_ui errorType=Checkpoint';
  const version=major=>`phase=hands_free_webview_provider_major version=${major}`;
  assert.deepEqual(handsFreeWebViewEvidence([version(69),ipc,warning].join('\n')),{providerMajor:69,expected:'hands_free_unsupported_webview_warning',present:['hands_free_real_ipc_initial_state','hands_free_unsupported_webview_warning']});
  for(const major of [107,140])assert.equal(handsFreeWebViewEvidence([version(major),ipc,setup].join('\n')).expected,'hands_free_real_setup_ui');
  for(const invalid of [[version(69),warning],[version(69),ipc],[version(69),ipc,setup],[version(140),ipc,warning],[version(140),ipc,setup,warning],[version(69),version(140),ipc,setup],[ipc,setup]])
    assert.throws(()=>handsFreeWebViewEvidence(invalid.join('\n')),/hands_free_webview_/);
});

test('real concurrent reminder database checkpoint survives emulator reboot and remains mandatory',()=>{
  const host=readFileSync(new URL('./android-notification-framework.mjs',import.meta.url),'utf8').replace(/\r\n/g,'\n');
  const executed=host.indexOf("instrumentation('NodeReminderDatabaseConcurrencyFrameworkTest');");
  const collected=host.indexOf("preservedCheckpoints.add('reminder_database_concurrent_open');");
  const reboot=host.indexOf("run(['reboot']);");
  assert.ok(executed>0 && executed<collected && collected<reboot,'Read and preserve evidence before any real reboot');
  assert.match(host.slice(executed,collected),/const databasePhase='phase=reminder_database_concurrent_open errorType=Checkpoint';[\s\S]+assert\(run\(\['logcat','-d','-v','raw','-s','AegisNodeNativeTest:I','\*:S'\]\)\.split\(\/\\r\?\\n\/\)\.includes\(databasePhase\)/);
  assert.match(host,/crash\+='\\n'\+\[\.\.\.preservedCheckpoints\]\.map\(phase=>`AegisNodeNativeTest phase=\$\{phase\} errorType=Checkpoint`\)\.join\('\\n'\)/);
  const loops=[...host.matchAll(/for\(const phase of \[([^\]]*)\]\)if\(crash\.includes\(`phase=\$\{phase\} errorType=Checkpoint`\)\) \{([\s\S]*?)\n  \}/g)];
  assert.ok(loops.some(([,names,body])=>names.includes("'reminder_database_concurrent_open'")&&body.includes('phases.add(phase)')),'Closed final checkpoint parser must recognize the preserved phase');
  assert.match(host,/if\(!primaryError\) \{[\s\S]+assert\(phases\.has\('reminder_database_concurrent_open'\)/);
});

test('adb failures expose only a closed operation and reason',()=>{
  const secret='private-token /private/device/path fixture-node-id';
  const error=adbFailure(['shell','pm','grant',secret],{status:1,stdout:secret,stderr:`device offline ${secret}`});
  assert.equal(error.message,'adb_failed operation=package_manager reason=connection_unavailable');
  assert(!JSON.stringify(error).includes(secret));assert(!error.stack.includes(secret));
  assert.equal(adbFailure(['shell',secret],{status:null,error:{code:'ETIMEDOUT',message:secret}}).message,'adb_failed operation=shell reason=timeout');
});

test('failed cleanup preserves the primary error and continues safe diagnostics',()=>{
  const primary=Error('original_fixed_test_failure');const emitted=[];let diagnostics=false;
  const cleanup=frameworkCleanup(primary,value=>emitted.push(value));
  cleanup.attempt('restore_permission',()=>{throw new AdbOperationError('package_manager','connection_unavailable');});
  cleanup.attempt('safe_diagnostics',()=>{diagnostics=true;});
  cleanup.attempt('force_stop',()=>{throw new AdbOperationError('force_stop','timeout');});
  assert.doesNotThrow(()=>cleanup.finish());assert(diagnostics);
  assert.deepEqual(emitted,['phase=framework_cleanup operation=restore_permission reason=connection_unavailable','phase=framework_cleanup operation=force_stop reason=timeout']);
  const soleFailure=frameworkCleanup(undefined,()=>{});soleFailure.attempt('force_stop',()=>{throw Error('private cleanup failure');});
  assert.throws(()=>soleFailure.finish(),{message:'framework_cleanup_failed operation=force_stop reason=step_failed'});
});

test('post-root readiness waits for boot and package manager without replaying tests',async()=>{
  let clock=0;let packages=0;const operations=[];
  await waitForAndroidFrameworkReady(args=>{
    operations.push(args.slice(0,3).join(':'));
    if(args[1]==='getprop')return '1\n';
    if(++packages===1)throw new AdbOperationError('package_manager','framework_unavailable');
    return 'package:/private/test/apk/path\n';
  },{timeoutMs:5000,now:()=>clock,sleep:async ms=>{clock+=ms;}});
  assert.equal(packages,2);assert.equal(clock,1000);
  assert(operations.every(operation=>operation==='shell:getprop:sys.boot_completed'||operation==='shell:pm:path'));
});

test('readiness timeout stays bounded and does not disclose package output',async()=>{
  let clock=0;
  await assert.rejects(waitForAndroidFrameworkReady(()=>{throw Error('secret stdout/stderr');},{timeoutMs:2000,now:()=>clock,sleep:async ms=>{clock+=ms;}}),{message:'adb_failed operation=framework_readiness reason=timeout'});
  assert.equal(clock,2000);
});

test('root applied before a closed adb connection is verified without repeating root',async()=>{
  let clock=0,rooted=false,roots=0,disconnects=0,packages=0;
  await ensureAndroidFrameworkRoot(args=>{
    if(args[0]==='root') {
      roots++;rooted=true;disconnects=1;
      throw new AdbOperationError('root','connection_unavailable');
    }
    if(args[1]==='getprop') {
      if(disconnects-->0)throw new AdbOperationError('boot_state','connection_unavailable');
      return '1\n';
    }
    if(args[1]==='pm'){packages++;return 'package:/private/apk/path\n';}
    if(args[1]==='id')return rooted?'0\n':'2000\n';
    assert.fail('Unexpected operation');
  },{timeoutMs:60000,now:()=>clock,sleep:async ms=>{clock+=ms;}});
  assert.equal(roots,1);assert.equal(packages,2);assert.equal(clock,1000);
});

test('root not applied permits at most one extra root command within the shared budget',async()=>{
  for(const appliesOnRetry of [true,false]) {
    let clock=0,roots=0;
    const attempt=ensureAndroidFrameworkRoot(args=>{
      if(args[0]==='root'){roots++;clock+=10000;return 'restarting adbd as root\n';}
      if(args[1]==='getprop')return '1\n';
      if(args[1]==='pm')return 'package:/private/apk/path\n';
      if(args[1]==='id')return appliesOnRetry&&roots===2?'0\n':'2000\n';
      assert.fail('Unexpected operation');
    },{timeoutMs:60000,now:()=>clock,sleep:async ms=>{clock+=ms;}});
    if(appliesOnRetry)await attempt;
    else await assert.rejects(attempt,{message:'adb_failed operation=root_verification reason=root_not_applied'});
    assert.equal(roots,2);assert(clock<=60000);
  }
});

test('permanent root denial fails immediately without a retry or exposing output',async()=>{
  let roots=0;
  await assert.rejects(ensureAndroidFrameworkRoot(args=>{
    if(args[0]==='root'){roots++;return 'adbd cannot run as root in production builds private-output\n';}
    if(args[1]==='getprop')return '1\n';
    if(args[1]==='pm')return 'package:/private/apk/path\n';
    if(args[1]==='id')return '2000\n';
    assert.fail('Unexpected operation');
  }),{message:'adb_failed operation=root reason=root_denied'});
  assert.equal(roots,1);
  assert.equal(adbFailure(['root'],{status:1,stderr:'adbd cannot run as root private-output'}).message,'adb_failed operation=root reason=root_denied');
});

test('root bootstrap shares one sixty-second budget with late readiness and command restart',async()=>{
  let clock=0,roots=0,ready=false;
  await assert.rejects(ensureAndroidFrameworkRoot((args,timeout)=>{
    if(args[1]==='getprop') {
      if(!ready && clock<59000)throw new AdbOperationError('boot_state','connection_unavailable');
      ready=true;return '1\n';
    }
    if(args[1]==='pm')return 'package:/private/apk/path\n';
    if(args[1]==='id')return '2000\n';
    if(args[0]==='root') {
      roots++;assert.equal(timeout,1000);clock+=timeout;
      throw new AdbOperationError('root','connection_unavailable');
    }
    assert.fail('Unexpected operation');
  },{timeoutMs:60000,now:()=>clock,sleep:async ms=>{clock+=ms;}}),{message:'adb_failed operation=root_bootstrap reason=timeout'});
  assert.equal(clock,60000);assert.equal(roots,1);
});

test('a reminder notification leaves the shade only through its buttons, and a refused button still clears it', () => {
  const actions = readFileSync(new URL('../src-tauri/gen/android/app/src/main/java/com/aegis/node/NodeReminderActions.kt', import.meta.url), 'utf8');
  const buttons = actions.slice(actions.indexOf('fun addButtons'), actions.indexOf('fun enqueue'));
  assert.match(buttons, /builder\.setOngoing\(true\)\.setAutoCancel\(false\)/);
  // Android 14+ allows the swipe: it posts the reminder again, silently, only while it still waits for an answer.
  assert.match(buttons, /SDK_INT>=34\) builder\.setDeleteIntent/);
  const restore = actions.slice(actions.indexOf('fun restore'), actions.indexOf('fun enqueue'));
  assert.match(restore, /if\(!waiting \|\| withdrawn\)return/);
  assert.match(restore, /setSilent\(true\)/);
  const receiver = actions.slice(actions.indexOf('class NodeReminderActionReceiver'));
  assert.match(receiver, /if\(!NodeReminderActions\.enqueue\(context,intent\)\) NotificationManagerCompat\.from\(context\)\s*\.cancel\("reminder:/);
});
