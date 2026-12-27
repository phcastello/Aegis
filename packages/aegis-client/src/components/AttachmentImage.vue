<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { loadedImages } from '../services/imageLoaded';

// The box never stays empty: the local copy, a copy another place already loaded, or a loading state shows meanwhile.
// A failed or stalled server copy is retried a few times, and again when the app is visible or online again.
const props = defineProps<{ src?: string; localSrc?: string; view?: string; alt: string }>();
const emit = defineEmits<{ error: [] }>();
const server = ref(props.src && loadedImages.has(props.src) ? props.src : '');
const shown = computed(() => server.value || props.localSrc || (props.view && loadedImages.has(props.view) ? props.view : ''));
const waiting = ref(false);
let loader: HTMLImageElement | undefined;
const host = ref<HTMLElement>();
// `new Image()` ignores loading=lazy, so the server copy is requested only when the tile is near the screen.
const near = ref(typeof IntersectionObserver === 'undefined');
let observer: IntersectionObserver | undefined;
let attempts = 0;
let stall: ReturnType<typeof setTimeout> | undefined;
let retry: ReturnType<typeof setTimeout> | undefined;
let fallback: ReturnType<typeof setTimeout> | undefined;
const MAX_ATTEMPTS = 4;
const STALL_MS = 12000;

function stop(): void {
  clearTimeout(stall); clearTimeout(retry);
  loader?.removeAttribute('src');
  loader = undefined;
}

function load(): void {
  stop();
  const src = props.src;
  waiting.value = false;
  if (!near.value || !src || src === server.value) return;
  if (loadedImages.has(src)) { server.value = src; return; }
  waiting.value = true;
  const image = loader = new Image();
  image.decoding = 'async';
  image.onload = () => { if (loader !== image) return; stop(); attempts = 0; loadedImages.add(src); server.value = src; waiting.value = false; };
  image.onerror = () => { if (loader === image) failed(); };
  stall = setTimeout(() => { if (loader === image) failed(); }, STALL_MS);
  image.src = src;
}

function failed(): void {
  stop();
  if (++attempts < MAX_ATTEMPTS) { retry = setTimeout(load, 1000 * 2 ** (attempts - 1)); return; }
  waiting.value = false;
  if (!shown.value) emit('error');
}

// Back on screen or online: start over, even after the attempts ran out.
function again(): void {
  if (document.visibilityState === 'hidden' || !props.src || props.src === server.value) return;
  attempts = 0; near.value = true; load();
}

watch(() => props.src, () => { attempts = 0; load(); });
watch(near, load);
onMounted(() => {
  document.addEventListener('visibilitychange', again);
  window.addEventListener('online', again);
  if (near.value || !host.value) return load();
  let reported = false;
  observer = new IntersectionObserver(entries => {
    reported = true;
    if (!entries.some(entry => entry.isIntersecting)) return;
    near.value = true;
    observer?.disconnect();
  }, { rootMargin: '300px' });
  observer.observe(host.value);
  // An observer that never reports at all (hidden or zero-sized host) must not leave the box blank: load anyway.
  fallback = setTimeout(() => { if (!reported) near.value = true; }, 1500);
});

onBeforeUnmount(() => {
  stop(); clearTimeout(fallback); observer?.disconnect();
  document.removeEventListener('visibilitychange', again);
  window.removeEventListener('online', again);
});
</script>

<template>
  <span ref="host" class="attachment-image-host" :class="{ 'attachment-image-host--waiting': !shown && waiting }" :aria-busy="!shown && waiting">
    <img v-if="shown" class="attachment-image" :src="shown" :alt="alt" decoding="async" draggable="false"
      loading="lazy" />
  </span>
</template>

<style scoped>
.attachment-image-host { display: block; width: 100%; height: 100%; }
.attachment-image-host--waiting { background: var(--surface-raised); animation: attachment-image-wait 1.2s ease-in-out infinite alternate; }
@keyframes attachment-image-wait { to { opacity: .55; } }
@media (prefers-reduced-motion: reduce) { .attachment-image-host--waiting { animation: none; } }
.attachment-image { display: block; width: 100%; height: 100%; object-fit: cover; }
</style>
