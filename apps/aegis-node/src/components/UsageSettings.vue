<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { barPercent, dollars, lineDetail, periodLabels, purposeLabel, type AiUsage, type AiUsagePeriod } from '../services/aiUsage';

const usage = ref<AiUsage | null>(null);
const key = ref<AiUsagePeriod['key']>('today');
const busy = ref(false);
const error = ref('');
const period = computed(() => usage.value?.periods.find(item => item.key === key.value) ?? null);

async function load() {
  busy.value = true;
  error.value = '';
  try { usage.value = await invoke<AiUsage>('node_ai_usage'); }
  catch (reason) { error.value = typeof reason === 'string' ? reason : 'Não foi possível carregar o uso de IA.'; }
  finally { busy.value = false; }
}
onMounted(load);
</script>

<template>
  <section>
    <h2>Uso de IA</h2>
    <p v-if="busy && !usage" class="settings-muted" role="status">Carregando…</p>
    <template v-if="usage">
      <div class="usage-periods" role="group" aria-label="Período">
        <button v-for="(label, id) in periodLabels" :key="id" type="button" :aria-pressed="key === id" :class="{ 'settings-primary': key === id }" @click="key = id">{{ label }}</button>
      </div>
      <div v-if="period" class="settings-group" role="group" aria-labelledby="usage-total">
        <h3 id="usage-total" class="settings-group-title">Total estimado: {{ dollars(period.costUsd) }}</h3>
        <p v-if="!period.lines.length" class="settings-row-subtitle">Nenhuma chamada a um modelo neste período.</p>
        <div v-for="line in period.lines" :key="line.purpose" class="settings-row usage-row">
          <div class="settings-row-text">
            <span class="settings-row-title">{{ purposeLabel(line.purpose) }}</span>
            <span class="settings-row-subtitle">{{ lineDetail(line) }}</span>
            <span class="usage-bar" aria-hidden="true"><span :style="{ width: barPercent(line, period.lines) + '%' }"></span></span>
          </div>
          <span class="usage-cost">{{ line.costUsd > 0 ? dollars(line.costUsd) : '—' }}</span>
        </div>
      </div>
      <details class="settings-help">
        <summary>Saiba mais</summary>
        <p>{{ usage.estimate }} O uso fica guardado por 13 meses, sem nenhum texto das conversas. A Aegis só mostra este total: não avisa nem limita nada.</p>
      </details>
    </template>
    <p v-if="error" class="settings-error" role="alert">{{ error }}</p>
    <div class="settings-actions"><button type="button" :disabled="busy" @click="load"><SettingsIcon name="refresh" />Atualizar</button></div>
  </section>
</template>

<style scoped>
.usage-periods { display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 12px; }
.usage-row { align-items: flex-start; }
.usage-cost { font-variant-numeric: tabular-nums; white-space: nowrap; }
.usage-bar { display: block; height: 6px; margin-top: 6px; border-radius: 3px; background: var(--line-strong); overflow: hidden; }
.usage-bar > span { display: block; height: 100%; background: var(--accent, currentColor); }
</style>
