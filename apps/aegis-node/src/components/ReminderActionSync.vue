<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed } from 'vue';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import type { NotificationSettings } from '../services/nodes';
import { actionDiagnosticRows, actionDiagnosticsUnavailable, pendingActionLabel } from '../services/reminderActions';
const props = defineProps<{ settings: NotificationSettings | null }>();
const rows = computed(() => actionDiagnosticRows(props.settings));
const unavailable = computed(() => actionDiagnosticsUnavailable(props.settings));
</script>
<template>
  <div v-if="unavailable || settings?.pendingActions || settings?.failedActions" class="reminder-action-sync settings-group">
    <p v-if="unavailable" class="settings-status" role="status"><span class="settings-dot settings-dot--warn" aria-hidden="true"></span>Consulta das ações locais temporariamente indisponível. Não foi possível confirmar as pendências.<template v-if="settings?.pendingActions || settings?.failedActions || rows.length"> Os dados abaixo são da última leitura.</template></p>
    <p v-if="settings?.pendingActions" class="settings-status" role="status"><span class="settings-dot settings-dot--warn" aria-hidden="true"></span><template v-if="unavailable">Última leitura: </template>{{ pendingActionLabel(settings.pendingActions) }}.<template v-if="!unavailable">{{ ' ' }}{{ settings.actionSyncState === 'syncing' ? 'Enviando ao servidor…' : settings.actionSyncState === 'temporarily_unavailable' ? 'Sincronização temporariamente indisponível; uma nova tentativa será feita quando possível.' : 'A confirmação do servidor está pendente.' }}</template></p>
    <p v-if="settings?.failedActions" class="settings-error" role="status"><span class="settings-dot settings-dot--error" aria-hidden="true"></span><template v-if="unavailable">Última leitura: </template>{{ settings.failedActions }} {{ settings.failedActions === 1 ? 'ação com falha permanente' : 'ações com falha permanente' }}. Confira os detalhes.</p>
    <details v-if="rows.length" class="settings-expander"><summary><span class="settings-row-icon"><SettingsIcon name="activity" /></span><span class="settings-row-text"><span class="settings-row-title">Detalhes das ações locais</span></span></summary><ul><li v-for="(item,index) in rows" :key="index"><strong>{{ item.type }} · {{ item.state }}</strong><small>Idade: {{ item.age }} · {{ item.attempts }} {{ item.attempts === 1 ? 'tentativa' : 'tentativas' }}</small><small>Última tentativa: {{ item.lastAttempt }}</small><small>{{ item.lastResult }} · {{ item.retryScheduled ? 'Retry agendado' : 'Sem retry agendado' }}</small></li></ul></details>
  </div>
</template>
<style scoped>.reminder-action-sync li { margin-block: 10px; }.reminder-action-sync ul { padding-inline-start: 20px; }.reminder-action-sync li small { display: block; }</style>
