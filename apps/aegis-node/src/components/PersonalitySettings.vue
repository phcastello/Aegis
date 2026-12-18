<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';

interface InstructionSettings { text: string; revision: string }
const emit = defineEmits<{ dirty: [value: boolean] }>();
const saved = ref<InstructionSettings | null>(null);
const draft = ref('');
const busy = ref(false);
const conflict = ref(false);
const error = ref('');
const status = ref('');
const dirty = computed(() => saved.value !== null && draft.value !== saved.value.text);
watch(dirty, value => emit('dirty', value), { flush: 'sync' });

async function load() {
  busy.value = true;
  error.value = '';
  try {
    const current = await invoke<InstructionSettings>('node_custom_instructions');
    draft.value = current.text;
    saved.value = current;
  } catch (reason) {
    error.value = typeof reason === 'string' ? reason : 'Não foi possível carregar as instruções.';
  } finally {
    busy.value = false;
  }
}

async function save() {
  if (!saved.value || busy.value || !dirty.value) return;
  busy.value = true;
  error.value = '';
  status.value = '';
  try {
    const { applied, settings: current } = await invoke<{ applied: boolean; settings: InstructionSettings }>('node_custom_instructions', {
      settings: { text: draft.value, revision: saved.value.revision }
    });
    saved.value = current;
    if (!applied && dirty.value) {
      conflict.value = true;
      return;
    }
    draft.value = current.text;
    conflict.value = false;
    status.value = current.text ? 'Instruções salvas.' : 'Instruções apagadas.';
  } catch (reason) {
    error.value = typeof reason === 'string' ? reason : 'Não foi possível salvar as instruções. Seu texto continua no campo.';
  } finally {
    busy.value = false;
  }
}

function useSaved() {
  if (saved.value) draft.value = saved.value.text;
  conflict.value = false;
}
onMounted(load);
</script>

<template>
  <section>
    <h2>Personalidade</h2>
    <p v-if="busy && !saved" class="settings-muted" role="status">Carregando instruções…</p>
    <form v-if="saved" class="settings-group" @submit.prevent="save">
      <label for="custom-instructions" class="settings-group-title">Instruções personalizadas</label>
      <div class="personality-field">
        <p id="instruction-scope" class="settings-row-subtitle">Diga como prefere receber as respostas.</p>
        <textarea id="custom-instructions" v-model="draft" rows="7" maxlength="2000" :disabled="busy"
          aria-describedby="instruction-scope instruction-scope-more instruction-length" @input="status = ''; error = ''"></textarea>
        <p id="instruction-length" class="settings-row-subtitle">{{ draft.length }} de 2.000 caracteres</p>
        <div class="personality-footer">
          <button type="button" class="settings-quiet" :disabled="busy || !draft" @click="draft = ''; status = ''; error = ''">Limpar campo</button>
          <button type="submit" class="settings-primary" :disabled="busy || !dirty"><SettingsIcon name="check" />{{ busy ? 'Salvando…' : conflict ? 'Salvar minha versão' : 'Salvar' }}</button>
        </div>
      </div>
      <div v-if="conflict" class="personality-conflict" role="alert">
        <p class="settings-error">Outro dispositivo alterou as instruções. Confira a versão salva antes de substituí-la.</p>
        <blockquote class="saved-instructions">{{ saved.text || 'Instruções apagadas' }}</blockquote>
        <button type="button" :disabled="busy" @click="useSaved"><SettingsIcon name="refresh" />Usar versão salva</button>
      </div>
      <details class="settings-help">
        <summary>Saiba mais</summary>
        <p id="instruction-scope-more">Vale para o chat e o hands-free em todos os seus dispositivos.</p>
      </details>
    </form>
    <p v-if="error" class="settings-error personality-message" role="alert">{{ error }}</p>
    <div v-if="!saved && !busy && error" class="settings-actions"><button type="button" @click="load"><SettingsIcon name="refresh" />Tentar novamente</button></div>
    <p v-if="status" class="settings-status personality-message" role="status"><span class="settings-dot settings-dot--ok"></span>{{ status }}</p>
  </section>
</template>

<style scoped>
.personality-field { display: grid; gap: 10px; }
.personality-field textarea { min-height: 9rem; line-height: 1.5; resize: vertical; }
.personality-footer { display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 8px; }
#instruction-length { margin-top: -4px; text-align: right; }
.personality-conflict { display: grid; gap: 10px; justify-items: start; }
.personality-message { margin-top: 12px; }
.saved-instructions { justify-self: stretch; margin: 0; padding: 10px 12px; border-left: 3px solid var(--line-strong); color: var(--muted); white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
