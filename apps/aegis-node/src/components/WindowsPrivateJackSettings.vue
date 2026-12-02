<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import { listen, type UnlistenFn } from '@tauri-apps/api/event';

type Operation = 'status' | 'test' | 'confirm' | 'clear';
interface JackStatus {
  state: 'unavailable' | 'ready' | 'testing' | 'tested' | 'confirmed';
  canConfirm: boolean;
}

const status = ref<JackStatus | null>(null);
const pending = ref<Operation | null>(null);
const error = ref('');
const state = computed(() => pending.value === 'test' ? 'testing' : status.value?.state);
let unlisten: UnlistenFn | undefined;
let disposed = false;
let refreshQueued = false;

const failures: Record<Operation, string> = {
  status: 'Não foi possível verificar a saída do fone.',
  test: 'O teste não confirmou que a fala para ao retirar o plugue. Tente novamente com o fone conectado.',
  confirm: 'Não foi possível confirmar esta conexão. Reconecte o mesmo fone e tente novamente.',
  clear: 'Não foi possível revogar a confirmação.',
};

function refreshVisible() {
  if (document.visibilityState === 'visible') void run('status');
}

async function run(operation: Operation) {
  if (disposed) return;
  if (pending.value) {
    if (operation === 'status') refreshQueued = true;
    return;
  }
  pending.value = operation;
  if (operation !== 'status') error.value = '';
  try {
    const result = await invoke<JackStatus>('node_windows_private_jack', { operation });
    if (disposed) return;
    status.value = result;
    if (operation === 'test' && result.state !== 'tested') error.value = failures.test;
    if (operation === 'confirm' && result.state !== 'confirmed') error.value = failures.confirm;
    if (operation === 'status' && error.value === failures.status) error.value = '';
  } catch {
    if (disposed) return;
    if (operation === 'status') status.value = null;
    else refreshQueued = true;
    error.value = failures[operation];
  } finally {
    if (!disposed) {
      pending.value = null;
      if (refreshQueued) {
        refreshQueued = false;
        refreshVisible();
      }
    }
  }
}

onMounted(async () => {
  window.addEventListener('focus', refreshVisible);
  document.addEventListener('visibilitychange', refreshVisible);
  try {
    const stop = await listen('aegis-windows-private-jack-changed', refreshVisible);
    if (disposed) { stop(); return; }
    unlisten = stop;
  } catch { /* Read current status when the settings regain focus. */ }
  refreshVisible();
});

onUnmounted(() => {
  disposed = true;
  unlisten?.();
  window.removeEventListener('focus', refreshVisible);
  document.removeEventListener('visibilitychange', refreshVisible);
});
</script>

<template>
  <section class="settings-card" aria-labelledby="windows-private-jack-title">
    <h4 id="windows-private-jack-title">Fone com fio (P2)</h4>
    <p v-if="state === 'unavailable'" role="status">
      A saída padrão precisa ser um conector P2 com detecção de plugue para fazer o teste.
    </p>
    <template v-else-if="state === 'ready'">
      <p>Use uma porta dedicada ao fone. Durante o teste, retire o plugue da porta do computador e confira se o som para.</p>
      <p>Com extensor ou splitter, o Windows só detecta o plugue que entra no computador.</p>
      <div class="settings-actions">
        <button type="button" :disabled="pending !== null" @click="run('test')">Testar fone</button>
      </div>
    </template>
    <p v-else-if="state === 'testing'" role="status">Retire o plugue da porta do computador enquanto o som toca.</p>
    <template v-else-if="state === 'tested'">
      <p role="status">{{ status?.canConfirm
        ? 'Confirme só se o som saiu pelo fone e parou ao retirar o plugue do computador.'
        : 'Reconecte o mesmo fone e selecione a saída do P2 no Windows para confirmar.' }}</p>
      <div class="settings-actions">
        <button type="button" :disabled="!status?.canConfirm || pending !== null" @click="run('confirm')">Ouvi só no fone</button>
        <button v-if="status?.canConfirm" type="button" :disabled="pending !== null" @click="run('test')">Refazer teste</button>
      </div>
    </template>
    <template v-else-if="state === 'confirmed'">
      <p role="status">Saída privada confirmada. A confirmação vale para esta conexão do fone.</p>
      <p>Se trocar o que está ligado ao extensor ou splitter, revogue a confirmação primeiro.</p>
      <div class="settings-actions">
        <button type="button" :disabled="pending !== null" @click="run('clear')">Revogar confirmação</button>
      </div>
    </template>
    <p v-else-if="!error" role="status">Verificando a saída de áudio…</p>
    <p v-if="error" class="settings-error" role="alert">{{ error }}</p>
  </section>
</template>
