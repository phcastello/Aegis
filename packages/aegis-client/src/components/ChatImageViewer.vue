<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, useId, watch } from 'vue';
import { clientEnvironment, openClientLink } from '../services/clientEnvironment';
import { dismissKeyboard, navigationLayer } from '../services/navigation';
import { loadedImages } from '../services/imageLoaded';
import type { GalleryImage } from '../types/chat';

const props = defineProps<{ items: readonly GalleryImage[]; index: number }>();
const emit = defineEmits<{ close: []; go: [index: number] }>();
const dialog = ref<HTMLDialogElement | null>(null);
const stage = ref<HTMLDivElement | null>(null);
const titleId = useId();
const current = computed(() => props.items[props.index]);
const MIN_SCALE = 1;
const MAX_SCALE = 4;
const scale = ref(MIN_SCALE);
const offset = ref({ x: 0, y: 0 });
const transform = computed(() => `translate(${offset.value.x}px, ${offset.value.y}px) scale(${scale.value})`);
const saveError = ref(false);
let releaseLayer: (() => void) | undefined;
let previousFocus: HTMLElement | null = null;
// Pointer state for pan, pinch, swipe and double-tap, kept apart from the reactive zoom.
const pointers = new Map<number, { x: number; y: number }>();
let pinchStart = 0;
let scaleStart = MIN_SCALE;
let travel = 0;
// Where the first finger went down: pointermove keeps overwriting the stored position, so the swipe needs its own origin.
let origin = { x: 0, y: 0 };
let lastTap: { time: number; x: number; y: number } | null = null;

function resetZoom(): void {
  scale.value = MIN_SCALE;
  offset.value = { x: 0, y: 0 };
}
function setScale(next: number): void {
  scale.value = Math.min(MAX_SCALE, Math.max(MIN_SCALE, next));
  if (scale.value === MIN_SCALE) offset.value = { x: 0, y: 0 };
}
function step(delta: number): void {
  const next = props.index + delta;
  if (next >= 0 && next < props.items.length) emit('go', next);
}
function distance(): number {
  const [a, b] = [...pointers.values()];
  return Math.hypot(a.x - b.x, a.y - b.y);
}
function onPointerDown(event: PointerEvent): void {
  // Only the picture area: capturing the pointer would retarget the click and close the viewer.
  if (!stage.value?.contains(event.target as Node)) return;
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
  if (pointers.size === 2) { pinchStart = distance(); scaleStart = scale.value; }
  if (pointers.size === 1) { travel = 0; origin = { x: event.clientX, y: event.clientY }; }
}
function onPointerMove(event: PointerEvent): void {
  const previous = pointers.get(event.pointerId);
  if (!previous) return;
  const dx = event.clientX - previous.x;
  const dy = event.clientY - previous.y;
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
  travel += Math.abs(dx) + Math.abs(dy);
  if (pointers.size === 2 && pinchStart > 0) setScale(scaleStart * distance() / pinchStart);
  else if (pointers.size === 1 && scale.value > MIN_SCALE) offset.value = { x: offset.value.x + dx, y: offset.value.y + dy };
}
function onPointerUp(event: PointerEvent): void {
  const wasSingle = pointers.size === 1;
  const known = pointers.has(event.pointerId);
  pointers.delete(event.pointerId);
  if (!wasSingle || !known) return;
  const dx = event.clientX - origin.x;
  if (travel < 8) {
    // Two quick taps in the same spot zoom in or back out.
    const now = Date.now();
    if (lastTap && now - lastTap.time < 350 && Math.hypot(event.clientX - lastTap.x, event.clientY - lastTap.y) < 30) {
      if (scale.value > MIN_SCALE) resetZoom(); else setScale(2.5);
      lastTap = null;
    } else lastTap = { time: now, x: event.clientX, y: event.clientY };
    return;
  }
  // A horizontal swipe at normal zoom moves to the neighbouring image.
  if (scale.value === MIN_SCALE && Math.abs(dx) > 60 && Math.abs(dx) > Math.abs(event.clientY - origin.y)) step(dx < 0 ? 1 : -1);
}
function onKey(event: KeyboardEvent): void {
  if (event.key === 'ArrowRight') step(1);
  else if (event.key === 'ArrowLeft') step(-1);
  else if (event.key === '+' || event.key === '=') setScale(scale.value * 1.5);
  else if (event.key === '-') setScale(scale.value / 1.5);
  else return;
  event.preventDefault();
}
// Tap on the dark area outside the picture closes, but not when the tap was a drag.
function onBackdrop(event: MouseEvent): void {
  if (travel >= 8) return;
  if (event.target === dialog.value || event.target === stage.value) emit('close');
}
async function save(event: MouseEvent): Promise<void> {
  if (!current.value.original || clientEnvironment().externalLinks !== 'system') return;
  event.preventDefault();
  try { await openClientLink(current.value.original); saveError.value = false; }
  catch { saveError.value = true; }
}
watch(() => props.index, resetZoom);
// The best picture known shows at once (the local copy, or the tile's preview); the full one replaces it when loaded.
const placeholder = computed(() => current.value.localSrc ?? (current.value.src && loadedImages.has(current.value.src) ? current.value.src : undefined));
const stageSrc = computed(() => {
  const full = current.value.view;
  return !full || (placeholder.value && !loadedImages.has(full)) ? placeholder.value ?? full : full;
});
watch(current, item => {
  const full = item.view;
  if (!full || loadedImages.has(full)) return;
  const loader = new Image();
  loader.onload = () => loadedImages.add(full);
  loader.src = full;
}, { immediate: true });
onMounted(() => {
  previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  void dismissKeyboard();
  dialog.value?.showModal();
  releaseLayer = navigationLayer(() => emit('close'));
});
onBeforeUnmount(() => {
  releaseLayer?.();
  dialog.value?.close();
  if (previousFocus?.isConnected) previousFocus.focus({ preventScroll: true });
});
</script>

<template>
  <dialog ref="dialog" class="image-viewer" :aria-labelledby="titleId" @cancel.prevent="emit('close')"
    @click="onBackdrop" @keydown="onKey">
    <header class="image-viewer-bar">
      <h2 :id="titleId" class="image-viewer-title">{{ current.name }}</h2>
      <span v-if="items.length > 1" class="image-viewer-count" aria-live="polite">{{ index + 1 }} de {{ items.length }}</span>
      <div class="image-viewer-tools">
        <button type="button" class="image-viewer-button" aria-label="Reduzir" :disabled="scale <= MIN_SCALE" @click="setScale(scale / 1.5)">−</button>
        <button type="button" class="image-viewer-button" aria-label="Ampliar" :disabled="scale >= MAX_SCALE" @click="setScale(scale * 1.5)">+</button>
        <a v-if="current.original" class="image-viewer-button" :href="current.original" :download="current.name"
          aria-label="Salvar ou abrir original" title="Salvar ou abrir original" @click="save">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4v11m0 0-4-4m4 4 4-4M5 19h14" /></svg>
        </a>
        <button type="button" class="image-viewer-button" autofocus aria-label="Fechar imagem" @click="emit('close')">✕</button>
      </div>
    </header>
    <p v-if="saveError" class="image-viewer-error" role="status">Não foi possível abrir a imagem.</p>
    <div ref="stage" class="image-viewer-stage" @pointerdown="onPointerDown" @pointermove="onPointerMove"
      @pointerup="onPointerUp" @pointercancel="onPointerUp">
      <img v-if="stageSrc" :key="current.id" :src="stageSrc" :alt="current.name"
        :style="{ transform }" decoding="async" draggable="false" />
    </div>
    <template v-if="items.length > 1">
      <button type="button" class="image-viewer-nav image-viewer-nav--prev" aria-label="Imagem anterior"
        :disabled="index === 0" @click="step(-1)">‹</button>
      <button type="button" class="image-viewer-nav image-viewer-nav--next" aria-label="Próxima imagem"
        :disabled="index === items.length - 1" @click="step(1)">›</button>
    </template>
  </dialog>
</template>

<style scoped>
.image-viewer {
  width: 100vw;
  max-width: none;
  height: 100dvh;
  max-height: none;
  padding: 0;
  border: 0;
  background: #05080f;
  color: #f4f6fb;
}
.image-viewer::backdrop { background: #05080f; }
.image-viewer-bar {
  position: absolute;
  inset: 0 0 auto;
  z-index: 1;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 12px;
  padding: 10px 12px;
  background: linear-gradient(rgba(5, 8, 15, .9), rgba(5, 8, 15, 0));
}
.image-viewer-title { margin: 0; min-width: 0; flex: 1 1 8rem; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: .95rem; font-weight: 600; }
.image-viewer-count { color: var(--muted); font-size: .85rem; font-variant-numeric: tabular-nums; }
.image-viewer-tools { display: flex; gap: 6px; }
.image-viewer-button {
  display: grid;
  place-items: center;
  min-width: 40px;
  height: 40px;
  padding: 0 8px;
  border: 0;
  border-radius: 999px;
  background: rgba(255, 255, 255, .12);
  color: inherit;
  font-size: 1.1rem;
  text-decoration: none;
  cursor: pointer;
}
.image-viewer-button svg { width: 20px; height: 20px; fill: none; stroke: currentColor; stroke-width: 1.8; stroke-linecap: round; stroke-linejoin: round; }
.image-viewer-button:disabled { opacity: .4; cursor: default; }
.image-viewer-button:focus-visible, .image-viewer-nav:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.image-viewer-error { position: absolute; inset: 56px 12px auto; margin: 0; color: var(--muted); }
.image-viewer-stage {
  display: grid;
  place-items: center;
  width: 100%;
  height: 100%;
  overflow: hidden;
  touch-action: none;
  user-select: none;
}
.image-viewer-stage img {
  max-width: 100vw;
  max-height: 100dvh;
  object-fit: contain;
  transform-origin: center;
  transition: transform .12s ease-out;
  cursor: grab;
}
.image-viewer-nav {
  position: absolute;
  top: 50%;
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  margin-top: -22px;
  border: 0;
  border-radius: 999px;
  background: rgba(255, 255, 255, .12);
  color: inherit;
  font-size: 1.6rem;
  line-height: 1;
  cursor: pointer;
}
.image-viewer-nav:disabled { opacity: .3; cursor: default; }
.image-viewer-nav--prev { left: 10px; }
.image-viewer-nav--next { right: 10px; }
</style>
