<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import spritesheet from '../assets/ruri-spritesheet.png';
import playbackSpritesheet from '../assets/ruri-playback.png';

// Keep the approved idle. The owner’s PixelLab wave has ten source poses;
// repeat only its middle gesture, with one lift and one return.
const idleFrames = [0, 1, 3, 4, 5];
const idleDurations = [1800, 500, 500, 500, 1700];
const wavingFrames = [0, 1, 2, 3, 4, 5, 6, 7, 6, 7, 8, 9, 0];
// Pixelorama: 6 fps, rounded by less than 0.4 ms per frame.
const wavingDurations = [167, 167, 167, 167, 167, 167, 167, 167, 167, 167, 167, 167, 167];
const element = ref<HTMLElement | null>(null);
const state = ref<'idle' | 'waving'>('idle');
const step = ref(0);
const frame = computed(() => (state.value === 'waving' ? wavingFrames : idleFrames)[step.value]!);
let timer: ReturnType<typeof setTimeout> | undefined;
let motion: MediaQueryList | undefined;
let observer: IntersectionObserver | undefined;
let visible = true;
const ready = ref(false);
let disposed = false;
let idleCycles = 0;

const spriteStyle = computed(() => ({
  // Switch once after decode; idle/wave boundaries keep the same texture.
  backgroundImage: `url(${ready.value ? playbackSpritesheet : spritesheet})`,
  backgroundSize: ready.value ? '1440px 312px' : '1152px 1716px',
  backgroundPosition: `${frame.value * -144}px ${state.value === 'waving' ? -156 : 0}px`
}));

function schedule(): void {
  clearTimeout(timer);
  timer = undefined;
  if (disposed || !ready.value || !visible || document.hidden || motion?.matches) return;
  const durations = state.value === 'waving' ? wavingDurations : idleDurations;
  timer = setTimeout(() => {
    if (step.value + 1 < durations.length) step.value++;
    else {
      if (state.value === 'waving') {
        state.value = 'idle';
        idleCycles = 0;
      } else if (++idleCycles === 2) {
        state.value = 'waving';
      }
      step.value = 0;
    }
    schedule();
  }, durations[step.value]);
}

function visibilityChanged(): void { schedule(); }
function motionChanged(): void {
  if (motion?.matches) { state.value = 'idle'; step.value = 0; idleCycles = 0; }
  schedule();
}

onMounted(() => {
  motion = window.matchMedia('(prefers-reduced-motion: reduce)');
  motion.addEventListener('change', motionChanged);
  document.addEventListener('visibilitychange', visibilityChanged);
  // Keep canonical idle0 visible until the complete playback texture decodes.
  // A failed load leaves that fallback static; loops never swap image sources.
  const atlases = [spritesheet, playbackSpritesheet].map(src => {
    const image = new Image();
    image.src = src;
    return image.decode();
  });
  void Promise.all(atlases).then(() => {
    if (disposed) return;
    ready.value = true;
    state.value = motion?.matches ? 'idle' : 'waving';
    step.value = 0;
    schedule();
  }).catch(() => { /* A missing image must not start a recurring timer. */ });
  observer = new IntersectionObserver(entries => {
    visible = entries.some(entry => entry.isIntersecting);
    schedule();
  });
  if (element.value) observer.observe(element.value);
  schedule();
});

onBeforeUnmount(() => {
  disposed = true;
  clearTimeout(timer);
  observer?.disconnect();
  motion?.removeEventListener('change', motionChanged);
  document.removeEventListener('visibilitychange', visibilityChanged);
});
</script>

<template>
  <div ref="element" class="ruri-mascot" role="img" aria-label="Ruri, mascote da Aegis"
    :data-state="state" :data-frame="frame" :style="spriteStyle"></div>
</template>

<style scoped>
.ruri-mascot {
  width: 144px;
  height: 156px;
  background-repeat: no-repeat;
  image-rendering: pixelated;
}
</style>
