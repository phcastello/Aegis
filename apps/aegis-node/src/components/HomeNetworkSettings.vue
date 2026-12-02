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
  accessPointCount: number;
  saved?: boolean;
  cleared?: boolean;
}

const state = ref<HomeNetworkStatus | null>(null);
const busy = ref(false);
const feedback = ref('');
const stateText = {
  home: 'Wi-Fi de casa detectado neste celular.',
  away: 'O Wi-Fi atual não está cadastrado como casa.',
  unknown: 'O celular ainda não confirmou o Wi-Fi de casa.',
};

async function update(operation: 'homeNetworkStatus' | 'saveHomeNetwork' | 'clearHomeNetwork' | 'precise' | 'background' = 'homeNetworkStatus') {
  if (busy.value) return;
  busy.value = true;
  feedback.value = '';
  try {
    if (operation === 'precise' || operation === 'background') {
      await locationApi('requestPermission', { background: operation === 'background', precise: true });
      state.value = await locationApi<HomeNetworkStatus>('homeNetworkStatus');
    } else {
      state.value = await locationApi<HomeNetworkStatus>(operation);
      if (operation === 'saveHomeNetwork' && !state.value.saved) feedback.value = 'Não foi possível cadastrar o Wi-Fi atual.';
      if (operation === 'clearHomeNetwork' && !state.value.cleared) feedback.value = 'Não foi possível remover o cadastro do Wi-Fi.';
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
    <h4 id="home-network-title">Wi-Fi de casa</h4>
    <p class="settings-muted">Em Dispositivos, selecione este aparelho em <strong>Usar como meu celular</strong>. Depois, cadastre o Wi-Fi enquanto estiver em casa. Os dados da rede ficam no celular.</p>
    <p v-if="state && !state.paired" role="status">Pareie este celular para cadastrar o Wi-Fi de casa.</p>
    <template v-else-if="state?.supported">
      <p role="status">{{ stateText[state.state] }}<template v-if="state.configured"> {{ state.accessPointCount }} {{ state.accessPointCount === 1 ? 'ponto cadastrado' : 'pontos cadastrados' }}.</template></p>
      <p v-if="!state.locationEnabled" class="settings-muted">Ative a localização no Android para que a Aegis possa identificar o Wi-Fi.</p>
      <p v-else-if="!state.backgroundLocation" class="settings-muted">Para verificar com a tela bloqueada, permita a localização o tempo todo no Android.</p>
      <div class="settings-actions">
        <button v-if="!state.preciseLocation" type="button" :disabled="busy" @click="update('precise')">Permitir localização precisa</button>
        <button v-else-if="!state.backgroundLocation" type="button" :disabled="busy" @click="update('background')">Permitir em segundo plano</button>
        <button type="button" :disabled="busy || !state.canSave" @click="update('saveHomeNetwork')">{{ state.configured ? 'Adicionar ponto do Wi-Fi atual' : 'Cadastrar Wi-Fi atual' }}</button>
        <button v-if="state.configured" type="button" :disabled="busy" @click="update('clearHomeNetwork')">Esquecer Wi-Fi de casa</button>
      </div>
    </template>
    <p v-if="feedback" class="settings-error" role="status">{{ feedback }}</p>
  </section>
</template>
