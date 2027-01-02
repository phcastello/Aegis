<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { useTripCopy } from '../composables/useTripCopy';
import { tripsApi, domainError } from '../services/domains';
import { dayLabel, deviceHour, groupByDay, hourLabel, kindLabels, savedLabel, zoneName, type TripItem } from '../services/trips';

// `loading`: the identity check is still running, so no node id yet. The kept copy is shown meanwhile.
const props = defineProps<{ nodeId: string | null; loading?: boolean }>();
const { copy, failed, busy, refresh, preview } = useTripCopy();
const error = ref('');
const confirming = ref<string | null>(null);
let askedAt = 0; // a double tap must not count as "ask" and "confirm"
const deleting = ref(false);
const copied = ref<string | null>(null);
const deviceZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
const answer = computed(() => copy.value?.answer.trip ?? null);
const days = computed(() => groupByDay(answer.value?.items ?? []));

async function load(after = false) { error.value = ''; if (props.nodeId) await refresh(props.nodeId, after); }
onMounted(() => { if (!props.nodeId) preview(); void load(); });
async function remove(item: TripItem) {
  if (deleting.value) return;
  if (confirming.value !== item.itemId) { confirming.value = item.itemId; askedAt = Date.now(); return; }
  if (Date.now() - askedAt < 700) return;
  confirming.value = null; error.value = ''; deleting.value = true;
  try { await tripsApi('remove', undefined, item.itemId); await load(true); }
  catch (reason) { error.value = domainError(reason, 'Não foi possível apagar agora.'); }
  finally { deleting.value = false; }
}
async function copyCode(item: TripItem) {
  try { await navigator.clipboard.writeText(item.code ?? ''); copied.value = item.itemId; setTimeout(() => { if (copied.value === item.itemId) copied.value = null; }, 2500); }
  catch { /* the code stays on screen */ }
}
const when = (item: TripItem) => hourLabel(item.start);
</script>

<template>
  <section aria-labelledby="trip-title">
    <h2 id="trip-title">Viagem</h2>
    <p v-if="!nodeId && !loading" class="settings-muted">Este aparelho ainda não está pareado. Pareie em Dispositivos para ver a viagem.</p>
    <template v-else>
      <p v-if="(busy || loading) && !copy" class="settings-muted" role="status">Carregando…</p>
      <p v-if="failed && copy" class="settings-muted" role="status" data-testid="trip-offline">Sem conexão. Atualizado em {{ savedLabel(copy.savedAt) }}.</p>
      <p v-else-if="failed" class="settings-error" role="alert" data-testid="trip-nocopy">Sem conexão e sem cópia guardada neste aparelho.</p>
      <p v-else-if="copy" class="settings-muted" data-testid="trip-updated">Atualizado em {{ savedLabel(copy.savedAt) }}.</p>
      <div v-if="answer && answer.missing.length" class="settings-group" role="group" aria-labelledby="trip-missing">
        <h3 id="trip-missing" class="settings-group-title">Falta</h3>
        <p v-for="line in answer.missing" :key="line" class="settings-row-subtitle">{{ line }}</p>
      </div>
      <p v-if="answer && !answer.items.length" class="settings-muted" data-testid="trip-empty">Nenhum item. Peça à Aegis: “monta minha viagem”.</p>
      <div v-for="group in days" :key="group.day ?? 'sem-dia'" class="settings-group" role="group" :aria-label="group.day ? dayLabel(group.day) : 'Sem data'">
        <h3 class="settings-group-title">{{ group.day ? dayLabel(group.day) : 'Sem data' }}</h3>
        <div v-for="item in group.items" :key="item.itemId" class="settings-row trip-row" :class="{ 'trip-cancelled': item.cancelled }" :data-item="item.itemId">
          <div class="settings-row-text">
            <span class="settings-row-title">{{ item.title }}<span v-if="item.cancelled"> (cancelado)</span></span>
            <span v-if="when(item)" class="settings-row-subtitle">
              <span class="trip-hour" data-testid="trip-hour">{{ when(item) }}</span>
              <span v-if="zoneName(item.startZone)" class="trip-zone"> (horário de {{ zoneName(item.startZone) }})</span>
              <span v-if="deviceHour(item.start, item.startZone, deviceZone)" class="trip-device" data-testid="trip-device"> · {{ deviceHour(item.start, item.startZone, deviceZone) }}</span>
            </span>
            <span class="settings-row-subtitle">{{ kindLabels[item.kind] }}<template v-if="item.details"> · {{ item.details }}</template></span>
            <span v-if="item.place" class="settings-row-subtitle" data-testid="trip-place">{{ item.place }}</span>
            <span v-if="item.end" class="settings-row-subtitle">{{ item.kind === 'lodging' ? 'Saída' : 'Chegada' }}: {{ dayLabel(item.end) }}<template v-if="hourLabel(item.end)">, {{ hourLabel(item.end) }}</template></span>
            <span v-if="item.code" class="settings-row-subtitle">Código: <strong data-testid="trip-code">{{ item.code }}</strong>
              <button type="button" class="trip-copy" @click="copyCode(item)">{{ copied === item.itemId ? 'Copiado' : 'Copiar' }}</button></span>
            <span v-if="item.check" class="settings-error" role="note">Confira {{ item.check }}.</span>
            <span class="settings-row-subtitle">{{ item.origin }}<template v-if="item.link"> · <a :href="item.link" target="_blank" rel="noopener noreferrer">abrir o e-mail</a></template></span>
          </div>
          <button type="button" :aria-label="`Apagar ${item.title}`" :disabled="deleting" @click="remove(item)"><SettingsIcon name="trash" />{{ confirming === item.itemId ? 'Confirmar' : 'Apagar' }}</button>
        </div>
      </div>
      <p v-if="answer?.hasMore" class="settings-muted">Mostrando os primeiros 100 itens.</p>
      <p v-if="error" class="settings-error" role="alert">{{ error }}</p>
      <div class="settings-actions"><button type="button" :disabled="busy || !nodeId" @click="load()"><SettingsIcon name="refresh" />Atualizar</button></div>
      <details class="settings-help">
        <summary>Saiba mais</summary>
        <p>Para corrigir ou acrescentar algo, fale com a Aegis. Hora, código e endereço ficam guardados neste aparelho e abrem sem internet. O aviso na hora sai do servidor: sem internet ou sem a VPN ele chega atrasado, então para o voo ou o ônibus vale também um alarme do próprio celular.</p>
      </details>
    </template>
  </section>
</template>

<style scoped>
.trip-row { align-items: flex-start; }
.trip-hour { font-variant-numeric: tabular-nums; font-weight: 600; }
.trip-zone, .trip-device { color: var(--muted, #888); font-weight: 400; }
.trip-cancelled .settings-row-title { text-decoration: line-through; }
.trip-copy { margin-left: 8px; }
</style>
