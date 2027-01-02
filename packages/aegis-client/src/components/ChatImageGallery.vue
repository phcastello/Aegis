<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->
<script setup lang="ts">
import { computed, ref } from 'vue';
import AttachmentImage from './AttachmentImage.vue';
import ChatImageViewer from './ChatImageViewer.vue';
import type { GalleryImage } from '../types/chat';

const { items, label } = defineProps<{ items: readonly GalleryImage[]; label: string }>();
const emit = defineEmits<{ broken: [id: string] }>();
const openIndex = ref<number | null>(null);
// Only tiles with something to show can open the viewer.
const viewable = computed(() => items.filter(item => item.view ?? item.localSrc));
const MAX_TILES = 4;
const shown = computed(() => items.slice(0, MAX_TILES));
// A lone image keeps its own proportion; a grid is made of squares.
const ratio = computed(() => items.length === 1 ? items[0].ratio : 1);
const hidden = computed(() => items.length - MAX_TILES);

function openImage(item: GalleryImage): void {
  const index = viewable.value.indexOf(item);
  if (index >= 0) openIndex.value = index;
}
</script>

<template>
  <ul class="image-gallery" :class="{ 'image-gallery--single': items.length === 1 }" :style="{ '--ratio': ratio }" :aria-label="label">
    <!-- The name, not the id, keys the tile: the id changes when the server confirms the message, and a new component would lose its load. -->
    <li v-for="(item, index) in shown" :key="`${index}:${item.name}`" class="image-gallery-tile">
      <button type="button" class="image-gallery-open" :aria-label="`Abrir imagem ${index + 1} de ${items.length}: ${item.name}`"
        @click="openImage(item)">
        <AttachmentImage :src="item.src" :local-src="item.localSrc" :view="item.view" :alt="item.name" @error="emit('broken', item.id)" />
        <span v-if="index === MAX_TILES - 1 && hidden > 0" class="image-gallery-more" aria-hidden="true">+{{ hidden }}</span>
      </button>
    </li>
  </ul>
  <ChatImageViewer v-if="openIndex !== null" :items="viewable" :index="openIndex"
    @go="openIndex = $event" @close="openIndex = null" />
</template>

<style scoped>
.image-gallery {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 4px;
  width: 320px;
  max-width: 100%;
  margin: 0 0 6px;
  padding: 0;
  list-style: none;
}
/* A fixed width with max-width, so the bubble hugging it does not take the width of the picture file. */
.image-gallery--single { grid-template-columns: minmax(0, 1fr); width: calc(320px * var(--ratio)); max-width: 100%; }
.image-gallery-tile { min-width: 0; aspect-ratio: var(--ratio); overflow: hidden; border-radius: 12px; background: var(--surface-soft); }
.image-gallery-open {
  position: relative;
  display: block;
  width: 100%;
  height: 100%;
  padding: 0;
  border: 0;
  background: transparent;
  cursor: zoom-in;
}
.image-gallery-open:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.image-gallery-more {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  background: rgba(8, 12, 22, .6);
  color: #fff;
  font-size: 1.25rem;
  font-weight: 650;
}
</style>
