<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref } from 'vue';
import { getChatModelSettings, saveChatModelSettings } from '../services/aegisApi';
import { chatModelSummary, type ChatModelSettings } from '../services/chatModelSettings';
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
const position = ref({ top: '0px', right: '8px' });
let release: (() => void) | undefined;

async function load() {
  try {
    settings.value = await getChatModelSettings();
    loadError.value = null;
  } catch (error) {
    loadError.value = error instanceof Error ? error.message : 'Não foi possível carregar o modelo.';
  }
}

async function toggle() {
  if (open.value) return close();
  dismissKeyboard();
  // Re-read on every open: the revision also moves when custom instructions are saved elsewhere.
  await load();
  if (!settings.value) return;
  draftModel.value = settings.value.model;
  draftEffort.value = settings.value.reasoningEffort;
  saveError.value = null;
  open.value = true;
  release = navigationLayer(() => close());
  await nextTick();
  const bounds = trigger.value?.getBoundingClientRect();
  if (bounds) position.value = { top: `${bounds.bottom + 6}px`, right: `${Math.max(8, window.innerWidth - bounds.right)}px` };
  panel.value?.querySelector<HTMLInputElement>('input:checked')?.focus({ preventScroll: true });
}

function close(restore = true) {
  open.value = false;
  release?.();
  release = undefined;
  if (restore) trigger.value?.focus({ preventScroll: true });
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
onBeforeUnmount(() => { release?.(); document.removeEventListener('pointerdown', outside); });
</script>
<template>
  <div ref="root" class="chat-model-picker">
    <button
      ref="trigger"
      type="button"
      class="chat-model-picker__trigger"
      aria-haspopup="dialog"
      :aria-expanded="open"
      :aria-label="settings ? `Modelo e raciocínio: ${chatModelSummary(settings)}` : 'Modelo e raciocínio'"
      @click.stop="toggle"
      @keydown="keydown"
      @focusout="focusout"
    >
      <span v-if="settings">{{ chatModelSummary(settings) }}</span>
      <span v-else>{{ loadError ? 'Modelo indisponível' : 'Carregando modelo…' }}</span>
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
