# Add project specific ProGuard rules here.
# You can control the set of applied configuration files using the
# proguardFiles setting in build.gradle.
#
# For more details, see
#   http://developer.android.com/guide/developing/tools/proguard.html

# If your project uses WebView with JS, uncomment the following
# and specify the fully qualified class name to the JavaScript interface
# class:
#-keepclassmembers class fqcn.of.javascript.interface.for.webview {
#   public *;
#}

# Uncomment this to preserve the line number information for
# debugging stack traces.
#-keepattributes SourceFile,LineNumberTable

# If you keep the line number information, uncomment this to
# hide the original source file name.
#-renamesourcefileattribute SourceFile
# Fixed native JNI entrypoints; no broad keep for tests or generic reflection.
-keepclassmembers class com.aegis.node.MainActivity {
  public java.lang.String settingsOpen(java.lang.String);
  public java.lang.String hideKeyboard(java.lang.String);
  public java.lang.String answerView(java.lang.String);
  public java.lang.String readVisibility(java.lang.String);
  public java.lang.String canAnnounceReminder(java.lang.String);
  public java.lang.String reminderReadiness(java.lang.String);
  public java.lang.String nodeActionState(java.lang.String);
  public java.lang.String consumeReminderOpen(java.lang.String);
}
# Android components instantiated by framework / WorkManager names persisted across process death.
-keepnames class com.aegis.node.NodeSyncWorker
-keepnames class com.aegis.node.NodeWakeDatasetWorker
-keepnames class com.aegis.node.NodeLocationWorker
-keepnames class com.aegis.node.NodeHomeObservationWorker
-keepnames class com.aegis.node.NodeGeoConfirmWorker
-keepnames class com.aegis.node.NodeGeofenceRestoreWorker
-keepnames class com.aegis.node.NodeGeofenceReportWorker
-keepnames class com.aegis.node.NodeWithdrawalReceiptWorker
-keepnames class com.aegis.node.NodeWidgetFetchWorker
-keepnames class com.aegis.node.NodeWidgetShoppingWorker
# Public SDK message construction used by the independent framework harness;
# preserve this constructor only, with no product test entrypoint or broad SDK keep.
-keepclassmembers class com.google.firebase.messaging.RemoteMessage {
  public <init>(android.os.Bundle);
}
-keepclassmembers class com.aegis.node.NodeNotificationsPlugin {
 @app.tauri.annotation.Command <methods>;
 @app.tauri.annotation.PermissionCallback <methods>;
}

# Closed hands-free JNI bridge and system assistant metadata retain exact class/method names.
-keepclassmembers class com.aegis.node.MainActivity {
  public java.lang.String handsFreeState(java.lang.String);
  public java.lang.String conversationChanges(java.lang.String);
  public java.lang.String handsFreeConfigure(java.lang.String);
  public java.lang.String handsFreeBatteryStart(java.lang.String);
  public java.lang.String handsFreeBatteryFinish(java.lang.String);
  public java.lang.String handsFreeBatteryAutoStart(java.lang.String);
  public java.lang.String handsFreeBatteryAutoCancel(java.lang.String);
  public java.lang.String handsFreeCollectionConfigure(java.lang.String);
  public java.lang.String handsFreeCollectionDelete(java.lang.String);
  public java.lang.String handsFreeManualAcquire(java.lang.String);
  public java.lang.String handsFreeManualRelease(java.lang.String);
  public java.lang.String handsFreeCancel(java.lang.String);
  public java.lang.String handsFreeMusicTestState(java.lang.String);
  public java.lang.String handsFreeMusicTestStart(java.lang.String);
  public java.lang.String handsFreeMusicTestAnswer(java.lang.String);
  public java.lang.String handsFreeMusicTestStop(java.lang.String);
  public java.lang.String handsFreeMusicTestRecord(java.lang.String);
  public java.lang.String handsFreeMusicTestRecordEnd(java.lang.String);
  public java.lang.String handsFreeMusicTestSend(java.lang.String);
  public java.lang.String handsFreeCallRecordState(java.lang.String);
  public java.lang.String handsFreeCallRecordStart(java.lang.String);
  public java.lang.String handsFreeCallRecordPause(java.lang.String);
  public java.lang.String handsFreeCallRecordEnd(java.lang.String);
  public java.lang.String handsFreeCallRecordList(java.lang.String);
  public java.lang.String handsFreeCallRecordClip(java.lang.String);
  public java.lang.String handsFreeCallRecordDiscard(java.lang.String);
  public java.lang.String handsFreeCallRecordSend(java.lang.String);
  public java.lang.String handsFreeEchoTestState(java.lang.String);
  public java.lang.String handsFreeEchoTestStart(java.lang.String);
  public java.lang.String handsFreeEchoTestPause(java.lang.String);
  public java.lang.String handsFreeEchoTestEnd(java.lang.String);
  public java.lang.String handsFreeEchoTestList(java.lang.String);
  public java.lang.String handsFreeEchoTestClip(java.lang.String);
  public java.lang.String handsFreeEchoTestDiscard(java.lang.String);
  public java.lang.String handsFreeEchoTestSend(java.lang.String);
}
-keep class com.aegis.node.MicroWakeWordNative { *; }
-keep class com.aegis.node.HandsFreeSpeechVadNative { *; }
-keep class com.aegis.node.HandsFreeEchoNative { *; }
-keepnames class com.aegis.node.NodeVoiceInteractionService
-keepnames class com.aegis.node.NodeVoiceInteractionSessionService
-keepnames class com.aegis.node.NodeRecognitionService
-keepclassmembers class com.aegis.node.NodeNotificationsPlugin {
 @app.tauri.annotation.ActivityCallback <methods>;
}

# ONNX JNI reflects Java names and members; preserve them in the minified APK.
-keep class ai.onnxruntime.** { *; }
