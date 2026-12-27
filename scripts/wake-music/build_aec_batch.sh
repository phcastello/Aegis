#!/bin/sh
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
# Compile the APK's external-media processor (Kotlin, unchanged) with its batch driver, for host replay.
# usage: build_aec_batch.sh REPO OUT_DIR   (needs the locked Gradle cache with Kotlin 2.2.10 jars)
set -e
REPO=$1; OUT=$2; C=$HOME/.gradle/caches/modules-2/files-2.1; V=2.2.10
j() { ls $C/$1/$2/$3/*/*.jar | head -1; }
STD=$(j org.jetbrains.kotlin kotlin-stdlib $V); ANN=$(j org.jetbrains annotations 13.0)
CP=$(j org.jetbrains.kotlin kotlin-compiler-embeddable $V):$STD:$(j org.jetbrains.kotlin kotlin-script-runtime $V):$(j org.jetbrains.kotlin kotlin-daemon-embeddable $V):$(j org.jetbrains.kotlin kotlin-reflect 1.6.10):$(j org.jetbrains.kotlinx kotlinx-coroutines-core-jvm 1.8.0):$ANN
JAVA=${JAVA:-/usr/lib/jvm/java-21-openjdk/bin/java}
J=$REPO/apps/aegis-node/src-tauri/gen/android/app/src/main/java/com/aegis/node
mkdir -p $OUT
$JAVA -cp $CP org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -no-stdlib -no-reflect -jvm-target 1.8 -classpath $STD:$ANN \
  $J/NativeHandsFreeEcho.kt $J/NodeHandsFreeExternalMediaProcessor.kt $REPO/scripts/hands-free/ExternalMediaBatch.kt -d $OUT
echo $STD:$ANN > $OUT/classpath.txt
