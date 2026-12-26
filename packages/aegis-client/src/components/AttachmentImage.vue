<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->
<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue';

// The box keeps its proportion before any pixels arrive; a new server copy is decoded before it replaces the one on screen.
const props = defineProps<{ src?: string; localSrc?: string; alt: string }>();
const emit = defineEmits<{ error: [] }>();
const shown = ref(props.localSrc ?? '');
let loader: HTMLImageElement | undefined;

watch(() => props.src, src => {
  loader?.removeAttribute('src');
  if (!src || src === shown.value) return;
  loader = new Image();
  loader.decoding = 'async';
  loader.onload = () => { shown.value = src; };
  loader.onerror = () => emit('error');
  loader.src = src;
}, { immediate: true });

onBeforeUnmount(() => loader?.removeAttribute('src'));
</script>

<template>
  <img v-if="shown" class="attachment-image" :src="shown" :alt="alt" decoding="async" draggable="false"
    loading="lazy" @error="emit('error')" />
</template>

<style scoped>
.attachment-image { display: block; width: 100%; height: 100%; object-fit: cover; }
</style>
