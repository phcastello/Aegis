<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue';
import { getChatModelSettings, saveChatModelSettings } from '../services/aegisApi';
import { chatModelEffort, chatModelName, type ChatModelSettings } from '../services/chatModelSettings';
import { dismissKeyboard, navigationLayer } from '../services/navigation';

const root = ref<HTMLElement | null>(null);
const trigger = ref<HTMLButtonElement | null>(null);
const panel = ref<HTMLElement | null>(null);
const settings = ref<ChatModelSettings | null>(null);
const loadError = ref<string | null>(null);
const open = ref(false);
const saving = ref(false);
const saveError = ref<string | null>(null);
const draftModel = ref('');
const draftEffort = ref('');
const position = ref({ bottom: '0px', left: '8px', maxHeight: '100vh' });
let release: (() => void) | undefined;
const ariaLabel = computed(() => !settings.value
  ? (loadError.value ? 'Modelo indisponível. Tocar para tentar de novo' : 'Carregando modelo')
  : `Modelo: ${chatModelName(settings.value)}, raciocínio ${chatModelEffort(settings.value)}`);
// The composer sizes its own layout from this trigger's width, so it is told whenever the label changes.
const emit = defineEmits<{ layout: []; active: [value: boolean] }>();

async function load() {
  try {
    settings.value = await getChatModelSettings();
    loadError.value = null;
  } catch (error) {
    loadError.value = error instanceof Error ? error.message : 'Não foi possível carregar o modelo.';
  }
  emit('layout');
}

async function toggle() {
  if (open.value) return close();
  emit('active', true);
  dismissKeyboard();
  // Re-read on every open: the revision also moves when custom instructions are saved elsewhere.
  await load();
  if (!settings.value) return emit('active', false);
  draftModel.value = settings.value.model;
  draftEffort.value = settings.value.reasoningEffort;
  saveError.value = null;
  open.value = true;
  release = navigationLayer(() => close());
  await nextTick();
  // The trigger sits at the bottom of the screen: open above it, inside the viewport, scrolling if taller.
  const bounds = trigger.value?.getBoundingClientRect();
  if (bounds) position.value = {
    bottom: `${window.innerHeight - bounds.top + 6}px`,
    left: `${Math.max(8, Math.min(bounds.left, window.innerWidth - Math.min(320, window.innerWidth - 16) - 8))}px`,
    maxHeight: `${Math.max(120, bounds.top - 14)}px`,
  };
  panel.value?.querySelector<HTMLInputElement>('input:checked')?.focus({ preventScroll: true });
}

function close(restore = true) {
  open.value = false;
  release?.();
  release = undefined;
  if (restore) trigger.value?.focus({ preventScroll: true });
  emit('active', false);
}

async function save() {
  if (!settings.value || saving.value) return;
  saving.value = true;
  saveError.value = null;
  try {
    const result = await saveChatModelSettings({ model: draftModel.value, reasoningEffort: draftEffort.value, revision: settings.value.revision });
    settings.value = result.settings;
    if (result.applied) return close();
    // Show the server's value so the owner sees what is saved before choosing again.
    draftModel.value = result.settings.model;
    draftEffort.value = result.settings.reasoningEffort;
    saveError.value = 'A escolha mudou em outro lugar. Confira e salve de novo.';
  } catch (error) {
    saveError.value = error instanceof Error ? error.message : 'Não foi possível salvar a escolha.';
  } finally {
    saving.value = false;
  }
}

function keydown(event: KeyboardEvent) {
  if (open.value && event.key === 'Escape') { event.preventDefault(); close(); }
}
function outside(event: PointerEvent) {
  if (event.target instanceof Node && !root.value?.contains(event.target) && !panel.value?.contains(event.target)) close(false);
}
function focusout(event: FocusEvent) {
  if (open.value && event.relatedTarget instanceof Node && !root.value?.contains(event.relatedTarget) && !panel.value?.contains(event.relatedTarget)) close(false);
}

onMounted(() => { document.addEventListener('pointerdown', outside); void load(); });
onBeforeUnmount(() => { release?.(); emit('active', false); document.removeEventListener('pointerdown', outside); });
</script>
<template>
  <div ref="root" class="chat-model-picker">
    <button
      ref="trigger"
      type="button"
      class="chat-model-picker__trigger"
      aria-haspopup="dialog"
      :aria-expanded="open"
      :class="{ 'chat-model-picker__trigger--error': loadError && !settings }"
      :aria-label="ariaLabel"
      :title="ariaLabel"
      @click.stop="toggle"
      @keydown="keydown"
      @focusout="focusout"
    >
      <span class="chat-model-picker__label">{{ settings ? chatModelName(settings) : 'Modelo' }}<span v-if="settings" class="chat-model-picker__effort">{{ chatModelEffort(settings) }}</span></span>
    </button>
    <Teleport to="body">
      <form v-if="open && settings" ref="panel" class="chat-model-picker__panel" role="dialog" aria-label="Modelo e raciocínio" :style="position" @submit.prevent="save" @keydown="keydown" @focusout="focusout">
        <fieldset class="chat-model-picker__group">
          <legend>Modelo</legend>
          <label v-for="option in settings.models" :key="option.id" class="chat-model-picker__option">
            <input v-model="draftModel" type="radio" name="chat-model" :value="option.id" :disabled="saving" />
            <span>{{ option.label }}</span>
          </label>
        </fieldset>
        <fieldset class="chat-model-picker__group">
          <legend>Raciocínio</legend>
          <label v-for="option in settings.efforts" :key="option.id" class="chat-model-picker__option">
            <input v-model="draftEffort" type="radio" name="chat-effort" :value="option.id" :disabled="saving" />
            <span>{{ option.label }}</span>
          </label>
        </fieldset>
        <p class="chat-model-picker__note">Vale para as próximas mensagens de texto. As mensagens por voz usam o modelo configurado no servidor.</p>
        <p v-if="saveError" class="composer-error" role="alert">{{ saveError }}</p>
        <div class="chat-model-picker__actions">
          <button type="button" :disabled="saving" @click="close()">Cancelar</button>
          <button type="submit" class="chat-model-picker__save" :disabled="saving">{{ saving ? 'Salvando…' : 'Salvar' }}</button>
        </div>
      </form>
    </Teleport>
  </div>
</template>
