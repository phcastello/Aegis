<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->
<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue';

// The box keeps its proportion before any pixels arrive; a new server copy is decoded before it replaces the one on screen.
const props = defineProps<{ src?: string; localSrc?: string; alt: string }>();
const emit = defineEmits<{ error: [] }>();
const shown = ref(props.localSrc ?? '');
let loader: HTMLImageElement | undefined;
const host = ref<HTMLElement>();
// `new Image()` ignores loading=lazy, so the server copy is requested only when the tile is near the screen.
const near = ref(typeof IntersectionObserver === 'undefined');
let observer: IntersectionObserver | undefined;

function load(): void {
  loader?.removeAttribute('src');
  const src = props.src;
  if (!near.value || !src || src === shown.value) return;
  loader = new Image();
  loader.decoding = 'async';
  loader.onload = () => { shown.value = src; };
  loader.onerror = () => emit('error');
  loader.src = src;
}

watch([() => props.src, near], load);
onMounted(() => {
  if (near.value || !host.value) return load();
  observer = new IntersectionObserver(entries => {
    if (!entries.some(entry => entry.isIntersecting)) return;
    near.value = true;
    observer?.disconnect();
  }, { rootMargin: '300px' });
  observer.observe(host.value);
});

onBeforeUnmount(() => { loader?.removeAttribute('src'); observer?.disconnect(); });
</script>

<template>
  <span ref="host" class="attachment-image-host">
    <img v-if="shown" class="attachment-image" :src="shown" :alt="alt" decoding="async" draggable="false"
      loading="lazy" @error="emit('error')" />
  </span>
</template>

<style scoped>
.attachment-image-host { display: block; width: 100%; height: 100%; }
.attachment-image { display: block; width: 100%; height: 100%; object-fit: cover; }
</style>
