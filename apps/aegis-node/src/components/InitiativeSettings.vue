<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { coveragePercent, coverageText, dayText, lateText, nextLookText, subjectDetail, tooBigText, type InitiativeScreen } from '../services/initiative';

const screen = ref<InitiativeScreen | null>(null);
const busy = ref(false);
const error = ref('');
// Only a running initiative promises a next look, warns of delay or reports a failure: a paused one does none of it.
const running = computed(() => screen.value?.state === 'active');

async function load() {
  busy.value = true;
  error.value = '';
  try { screen.value = await invoke<InitiativeScreen>('node_initiative'); }
  catch (reason) { error.value = typeof reason === 'string' ? reason : 'Não foi possível carregar a iniciativa.'; }
  finally { busy.value = false; }
}
onMounted(load);
</script>

<template>
  <section>
    <h2>Iniciativa</h2>
    <p v-if="busy && !screen" class="settings-muted" role="status">Carregando…</p>
    <template v-if="screen">
      <p v-if="screen.state === 'none'" class="settings-row-subtitle">A iniciativa não está ligada. Peça à Aegis na conversa para pensar e pesquisar por conta própria.</p>
      <p v-else-if="!screen.status" class="settings-row-subtitle">Ainda não olhei nada. A primeira olhada vem num momento calmo.</p>
      <template v-else>
        <p v-if="screen.state === 'paused'" class="settings-row-subtitle">A iniciativa está pausada. Não vou olhar nada até você ligar de novo.</p>
        <p v-else-if="!running" class="settings-row-subtitle">A iniciativa não está ativa.</p>
        <div class="settings-group" role="group" aria-labelledby="initiative-memory">
          <h3 id="initiative-memory" class="settings-group-title">Suas memórias</h3>
          <div class="settings-row initiative-row">
            <div class="settings-row-text">
              <span class="settings-row-title">{{ coverageText(screen.status) }}</span>
              <span class="usage-bar" aria-hidden="true"><span :style="{ width: coveragePercent(screen.status) + '%' }"></span></span>
              <span class="settings-row-subtitle">Meu compromisso é passar por todas elas a cada {{ screen.status.boundDays }} dias.</span>
              <span v-if="running && screen.status.late" class="settings-error" role="alert">{{ lateText(screen.status) }}</span>
              <span v-else-if="screen.status.tooBig" :class="running ? 'settings-error' : 'settings-row-subtitle'" :role="running ? 'alert' : undefined">{{ tooBigText(screen.status) }}</span>
              <span v-if="running && screen.status.problem" class="settings-error" role="alert">Falha atual: {{ screen.status.problem }}.</span>
              <span v-if="running" class="settings-row-subtitle">{{ nextLookText(screen.status) }}</span>
            </div>
          </div>
        </div>
        <div class="settings-group" role="group" aria-labelledby="initiative-subjects">
          <h3 id="initiative-subjects" class="settings-group-title">O que investiguei</h3>
          <p v-if="!screen.status.subjects?.length" class="settings-row-subtitle">Ainda não investiguei nenhum assunto.</p>
          <div v-for="item in screen.status.subjects ?? []" :key="item.subject + item.date" class="settings-row initiative-row">
            <div class="settings-row-text">
              <span class="settings-row-title">{{ item.subject }}</span>
              <span class="settings-row-subtitle">{{ subjectDetail(item) }}</span>
              <span v-if="item.question" class="settings-row-subtitle">Pergunta pública: {{ item.question }}</span>
              <span v-if="item.next" class="settings-row-subtitle">Volto a olhar em {{ dayText(item.next) }}.</span>
            </div>
          </div>
        </div>
      </template>
    </template>
    <p v-if="error" class="settings-error" role="alert">{{ error }}</p>
    <div class="settings-actions"><button type="button" :disabled="busy" @click="load"><SettingsIcon name="refresh" />Atualizar</button></div>
  </section>
</template>

<style scoped>
.initiative-row { align-items: flex-start; }
.initiative-row .settings-row-text { min-width: 0; overflow-wrap: anywhere; }
.usage-bar { display: block; height: 6px; margin: 6px 0; border-radius: 3px; background: var(--line-strong); overflow: hidden; }
.usage-bar > span { display: block; height: 100%; background: var(--accent, currentColor); }
</style>
