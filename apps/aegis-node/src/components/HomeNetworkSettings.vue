<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import { locationApi } from '../services/domains';

interface HomeNetworkStatus {
  supported: boolean;
  paired: boolean;
  configured: boolean;
  canSave: boolean;
  preciseLocation: boolean;
  backgroundLocation: boolean;
  locationEnabled: boolean;
  state: 'home' | 'away' | 'unknown';
  networks: { id: string; name: string | null; accessPointCount: number }[];
  saved?: boolean;
  removed?: boolean;
}

const state = ref<HomeNetworkStatus | null>(null);
const busy = ref(false);
const feedback = ref('');
const stateText = {
  home: 'Wi-Fi de casa detectado neste celular.',
  away: 'O Wi-Fi atual não está cadastrado como casa.',
  unknown: 'O celular ainda não confirmou o Wi-Fi de casa.',
};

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
});
onBeforeUnmount(() => {
  document.removeEventListener('visibilitychange', refreshVisible);
  window.removeEventListener('aegis-app-visibility', refreshVisible);
});
</script>

<template>
  <section class="settings-card" aria-labelledby="home-network-title">
    <h4 id="home-network-title">Redes Wi-Fi de casa</h4>
    <p class="settings-muted">Em Dispositivos, selecione <strong>Usar como meu celular</strong>. Conecte-se a cada rede ou ponto de acesso doméstico que quiser cadastrar. Os nomes das redes ficam neste celular.</p>
    <p v-if="state && !state.paired" role="status">Pareie este celular para cadastrar o Wi-Fi de casa.</p>
    <template v-else-if="state?.supported">
      <p role="status">{{ stateText[state.state] }}</p>
      <ul v-if="state.networks?.length">
        <li v-for="network in state.networks" :key="network.id" class="settings-card-header">
          <div><strong>{{ network.name || 'Rede cadastrada anteriormente' }}</strong><br><small>{{ network.accessPointCount }} {{ network.accessPointCount === 1 ? 'ponto de acesso' : 'pontos de acesso' }}</small></div>
          <button type="button" :disabled="busy" :aria-label="`Remover ${network.name || 'rede cadastrada anteriormente'}`" @click="update('removeHomeNetwork', network.id)">Remover</button>
        </li>
      </ul>
      <p v-if="!state.locationEnabled" class="settings-muted">Ative a localização no Android para que a Aegis possa identificar o Wi-Fi.</p>
      <p v-else-if="!state.backgroundLocation" class="settings-muted">Para verificar com a tela bloqueada, permita a localização o tempo todo no Android.</p>
      <div class="settings-actions">
        <button v-if="!state.preciseLocation" type="button" :disabled="busy" @click="update('precise')">Permitir localização precisa</button>
        <button v-else-if="!state.backgroundLocation" type="button" :disabled="busy" @click="update('background')">Permitir em segundo plano</button>
        <button type="button" :disabled="busy || !state.canSave" @click="update('saveHomeNetwork')">Adicionar Wi-Fi atual</button>
      </div>
    </template>
    <p v-if="feedback" class="settings-error" role="status">{{ feedback }}</p>
  </section>
</template>
