<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref } from 'vue';
import { clientEnvironment } from '../services/clientEnvironment';
import { navigationLayer } from '../services/navigation';

// Touch devices get a small menu (camera, photos, files); a computer keeps the direct click to files.
const touch = window.matchMedia('(pointer: coarse)').matches;
const emit = defineEmits<{ files: [files: File[]]; gallery: []; camera: [] }>();
const root = ref<HTMLElement | null>(null);
const trigger = ref<HTMLButtonElement | null>(null);
const menu = ref<HTMLElement | null>(null);
const picker = ref<HTMLInputElement | null>(null);
const camera = ref<HTMLInputElement | null>(null);
const gallery = ref<HTMLInputElement | null>(null);
const open = ref(false);
// Fixed, not absolute: the composer clips its children, and the menu must sit above the bar.
const position = ref({ left: '8px', top: '8px' });
let release: (() => void) | undefined;

function selectFiles(event: Event): void {
  const input = event.target as HTMLInputElement;
  if (input.files?.length) emit('files', Array.from(input.files));
  input.value = '';
}

function place(): void {
  const bounds = trigger.value?.getBoundingClientRect();
  if (bounds && menu.value) position.value = {
    left: `${Math.max(8, Math.min(bounds.left, window.innerWidth - menu.value.offsetWidth - 8))}px`,
    top: `${Math.max(8, bounds.top - menu.value.offsetHeight - 16)}px`,
  };
}

async function toggle(): Promise<void> {
  if (!touch) return picker.value?.click();
  if (open.value) return close();
  open.value = true;
  release = navigationLayer(() => close());
  await nextTick();
  place();
}

function close(restore = true): void {
  open.value = false;
  release?.();
  release = undefined;
  if (restore) trigger.value?.focus({ preventScroll: true });
}

// Camera and photos use native handlers when the host has them; files and the web fallback use the file chooser.
function choose(kind: 'camera' | 'photos' | 'files'): void {
  close(false);
  if (kind === 'photos' && clientEnvironment().pickSharedMedia) return emit('gallery');
  if (kind === 'camera' && clientEnvironment().takePhoto) return emit('camera');
  ({ camera, photos: gallery, files: picker })[kind].value?.click();
}

function outside(event: PointerEvent): void {
  if (open.value && event.target instanceof Node && !root.value?.contains(event.target)) close(false);
}

// The keyboard hiding or a rotation moves the button; keep the open menu next to it.
const reposition = () => { if (open.value) place(); };
onMounted(() => { document.addEventListener('pointerdown', outside); window.addEventListener('resize', reposition); });
onBeforeUnmount(() => { release?.(); document.removeEventListener('pointerdown', outside); window.removeEventListener('resize', reposition); });
</script>

<template>
  <div ref="root" class="attachment-picker" @keydown.esc="open && close()">
    <input ref="picker" type="file" multiple hidden aria-label="Selecionar arquivos" @change="selectFiles" />
    <input ref="camera" type="file" accept="image/*" capture="environment" hidden aria-label="Tirar foto" @change="selectFiles" />
    <input ref="gallery" type="file" accept="image/*,video/*" multiple hidden aria-label="Escolher fotos e vídeos" @change="selectFiles" />
    <button ref="trigger" type="button" class="attachment-button" title="Anexar" aria-label="Anexar" aria-haspopup="menu" :aria-expanded="open" @click="toggle">
      <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4v16M4 12h16" /></svg>
    </button>
    <div v-if="open" ref="menu" class="attachment-menu" role="menu" aria-label="Anexar" :style="position">
      <button type="button" role="menuitem" @click="choose('camera')">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 8h3l2-3h6l2 3h3v11H4z" /><circle cx="12" cy="13" r="3.5" /></svg>
        Câmera
      </button>
      <button type="button" role="menuitem" @click="choose('photos')">
        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="5" width="18" height="14" rx="2" /><path d="m3 16 5-5 4 4 3-3 6 6" /></svg>
        Fotos
      </button>
      <button type="button" role="menuitem" @click="choose('files')">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 3h8l4 4v14H6z" /><path d="M14 3v4h4" /></svg>
        Arquivos
      </button>
    </div>
  </div>
</template>

<style scoped>
.attachment-picker { position: relative; flex: 0 0 auto; }
.attachment-menu {
  position: fixed;
  z-index: 90;
  display: grid;
  gap: 2px;
  min-width: 176px;
  max-height: calc(100dvh - 16px);
  overflow-y: auto;
  box-sizing: border-box;
  padding: 6px;
  border: 1px solid var(--line);
  border-radius: var(--radius-md);
  background: var(--surface-soft);
  box-shadow: 0 12px 32px rgba(0, 0, 0, 0.45);
}
.attachment-menu button {
  display: flex;
  align-items: center;
  gap: 12px;
  min-height: 44px;
  padding: 0 12px;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: var(--text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}
.attachment-menu button:hover,
.attachment-menu button:focus-visible { background: rgba(145, 169, 238, 0.12); outline: none; }
.attachment-menu svg { width: 20px; height: 20px; flex: 0 0 20px; fill: none; stroke: currentColor; stroke-width: 1.8; stroke-linecap: round; stroke-linejoin: round; }
</style>
