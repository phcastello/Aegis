<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { onMounted } from 'vue';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { useDiagnostics } from '../composables/useDiagnostics';
const { runtime, checking, message, platformLabel, backendLabel, retry } = useDiagnostics();
onMounted(() => { void retry(); });
</script>
<template>
  <section class="diagnostics settings-group" :aria-busy="checking" aria-label="Diagnóstico técnico">
    <dl aria-live="polite">
      <div class="settings-row"><dt><span class="settings-row-icon"><SettingsIcon name="monitor" /></span>Plataforma</dt><dd>{{ platformLabel === 'Unsupported' ? 'Não suportada' : platformLabel === 'Unknown' ? 'Não identificada' : platformLabel }}</dd></div>
      <div class="settings-row"><dt><span class="settings-row-icon"><SettingsIcon name="activity" /></span>Servidor</dt><dd><span class="settings-dot" :class="checking ? 'settings-dot--off' : backendLabel === 'Connected' ? 'settings-dot--ok' : 'settings-dot--error'"></span>{{ checking ? 'Verificando…' : backendLabel === 'Connected' ? 'Disponível' : 'Indisponível' }}<button type="button" class="settings-icon-button" :disabled="checking" :aria-label="checking ? 'Verificando…' : 'Verificar conexão'" :title="checking ? 'Verificando…' : 'Verificar conexão'" @click="retry"><SettingsIcon name="refresh" /></button></dd></div>
    </dl>
    <small v-if="runtime?.backendUrl">{{ runtime.backendUrl }}</small>
    <p v-if="message" role="status">{{ message }}</p>
  </section>
</template>
<style scoped>
.diagnostics > dl { display: block; padding: 0; }
.diagnostics > dl > div + div { border-top: 1px solid var(--line); }
.diagnostics dt { display: flex; flex: 1 1 0; align-items: center; gap: 12px; min-width: min(7rem, 100%); margin: 0; color: var(--text); font-size: .9375rem; font-weight: 500; }
.diagnostics dd { display: flex; align-items: center; color: var(--muted); font-size: .875rem; }
.diagnostics dd button { margin-left: 8px; }
.diagnostics small { font-size: .8125rem; overflow-wrap: anywhere; }
</style>
