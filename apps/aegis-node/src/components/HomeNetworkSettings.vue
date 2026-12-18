<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { locationApi, type LocationSettings } from '../services/domains';
import { nodeServices } from '../services/nodes';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';

interface HomeNetwork {
  id: string;
  name: string | null;
  accessPointCount: number;
  quietStartMinutes: number;
  quietEndMinutes: number;
}

interface HomeNetworkStatus {
  supported: boolean;
  paired: boolean;
  configured: boolean;
  canSave: boolean;
  wifiIdentified: boolean;
  preciseLocation: boolean;
  backgroundLocation: boolean;
  locationEnabled: boolean;
  state: 'home' | 'away' | 'unknown';
  networks: HomeNetwork[];
  saved?: boolean;
  removed?: boolean;
}

const state = ref<HomeNetworkStatus | null>(null);
const isReferencePhone = ref<boolean | null>(null);
const busy = ref(false);
const feedback = ref('');
const quietHours = ref<{ networkId: string; start: string; end: string } | null>(null);
const stateText = computed(() => {
  const current = state.value;
  if (!current?.locationEnabled || !current.preciseLocation) return '';
  if (!current.wifiIdentified) return 'A Aegis não conseguiu identificar o Wi-Fi atual. Confira a conexão Wi-Fi deste celular.';
  if (current.state === 'home') return 'Wi-Fi de casa detectado neste celular.';
  if (!current.canSave) return 'O limite de pontos de acesso foi atingido. Remova uma rede cadastrada para adicionar outra.';
  if (!current.configured) return 'Cadastre o Wi-Fi atual para confirmar quando você estiver em casa.';
  return current.state === 'away'
    ? 'O Wi-Fi atual não está cadastrado como casa.'
    : 'Este ponto de acesso do Wi-Fi ainda não foi cadastrado.';
});

async function loadReferencePhone() {
  try {
    const { state: pairing, node } = await nodeServices.status();
    if (pairing !== 'paired' || !node) return;
    const { sourceNodeId } = await locationApi<LocationSettings>('settings');
    isReferencePhone.value = sourceNodeId === node.id;
  } catch {
    isReferencePhone.value = null;
  }
}

const stateDot = computed(() => state.value?.state === 'home' ? 'settings-dot--ok' : 'settings-dot--warn');

function timeLabel(minutes: number): string {
  const hours = String(Math.floor(minutes / 60)).padStart(2, '0');
  const remainder = String(minutes % 60).padStart(2, '0');
  return `${hours}:${remainder}`;
}

function timeMinutes(value: string): number | null {
  if (!/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(value)) return null;
  const [hours, minutes] = value.split(':').map(Number);
  return hours * 60 + minutes;
}

const quietHoursValid = computed(() => {
  if (!quietHours.value) return false;
  const start = timeMinutes(quietHours.value.start);
  const end = timeMinutes(quietHours.value.end);
  return start !== null && end !== null && start !== end;
});

function editQuietHours(network: HomeNetwork) {
  feedback.value = '';
  quietHours.value = { networkId: network.id, start: timeLabel(network.quietStartMinutes), end: timeLabel(network.quietEndMinutes) };
}

async function saveQuietHours() {
  if (busy.value || !quietHours.value) return;
  const { networkId, start, end } = quietHours.value;
  const quietStartMinutes = timeMinutes(start);
  const quietEndMinutes = timeMinutes(end);
  if (quietStartMinutes === null || quietEndMinutes === null || quietStartMinutes === quietEndMinutes) return;
  busy.value = true;
  feedback.value = '';
  try {
    const result = await locationApi<HomeNetworkStatus>('setHomeQuietHours', { networkId, quietStartMinutes, quietEndMinutes });
    if (result.saved) {
      state.value = result;
      quietHours.value = null;
    } else feedback.value = 'Não foi possível salvar o horário de silêncio desta rede.';
  } catch {
    feedback.value = 'Não foi possível salvar o horário de silêncio desta rede.';
  } finally {
    busy.value = false;
  }
}

async function update(operation: 'homeNetworkStatus' | 'saveHomeNetwork' | 'removeHomeNetwork' | 'precise' | 'background' = 'homeNetworkStatus', networkId?: string) {
  if (busy.value) return;
  busy.value = true;
  feedback.value = '';
  try {
    if (operation === 'precise' || operation === 'background') {
      await locationApi('requestPermission', { background: operation === 'background', precise: true });
      state.value = await locationApi<HomeNetworkStatus>('homeNetworkStatus');
    } else {
      state.value = await locationApi<HomeNetworkStatus>(operation, networkId ? { networkId } : undefined);
      if (operation === 'saveHomeNetwork' && !state.value.saved) feedback.value = 'Não foi possível cadastrar o Wi-Fi atual.';
      if (operation === 'removeHomeNetwork' && !state.value.removed) feedback.value = 'Não foi possível remover esta rede.';
    }
  } catch {
    state.value = null;
    feedback.value = 'Não foi possível consultar o Wi-Fi de casa neste celular.';
  } finally {
    busy.value = false;
  }
}
function refreshVisible() {
  if (document.visibilityState === 'visible') void update();
}
onMounted(() => {
  document.addEventListener('visibilitychange', refreshVisible);
  window.addEventListener('aegis-app-visibility', refreshVisible);
  refreshVisible();
  void loadReferencePhone();
});
onBeforeUnmount(() => {
  document.removeEventListener('visibilitychange', refreshVisible);
  window.removeEventListener('aegis-app-visibility', refreshVisible);
});
</script>

<template>
  <section class="settings-group" aria-label="Redes Wi-Fi de casa">
    <h3 class="settings-group-title" aria-hidden="true">Wi-Fi de casa</h3>
    <p v-if="state && !state.paired" class="settings-status" role="status"><span class="settings-dot settings-dot--warn" aria-hidden="true"></span>Pareie este celular para cadastrar o Wi-Fi de casa.</p>
    <template v-else-if="state?.supported">
      <div v-if="isReferencePhone === true" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="phone" /></span><div class="settings-row-text"><span class="settings-row-subtitle">Este é o seu celular para localização e Wi-Fi de casa.</span></div></div>
      <div v-else-if="isReferencePhone === false" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="phone" /></span><div class="settings-row-text"><span class="settings-row-subtitle">Em Dispositivos, selecione <strong>Usar como meu celular</strong> para que este Android confirme o Wi-Fi de casa.</span></div></div>
      <p v-if="stateText" class="settings-status" role="status"><span class="settings-dot" :class="stateDot" aria-hidden="true"></span>{{ stateText }}</p>
      <ul v-if="state.networks?.length" class="home-network-list" role="list">
        <li v-for="network in state.networks" :key="network.id">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="wifi" /></span>
          <div class="settings-row-text">
            <strong class="settings-row-title">{{ network.name || 'Rede cadastrada anteriormente' }}</strong>
            <span class="settings-row-subtitle">{{ network.accessPointCount }} {{ network.accessPointCount === 1 ? 'ponto de acesso' : 'pontos de acesso' }} · Silêncio das {{ timeLabel(network.quietStartMinutes) }} às {{ timeLabel(network.quietEndMinutes) }}</span>
          </div>
          <div v-if="quietHours?.networkId !== network.id" class="home-network-actions">
            <button type="button" class="settings-icon-button" :disabled="busy || !!quietHours" :aria-label="`Ajustar silêncio de ${network.name || 'rede cadastrada anteriormente'}`" title="Ajustar silêncio" @click="editQuietHours(network)"><SettingsIcon name="clock" /></button>
            <button type="button" class="settings-icon-button settings-danger" :disabled="busy || !!quietHours" :aria-label="`Remover ${network.name || 'rede cadastrada anteriormente'}`" title="Remover" @click="update('removeHomeNetwork', network.id)"><SettingsIcon name="trash" /></button>
          </div>
        </div>
        <form v-if="quietHours?.networkId === network.id" class="settings-form" @submit.prevent="saveQuietHours">
          <label>Início do silêncio <input v-model="quietHours.start" type="time" required></label>
          <label>Fim do silêncio <input v-model="quietHours.end" type="time" required></label>
          <p class="settings-muted">Os horários seguem o relógio do celular. Use horários diferentes, por exemplo, 00:00 a 08:00.</p>
          <div class="settings-actions">
            <button type="submit" :disabled="busy || !quietHoursValid">Salvar horário</button>
            <button type="button" :disabled="busy" @click="quietHours = null; feedback = ''">Cancelar</button>
          </div>
        </form>
        </li>
      </ul>
      <div v-if="!state.locationEnabled || !state.preciseLocation || !state.backgroundLocation" class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="crosshair" /></span>
        <div class="settings-row-text">
          <span v-if="!state.locationEnabled" class="settings-row-subtitle">Ative a localização no Android para que a Aegis possa identificar o Wi-Fi.</span>
          <span v-else-if="!state.preciseLocation" class="settings-row-subtitle">A localização precisa permite identificar o Wi-Fi atual.</span>
          <span v-else class="settings-row-subtitle">Para verificar com a tela bloqueada, permita a localização o tempo todo no Android.</span>
        </div>
        <button v-if="!state.preciseLocation" type="button" :disabled="busy" @click="update('precise')">Permitir localização precisa</button>
        <button v-else-if="!state.backgroundLocation" type="button" :disabled="busy" @click="update('background')">Permitir em segundo plano</button>
      </div>
      <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="plus" /></span><div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="busy || !!quietHours || !state.canSave" @click="update('saveHomeNetwork')">Adicionar Wi-Fi atual</button></div></div>
      <details class="settings-help"><summary>Saiba mais</summary><p>Os nomes das redes cadastradas ficam neste celular.</p></details>
    </template>
    <p v-if="feedback" class="settings-error" role="status">{{ feedback }}</p>
  </section>
</template>

<style scoped>
.home-network-actions { display: flex; flex: none; gap: 4px; }
/* The networks stay a list (one item per network, its quiet-hours form inside) for assistive technology. */
.settings-group > .home-network-list { padding: 0; list-style: none; }
.home-network-list > li + li { border-top: 1px solid var(--line); }
.home-network-list .settings-form { margin: 0; padding: 12px 16px; border-top: 1px solid var(--line); }
</style>
