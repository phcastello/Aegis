#!/bin/sh
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
# Build libaegis_microwakeword.so (detector) or libaegis_aec3.so (AEC3) from the CURRENT product source, on x86-64.
# usage: build_native.sh REPO BUILD_DIR {detector|aec} DEPS_DIR GCC_RPM_DIR
# DEPS_DIR: FetchContent sources of a previous host build (offline). GCC_RPM_DIR: extracted gcc-c++ rpm, if the host has no g++.
# Needs cmake + ninja on PATH (pip install cmake ninja).
set -e
REPO=$1; B=$2; WHAT=$3; D=$4; G=$5
CPP=$REPO/apps/aegis-node/src-tauri/gen/android/app/src/main/cpp
FL="-fno-use-linker-plugin -B/usr/lib/gcc/x86_64-redhat-linux/14/ -B$G/usr/lib/gcc/x86_64-redhat-linux/14/ -I$G/usr/include/c++/14 -I$G/usr/include/c++/14/x86_64-redhat-linux -L$G/usr/lib/gcc/x86_64-redhat-linux/14"
COMMON="-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_CXX_COMPILER=$G/usr/bin/g++ -DCMAKE_C_COMPILER=/usr/bin/cc"
JNI=/usr/lib/jvm/java-25-amazon-corretto/include
if [ "$WHAT" = detector ]; then
  cmake -S $CPP -B $B $COMMON -DCMAKE_CXX_FLAGS="$FL" -DFETCHCONTENT_FULLY_DISCONNECTED=ON \
    -DFETCHCONTENT_SOURCE_DIR_AEGIS_FRONTEND_SOURCE=$D/aegis_frontend_source-src -DFETCHCONTENT_SOURCE_DIR_AEGIS_LIBFVAD=$D/aegis_libfvad-src \
    -DFETCHCONTENT_SOURCE_DIR_FLATBUFFERS=$D/flatbuffers-src -DFETCHCONTENT_SOURCE_DIR_GEMMLOWP=$D/gemmlowp-src \
    -DFETCHCONTENT_SOURCE_DIR_KISSFFT=$D/kissfft-src -DFETCHCONTENT_SOURCE_DIR_RUY=$D/ruy-src -DFETCHCONTENT_SOURCE_DIR_TFLITE_MICRO=$D/tflite_micro-src
  ninja -C $B -j3 aegis_microwakeword
else
  cmake -S $CPP/echo -B $B $COMMON -DCMAKE_CXX_FLAGS="$FL" -DAEGIS_JNI_INCLUDE=$JNI -DAEGIS_JNI_PLATFORM_INCLUDE=$JNI/linux
  ninja -C $B -j2
fi
