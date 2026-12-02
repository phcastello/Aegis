<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { locationApi, type LocationSettings } from '../services/domains';
import { nodeServices } from '../services/nodes';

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
  <section class="settings-card" aria-labelledby="home-network-title">
    <h4 id="home-network-title">Redes Wi-Fi de casa</h4>
    <p v-if="state && !state.paired" role="status">Pareie este celular para cadastrar o Wi-Fi de casa.</p>
    <template v-else-if="state?.supported">
      <p v-if="isReferencePhone === true" class="settings-muted">Este é o seu celular para localização e Wi-Fi de casa.</p>
      <p v-else-if="isReferencePhone === false" class="settings-muted">Em Dispositivos, selecione <strong>Usar como meu celular</strong> para que este Android confirme o Wi-Fi de casa.</p>
      <p v-if="stateText" role="status">{{ stateText }}</p>
      <ul v-if="state.networks?.length" class="home-network-list" role="list">
        <li v-for="network in state.networks" :key="network.id">
          <div class="settings-card-header">
            <div>
              <strong>{{ network.name || 'Rede cadastrada anteriormente' }}</strong>
              <div><small>{{ network.accessPointCount }} {{ network.accessPointCount === 1 ? 'ponto de acesso' : 'pontos de acesso' }} · Silêncio das {{ timeLabel(network.quietStartMinutes) }} às {{ timeLabel(network.quietEndMinutes) }}</small></div>
            </div>
            <div v-if="quietHours?.networkId !== network.id" class="settings-actions">
              <button type="button" :disabled="busy || !!quietHours" :aria-label="`Ajustar silêncio de ${network.name || 'rede cadastrada anteriormente'}`" @click="editQuietHours(network)">Ajustar silêncio</button>
              <button type="button" :disabled="busy || !!quietHours" :aria-label="`Remover ${network.name || 'rede cadastrada anteriormente'}`" @click="update('removeHomeNetwork', network.id)">Remover</button>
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
      <p v-if="!state.locationEnabled" class="settings-muted">Ative a localização no Android para que a Aegis possa identificar o Wi-Fi.</p>
      <p v-else-if="!state.preciseLocation" class="settings-muted">A localização precisa permite identificar o Wi-Fi atual.</p>
      <p v-else-if="!state.backgroundLocation" class="settings-muted">Para verificar com a tela bloqueada, permita a localização o tempo todo no Android.</p>
      <p class="settings-muted">Os nomes das redes cadastradas ficam neste celular.</p>
      <div class="settings-actions">
        <button v-if="!state.preciseLocation" type="button" :disabled="busy" @click="update('precise')">Permitir localização precisa</button>
        <button v-else-if="!state.backgroundLocation" type="button" :disabled="busy" @click="update('background')">Permitir em segundo plano</button>
        <button type="button" :disabled="busy || !!quietHours || !state.canSave" @click="update('saveHomeNetwork')">Adicionar Wi-Fi atual</button>
      </div>
    </template>
    <p v-if="feedback" class="settings-error" role="status">{{ feedback }}</p>
  </section>
</template>

<style scoped>
.home-network-list { display: grid; gap: 12px; list-style: none; padding: 0; }
.home-network-list > li { border-block-start: 1px solid var(--line); padding-block-start: 12px; }
</style>
