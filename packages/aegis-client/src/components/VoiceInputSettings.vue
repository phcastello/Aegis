<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import { getPreferredVoiceInput, listVoiceInputs, setPreferredVoiceInput } from '../services/voiceInput';
import SettingsIcon from './SettingsIcon.vue';
const inputs = ref<MediaDeviceInfo[]>([]);
const selected = ref(getPreferredVoiceInput());
const message = ref('');
const supported = !!navigator.mediaDevices?.enumerateDevices;
let disposed = false;
let refreshSequence = 0;
const failed = ref(false);
async function refresh() {
  const sequence = ++refreshSequence;
  try {
    const devices = await listVoiceInputs();
    if (disposed || sequence !== refreshSequence) return;
    failed.value = false;
    inputs.value = devices;
    selected.value = getPreferredVoiceInput();
    // Hidden labels/IDs before permission do not prove that a saved input vanished.
    const namedDevices = devices.some(device => device.label);
    message.value = selected.value && namedDevices && !devices.some(device => device.deviceId === selected.value)
      ? 'A entrada salva não foi encontrada. A próxima gravação tentará a entrada padrão se ela continuar indisponível.'
      : devices.length ? 'Os nomes podem aparecer após você permitir uma gravação. A seleção vale para a próxima captura.'
        : 'Nenhuma entrada visível. Confira as permissões e os dispositivos do sistema.';
  } catch { if (!disposed && sequence === refreshSequence) { failed.value = true; message.value = 'Não foi possível listar as entradas. A gravação ainda pode usar o microfone padrão.'; } }
}
function select(event: Event) {
  selected.value = (event.target as HTMLSelectElement).value;
  setPreferredVoiceInput(selected.value);
  message.value = 'Preferência salva nesta instalação. Será usada na próxima gravação.';
}
function onVisible() { if (document.visibilityState === 'visible') void refresh(); }
onMounted(() => { void refresh(); navigator.mediaDevices?.addEventListener?.('devicechange', refresh); window.addEventListener('focus', refresh); document.addEventListener('visibilitychange', onVisible); });
onBeforeUnmount(() => { disposed = true; navigator.mediaDevices?.removeEventListener?.('devicechange', refresh); window.removeEventListener('focus', refresh); document.removeEventListener('visibilitychange', onVisible); });
</script>
<template>
  <div class="settings-group voice-input-settings" role="group" aria-labelledby="voice-input-title">
    <h3 id="voice-input-title" class="settings-group-title">Microfone</h3>
    <template v-if="supported">
      <div class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
        <div class="settings-row-text">
          <label class="settings-row-title" for="voice-input-device">Entrada de áudio</label>
          <select id="voice-input-device" :value="selected" @change="select">
            <option value="">Padrão do sistema</option>
            <option v-if="selected && !inputs.some(input => input.deviceId === selected)" :value="selected">Entrada salva (indisponível ou sem permissão)</option>
            <option v-for="(input, index) in inputs.filter(input => input.deviceId && input.deviceId !== 'default')" :key="input.deviceId" :value="input.deviceId">{{ input.label || `Microfone ${index + 1}` }}</option>
          </select>
        </div>
      </div>
      <p class="settings-muted voice-input-status" role="status">{{ message }}<button v-if="failed" type="button" class="settings-quiet" @click="refresh()">Tentar novamente</button></p>
    </template>
    <p v-else class="settings-muted voice-input-status">A plataforma não permite listar entradas. Será usado o padrão do sistema.</p>
    <details class="settings-help">
      <summary>Saiba mais</summary>
      <p>Esta seleção vale para gravações pelo chat e fica nesta instalação. O hands-free Android usa a entrada nativa do sistema.</p>
      <p>Sem sinal no Windows? Confira a entrada escolhida, o acesso ao microfone nas configurações de privacidade, o dispositivo de gravação e a sessão remota. Esses pontos são verificações, não uma causa diagnosticada.</p>
    </details>
  </div>
</template>
<style scoped>
select { margin-top: 6px; }
.voice-input-status { font-size: .8125rem; }
</style>
