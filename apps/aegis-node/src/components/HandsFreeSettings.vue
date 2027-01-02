<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { listen, type UnlistenFn } from '@tauri-apps/api/event';
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { batteryRateDifference, batteryRunsForComparison, latestBatteryRuns, type HandsFreeBatteryMode, type HandsFreeMediaReferenceStatus } from '../services/handsFree';
import { useHandsFreeSettings } from '../composables/useHandsFreeSettings';
import WakeDatasetReview from './WakeDatasetReview.vue';
import MusicTestScreen from './MusicTestScreen.vue';
import CallRecordScreen from './CallRecordScreen.vue';
import EchoTestScreen from './EchoTestScreen.vue';
import { callRecordState } from '../services/callRecord';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';

const props = withDefaults(defineProps<{ platform?: 'android' | 'windows' | 'linux' }>(), { platform: 'android' });
const { state, busy, stale, canAct, canConfigure, batteryLocked, error, diagnosticCode, refresh, run, configureCollection, automationSupported, automationLive, canStartBattery, startBattery, finishBattery, canStartAuto, startAuto, cancelAuto, exportBattery } = useHandsFreeSettings();
const assistantNeedsReconnect = computed(() => props.platform === 'android' && state.value?.assistantSelected && state.value.status === 'assistant_unavailable');
const mediaReferenceMessage: Record<HandsFreeMediaReferenceStatus,string> = {
  unsupported: 'Disponível a partir do Android 10.',
  off: 'Desativada.', requesting: 'Aguardando autorização do Android.', starting: 'Preparando referência de áudio.',
  waiting: 'Autorizada; aguardando reprodução de mídia.', warming: 'Preparando áudio de referência.',
  ready: 'Referência de mídia disponível.', unavailable: 'Áudio de referência indisponível; a escuta continua pelo microfone.',
  denied: 'Autorização não concedida.', blocked: 'Escuta hands-free indisponível.',
  stopped: 'Sessão encerrada pelo Android. Autorize novamente para usar.'
};
const canStartMediaReference = computed(() => Boolean(canConfigure.value && state.value?.enabled && !state.value?.diagnostic && state.value?.modelReady && state.value?.assistantSelected && state.value?.permissionGranted));
const battery = computed(() => state.value?.batteryDiagnostics);
const automation = computed(() => battery.value?.automation);
const comparisonVisible = computed(() => !automation.value || (automation.value.status === 'completed' && !automation.value.validation));
const automationCleanup = computed(() => automationLive.value || Boolean(automation.value?.status === 'interrupted' && battery.value?.requiresResume));
const eligibleRuns = computed(() => latestBatteryRuns(batteryRunsForComparison(battery.value?.runs ?? [], automation.value)));
const batteryRows = computed(() => (['off', 'capture_only', 'detection'] as const).map(mode => ({ mode, run: eligibleRuns.value[mode] })));
const captureDifference = computed(() => batteryRateDifference(eligibleRuns.value.capture_only, eligibleRuns.value.off));
const detectionDifference = computed(() => batteryRateDifference(eligibleRuns.value.detection, eligibleRuns.value.capture_only));
const batteryLabels: Record<HandsFreeBatteryMode, string> = { off: 'A · Escuta desligada', capture_only: 'B · Somente microfone', detection: 'C · Detecção local' };
function measured(value: number | null | undefined, unit: string, signed = false): string {
  if (value === null || value === undefined) return 'Indisponível';
  return `${signed && value > 0 ? '+' : ''}${value.toLocaleString('pt-BR', { maximumFractionDigits: 2 })} ${unit}`;
}
function minutes(value: number): string { return (value / 60000).toLocaleString('pt-BR', { maximumFractionDigits: 1 }); }
function seconds(value: number): string { return (value / 1000).toLocaleString('pt-BR', { maximumFractionDigits: 1 }); }
const automationMessage = computed(() => {
  const plan = automation.value;
  if (!plan) return '';
  const kind = plan.validation ? 'Verificação' : 'Comparação';
  if (plan.status === 'waiting_screen_off') return `${kind} preparada. Apague a tela para começar a etapa A.`;
  if (plan.status === 'transitioning') return plan.mode ? `Preparando ${batteryLabels[plan.mode]}.` : 'Preparando a próxima etapa.';
  if (plan.status === 'running') return plan.mode ? `${batteryLabels[plan.mode]} em execução.` : `${kind} em execução.`;
  if (plan.status === 'completed') return `${kind} concluída. A Aegis voltou às configurações anteriores.`;
  if (plan.status === 'cancelled') return `${kind} cancelada. A Aegis voltou às configurações anteriores.`;
  return `${kind} interrompida. ${battery.value?.requiresResume ? 'Cancele para voltar às configurações anteriores.' : 'Confira as condições no relatório antes de tentar novamente.'}`;
});
function isValidationRun(id: string): boolean { return Boolean(automation.value?.validation && automation.value.runIds.includes(id)); }
const listenDot = computed(() => stale.value || state.value?.status === 'assistant_unavailable' ? 'warn' : state.value?.enabled ? 'ok' : 'off');
const samplesSummary = computed(() => [
  state.value?.wakeSync && (state.value.wakeSync.enabled ? 'Sincronização ligada' : 'Sincronização desligada'),
  state.value?.collection && (state.value.collection.enabled ? 'Coleta local ligada' : 'Coleta local desligada')
].filter(Boolean).join(' · '));
const fetching = ref(false);
const downloading = computed(() => fetching.value || Boolean(state.value?.modelDownloading));
const fromServer = computed(() => !state.value?.modelReady && state.value?.modelSource === 'server');
/** The detector comes from the paired server when the switch is turned on; the phone keeps its own flow. */
async function toggleListening(input: HTMLInputElement): Promise<void> {
  fetching.value = input.checked && fromServer.value;
  try {
    await run('configure', input.checked);
    if (fetching.value && error.value) { // A failed download must not lock the switch and the import: read the state again and keep the message.
      const [message, code] = [error.value, diagnosticCode.value];
      await refresh();
      [error.value, diagnosticCode.value] = [message, code];
    }
  } finally { fetching.value = false; input.checked = Boolean(state.value?.enabled); }
}
const hasLocalData = computed(() => props.platform === 'android' || Boolean(state.value?.collection));
const deleteArmed = ref(false);
const reviewingWakeDataset = ref(false);
const musicTestOpen = ref(false);
const callRecordOpen = ref(false);
const echoTestOpen = ref(false);
/** Clips of "Gravar chamadas" waiting for review live in the collection's folder: turning the collection off deletes them. */
const keptWaiting = ref(0);
async function refreshKept(): Promise<void> {
  try { keptWaiting.value = (await callRecordState()).kept; } catch { keptWaiting.value = 0; }
}
watch(() => [state.value?.collection?.enabled, state.value?.collection?.bytes, state.value?.wakeSync?.enabled, state.value?.wakeSync?.pendingBytes, callRecordOpen.value], () => { void refreshKept(); }, { immediate: true });
let stopVoiceEvents: UnlistenFn | undefined;
let mounted = false;
onMounted(async () => {
  mounted = true;
  if (props.platform === 'android') return;
  try {
    const stop = await listen(`aegis-${props.platform}-voice-state`, () => { if (document.visibilityState === 'visible') void refresh(); });
    if (mounted) { stopVoiceEvents = stop; void refresh(); } else stop();
  } catch { /* Focus and return to the app also read native state. */ }
});
let collectionRefresh: ReturnType<typeof setInterval> | undefined;
function foreground() { if (document.visibilityState === 'visible') void refresh(); }
onMounted(() => { void refresh(); document.addEventListener('visibilitychange', foreground); window.addEventListener('focus', foreground); collectionRefresh = setInterval(() => { if (document.visibilityState === 'visible' && (state.value?.modelDownloading || state.value?.wakeSync?.enabled || state.value?.collection?.enabled || state.value?.mediaReference?.session || state.value?.batteryDiagnostics?.active || automationLive.value)) void refresh(); }, 5000); });
onBeforeUnmount(() => { mounted = false; stopVoiceEvents?.(); clearInterval(collectionRefresh); document.removeEventListener('visibilitychange', foreground); window.removeEventListener('focus', foreground); });
</script>
<template>
  <section class="hands-free-settings" aria-label="Hands-free">
    <div class="hf-header">
      <h3 class="settings-group-title">Palavra de ativação</h3>
      <button v-if="error && !state" type="button" class="settings-primary" :disabled="busy" @click="refresh">Tentar novamente</button>
    </div>
    <div class="settings-group hf-main">
      <template v-if="state">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
          <div class="settings-row-text">
            <label class="settings-row-title" for="hf-listen">Escutar “Aegis”</label>
            <span id="hf-listen-status" class="settings-row-subtitle" role="status"><span class="settings-dot" :class="'settings-dot--' + listenDot" aria-hidden="true"></span>{{ stale ? 'Último estado conhecido: ' : '' }}{{ state.message }}</span>
          </div>
          <input id="hf-listen" type="checkbox" class="settings-switch" aria-describedby="hf-listen-status" :checked="state.enabled" :disabled="!canConfigure || (props.platform !== 'android' && !state.enabled && !state.modelReady && !fromServer)" @change="toggleListening($event.target as HTMLInputElement)" />
        </div>
        <p v-if="downloading" role="status" class="settings-muted">Baixando o detector do seu servidor...</p>
        <p v-if="stale" class="settings-muted">A escuta e o recebimento de áudio não estão confirmados neste momento.</p>
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="database" /></span>
          <div class="settings-row-text">
            <span class="settings-row-title">Modelo</span>
            <span v-if="state.modelReady" class="settings-row-subtitle">{{ stale ? 'Último modelo informado:' : 'Modelo instalado:' }} <strong>{{ state.modelName || 'Identificação indisponível' }}</strong></span>
            <span v-else-if="fromServer" class="settings-row-subtitle">Vem do seu servidor ao ligar a escuta</span>
            <span v-else-if="state.modelSource === 'unpaired'" class="settings-row-subtitle">Pareie este dispositivo (Configurações > Dispositivos) para receber o detector, ou importe o arquivo.</span>
            <span v-else class="settings-row-subtitle">Pacote privado Micro v2 + Open v2</span>
          </div>
          <button type="button" :class="state.modelReady || state.modelSource ? 'settings-icon-button' : 'settings-primary'" :disabled="!canConfigure || state.enabled || downloading" :title="state.enabled ? 'Desligue a escuta para importar o modelo.' : state.modelReady ? 'Importar modelo novamente' : undefined" @click="run('import')"><SettingsIcon name="upload" /><span :class="{ 'sr-only': state.modelReady }">{{ state.modelReady ? 'Importar modelo novamente' : state.modelSource ? 'Importar arquivo' : 'Importar modelo privado' }}</span></button>
        </div>
        <div v-if="props.platform !== 'linux' && !state.permissionGranted" class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="shield" /></span>
          <div class="settings-row-text">
            <span class="settings-row-title">Permissão do microfone</span>
            <span class="settings-row-subtitle"><span class="settings-dot settings-dot--warn" aria-hidden="true"></span>Não concedida</span>
          </div>
          <button type="button" :disabled="!canConfigure" @click="run('permission')">Permitir microfone</button>
        </div>
        <div v-if="props.platform === 'android' && (!state.assistantSelected || assistantNeedsReconnect)" class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="phone" /></span>
          <div class="settings-row-text">
            <span class="settings-row-title">Assistente do Android</span>
            <span class="settings-row-subtitle"><span class="settings-dot settings-dot--warn" aria-hidden="true"></span>{{ assistantNeedsReconnect ? 'Precisa ser selecionado de novo' : 'Não selecionado' }}</span>
          </div>
          <button type="button" :disabled="!canConfigure" @click="run('assistant')">{{ assistantNeedsReconnect ? 'Selecionar assistente novamente' : 'Selecionar assistente no Android' }}</button>
        </div>
        <p v-if="assistantNeedsReconnect" class="settings-muted">Nos aplicativos padrão do Android, escolha outro assistente (ou Nenhum) e selecione a Aegis novamente.</p>
        <div v-if="props.platform === 'linux' && !state.permissionGranted" class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="alert" /></span>
          <div class="settings-row-text">
            <span class="settings-row-title">Entrada de áudio</span>
            <span class="settings-row-subtitle">Confira a entrada padrão nas configurações de som do Linux.</span>
          </div>
        </div>
      </template>
      <details class="settings-help">
        <summary>Saiba mais</summary>
        <p v-if="props.platform === 'windows'">Diga “Aegis” e faça seu pedido ao ouvir o sinal. A escuta continua com a Aegis na bandeja. O detector vem do seu servidor ao ligar a escuta; também dá para importar o arquivo.</p>
        <p v-else-if="props.platform === 'linux'">Diga “Aegis” e faça seu pedido ao ouvir o sinal. A escuta usa o microfone padrão enquanto a Aegis está em execução. O detector vem do seu servidor ao ligar a escuta; também dá para importar o arquivo.</p>
        <p v-else>Diga “Aegis” seguido do pedido, inclusive com a tela bloqueada. A detecção acontece no celular. Somente o comando ativado é enviado para transcrição.</p>
        <p v-if="state && props.platform === 'android'">A seleção de assistente é feita na tela oficial do Android. O modelo pessoal deve ser importado uma vez, com a escuta desligada.</p>
      </details>
      <p v-if="busy" role="status" class="settings-muted">{{ state ? 'Atualizando estado…' : 'Consultando escuta…' }}</p>
      <p v-else-if="!state && !error" class="settings-muted">O estado da escuta ainda não foi recebido.</p>
      <p v-if="error" role="alert" class="settings-error">{{ error }}</p>
      <p v-if="diagnosticCode" class="settings-muted">Código: {{ diagnosticCode }}</p>
    </div>
    <template v-if="state">
      <div class="settings-group" role="group" aria-labelledby="hf-music-title">
        <h4 id="hf-music-title" class="settings-group-title">{{ props.platform === 'android' ? 'Música tocando' : 'Treinar a palavra' }}</h4>
        <template v-if="props.platform === 'android'">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
          <div class="settings-row-text">
            <button type="button" class="settings-row-title settings-row-action" :aria-expanded="musicTestOpen" :disabled="!canConfigure" @click="musicTestOpen = !musicTestOpen">Teste com música</button>
            <span class="settings-row-subtitle">Mede se a sua voz passa com música tocando neste celular.</span>
          </div>
          <SettingsIcon :name="musicTestOpen ? 'chevron-down' : 'chevron-right'" class="hf-chevron" />
        </div>
        <MusicTestScreen v-if="musicTestOpen" :permission-granted="state.permissionGranted" :model-ready="state.modelReady" @close="musicTestOpen = false" />
        </template>
        <template v-if="props.platform === 'android'">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
          <div class="settings-row-text">
            <button type="button" class="settings-row-title settings-row-action" :aria-expanded="echoTestOpen" :disabled="!canConfigure" @click="echoTestOpen = !echoTestOpen">Teste de eco</button>
            <span class="settings-row-subtitle">Veja se o celular separa a sua voz da dela enquanto ela fala. Uns 6 minutos.</span>
          </div>
          <SettingsIcon :name="echoTestOpen ? 'chevron-down' : 'chevron-right'" class="hf-chevron" />
        </div>
        <EchoTestScreen v-if="echoTestOpen" :permission-granted="state.permissionGranted" @close="echoTestOpen = false" />
        </template>
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
          <div class="settings-row-text">
            <button type="button" class="settings-row-title settings-row-action" :aria-expanded="callRecordOpen" :disabled="!canConfigure" @click="callRecordOpen = !callRecordOpen">Gravar chamadas</button>
            <span class="settings-row-subtitle">Grave chamadas “Aegis” em várias situações para treinar a palavra.</span>
          </div>
          <SettingsIcon :name="callRecordOpen ? 'chevron-down' : 'chevron-right'" class="hf-chevron" />
        </div>
        <CallRecordScreen v-if="callRecordOpen" :platform="props.platform" :permission-granted="state.permissionGranted" :model-ready="state.modelReady" @close="callRecordOpen = false" />
      </div>
      <details v-if="state.wakeSync || state.collection || props.platform === 'android'" class="settings-expander">
        <summary>
          <span class="settings-row-icon"><SettingsIcon name="database" /></span>
          <span class="settings-row-text"><span class="settings-row-title">Amostras e coleta</span><span v-if="samplesSummary" class="settings-row-subtitle">{{ samplesSummary }}</span></span>
        </summary>
        <div v-if="state.wakeSync" class="settings-group collection-settings" role="group" aria-labelledby="hf-sync-title">
          <h4 id="hf-sync-title" class="settings-group-title">Amostras da palavra de ativação</h4>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="upload" /></span>
            <div class="settings-row-text">
              <label class="settings-row-title" for="hf-sync">Sincronizar amostras com meu servidor</label>
              <span v-if="state.wakeSync.enabled" class="settings-row-subtitle" role="status">{{ { ready: 'Aguardando uma ativação.', waiting: 'Há amostras aguardando envio.', sent: 'Último envio confirmado pelo servidor.', queue_full: 'Fila local cheia. Aguardando o envio das amostras guardadas.', server_full: 'A cota do servidor bloqueou o envio. As amostras guardadas continuam na fila.', rejected: 'Não foi possível guardar ou enviar uma amostra.' }[state.wakeSync.status] }}</span>
            </div>
            <input id="hf-sync" type="checkbox" class="settings-switch" :checked="state.wakeSync.enabled" :disabled="!canConfigure" @change="run('collectionSync', ($event.target as HTMLInputElement).checked)" />
          </div>
          <p v-if="keptWaiting > 0" class="settings-muted hf-kept-warning" role="status"><strong>{{ keptWaiting }} {{ keptWaiting === 1 ? 'gravação de chamada espera' : 'gravações de chamadas esperam' }} revisão.</strong> Se você desligar a coleta, {{ keptWaiting === 1 ? 'ela será apagada' : 'elas serão apagadas' }} sem ser {{ keptWaiting === 1 ? 'enviada' : 'enviadas' }}. Revise e envie antes, em “Gravar chamadas”.</p>
          <p v-if="state.wakeSync.enabled && state.wakeSync.pendingEvents !== undefined" class="settings-muted">
            {{ state.wakeSync.pendingEvents }} aguardando envio · {{ state.wakeSync.rejectedEvents ?? 0 }} recusadas ·
            {{ measured((state.wakeSync.pendingBytes ?? 0) / 1048576, 'MiB') }} de
            {{ measured((state.wakeSync.maximumBytes ?? 0) / 1048576, 'MiB') }} na fila local
          </p>
          <p v-if="state.wakeSync.enabled && state.wakeSync.skippedEvents" class="settings-muted">
            {{ state.wakeSync.skippedEvents === 1 ? 'Uma ativação ficou sem amostra' : state.wakeSync.skippedEvents + ' ativações ficaram sem amostra' }}
            enquanto a fila local estava cheia.
          </p>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="search" /></span>
            <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :aria-expanded="reviewingWakeDataset" @click="reviewingWakeDataset = !reviewingWakeDataset">{{ reviewingWakeDataset ? 'Fechar acervo do servidor' : 'Revisar amostras do servidor' }}</button></div>
            <SettingsIcon :name="reviewingWakeDataset ? 'chevron-down' : 'chevron-right'" class="hf-chevron" />
          </div>
          <details class="settings-help">
            <summary>Saiba mais</summary>
            <p>Quando este dispositivo detectar “Aegis”, o servidor privado poderá receber um trecho do disparo e até 20 segundos do pedido. Falsos disparos podem incluir conversas próximas. Sem conexão, as amostras aguardam no dispositivo. Desativar a sincronização descarta os envios pendentes.</p>
          </details>
        </div>
        <WakeDatasetReview v-if="state.wakeSync && reviewingWakeDataset" />
        <div v-if="state.collection" class="settings-group collection-settings" role="group" aria-labelledby="hf-collection-title">
          <h4 id="hf-collection-title" class="settings-group-title">Coleta local de ativações</h4>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="database" /></span>
            <div class="settings-row-text">
              <label class="settings-row-title" for="hf-collect">Guardar ativações localmente</label>
              <span class="settings-row-subtitle" role="status">{{ (state.collection.bytes / 1048576).toFixed(1) }} MiB usados · {{ state.collection.status === 'ready' ? 'Pronta' : state.collection.status === 'storage_limit' ? 'Limite atingido: exporte e exclua os dados, ou aumente o limite.' : 'Armazenamento indisponível ou em preparação.' }}</span>
            </div>
            <input id="hf-collect" type="checkbox" class="settings-switch" :checked="state.collection.enabled" :disabled="!canConfigure" @change="configureCollection(($event.target as HTMLInputElement).checked, state.collection.limitMiB)" />
          </div>
          <p v-if="keptWaiting > 0" class="settings-muted hf-kept-warning" role="status"><strong>{{ keptWaiting }} {{ keptWaiting === 1 ? 'gravação de chamada espera' : 'gravações de chamadas esperam' }} revisão.</strong> Se você desligar a coleta, {{ keptWaiting === 1 ? 'ela será apagada' : 'elas serão apagadas' }} sem ser {{ keptWaiting === 1 ? 'enviada' : 'enviadas' }}. Revise e envie antes, em “Gravar chamadas”.</p>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="sliders" /></span>
            <label class="settings-row-title" for="hf-limit">Limite de armazenamento</label>
            <select id="hf-limit" :value="state.collection.limitMiB" :disabled="!canConfigure" @change="configureCollection(state.collection.enabled, Number(($event.target as HTMLSelectElement).value))"><option :value="25">25 MiB</option><option :value="100">100 MiB</option><option :value="250">250 MiB</option><option :value="500">500 MiB</option></select>
          </div>
          <p v-if="state.collection.skippedEvents" class="settings-muted">{{ state.collection.skippedEvents }} ativações não puderam ser armazenadas. Nenhum evento anterior foi apagado automaticamente.</p>
          <details class="settings-help">
            <summary>Saiba mais</summary>
            <p>Com sua autorização, cada ativação guarda o contexto do disparo e o áudio posterior somente neste celular. Um falso disparo pode gravar conversas próximas. O contexto anterior nunca é enviado à transcrição.</p>
          </details>
        </div>
        <div v-if="hasLocalData" class="settings-group" role="group" aria-labelledby="hf-data-title">
          <h4 id="hf-data-title" class="settings-group-title">Dados locais</h4>
          <div v-if="props.platform === 'android'" class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="download" /></span>
            <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canConfigure" @click="run('export')">Exportar métricas e ativações (ZIP)</button></div>
          </div>
          <div v-if="state.collection && !deleteArmed" class="settings-row">
            <span class="settings-row-icon hf-danger-icon"><SettingsIcon name="trash" /></span>
            <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action hf-danger" :disabled="!canConfigure" @click="deleteArmed = true">Excluir dados locais…</button></div>
          </div>
          <div v-else-if="state.collection" class="hf-confirm">
            <p>Excluir todos os áudios e eventos locais? Exporte antes se quiser preservá-los.</p>
            <div class="settings-actions">
              <button type="button" class="settings-danger" :disabled="!canConfigure || ['capturing', 'processing', 'speaking', 'continuation'].includes(state.status)" @click="run('collectionDelete'); deleteArmed = false">Confirmar exclusão local</button>
              <button type="button" @click="deleteArmed = false">Manter dados</button>
            </div>
          </div>
        </div>
      </details>
      <details class="settings-expander">
        <summary>
          <span class="settings-row-icon"><SettingsIcon name="bug" /></span>
          <span class="settings-row-text"><span class="settings-row-title">Diagnóstico</span><span v-if="state.diagnostic" class="settings-row-subtitle">Modo de diagnóstico ligado</span></span>
        </summary>
        <div class="settings-group" role="group" aria-labelledby="hf-diag-title">
          <h4 id="hf-diag-title" class="settings-group-title">Modo de diagnóstico</h4>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="activity" /></span>
            <div class="settings-row-text"><label class="settings-row-title" for="hf-diagnostic">Diagnóstico: detectar chamadas sem enviar comandos</label></div>
            <input id="hf-diagnostic" type="checkbox" class="settings-switch" :checked="state.diagnostic" :disabled="!canConfigure" @change="run('configure', undefined, ($event.target as HTMLInputElement).checked)" />
          </div>
          <div v-if="props.platform !== 'android'" class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="download" /></span>
            <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canConfigure" @click="run('timingExport')">Exportar latência do hands-free (sem áudio)</button></div>
          </div>
        </div>
        <div v-if="state.mediaReference" class="settings-group media-reference-settings" role="group" aria-labelledby="hf-media-title">
          <h4 id="hf-media-title" class="settings-group-title">Cancelamento de áudio de mídia (experimental)</h4>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="speaker" /></span>
            <div class="settings-row-text">
              <span class="settings-row-title">Referência de áudio</span>
              <span class="settings-row-subtitle" role="status">{{ mediaReferenceMessage[state.mediaReference.status] }}</span>
            </div>
            <template v-if="state.mediaReference.supported">
              <button v-if="state.mediaReference.session" type="button" :disabled="!canAct" @click="run('mediaReferenceStop')">Desativar referência de mídia</button>
              <button v-else type="button" :disabled="!canStartMediaReference" :title="canStartMediaReference ? undefined : 'Precisa da escuta ligada, com modelo, assistente e microfone permitidos.'" @click="run('mediaReferenceStart')">Autorizar áudio de mídia</button>
            </template>
          </div>
          <details class="settings-help">
            <summary>Saiba mais</summary>
            <p>Autorize o áudio de músicas, vídeos e jogos para melhorar a escuta enquanto outras mídias tocam. A referência é processada localmente em memória e descartada; a Aegis não grava a tela.</p>
            <p>A autorização é temporária e o Android pode encerrá-la ao bloquear a tela. Aplicativos podem impedir a captura de seu áudio.</p>
          </details>
        </div>
        <div v-if="battery" class="battery-settings hf-wrap" role="group" aria-labelledby="hf-battery-title">
          <h4 id="hf-battery-title" class="settings-group-title">Investigar consumo de bateria</h4>
          <div class="settings-group">
            <div v-if="automation || (batteryLocked && !automationCleanup)" class="hf-stack">
              <template v-if="automation">
                <p role="status">{{ automationMessage }}</p>
                <p v-if="automation.status === 'transitioning'">A preparação fica fora da medição. A janela de {{ minutes(automation.stageDurationMs) }} min ainda não começou.</p>
                <p v-if="automation.status === 'transitioning' && automation.preparationElapsedMs !== undefined && automation.preparationElapsedMs !== null" class="settings-muted">Preparação decorrida: {{ seconds(automation.preparationElapsedMs) }} s.</p>
                <p v-if="automationLive && automation.status !== 'transitioning' && automation.remainingEstimateMs !== null">Previsão: {{ minutes(automation.remainingEstimateMs) }} min de medição, mais preparação entre etapas.</p>
                <p v-if="automation.validation" class="settings-muted">Verificação funcional da automação. Estes resultados não medem consumo de bateria.</p>
                <p v-if="automation.alarmPrecision === 'inexact'" class="settings-muted">O Android pode atrasar as trocas de etapa. O relatório registra os tempos efetivos.</p>
                <p v-if="automation.delayMs !== undefined && automation.delayMs >= 5000" class="settings-muted">Houve atraso na troca de etapa. Considere a duração real registrada no relatório.</p>
                <div v-if="automationCleanup" class="settings-actions"><button type="button" :disabled="!canAct" @click="cancelAuto"><SettingsIcon name="x" />{{ automation.validation ? 'Cancelar verificação' : 'Cancelar comparação' }}</button></div>
                <p v-if="automationCleanup" class="settings-muted">Cancelar encerra toda a sequência e volta às configurações anteriores.</p>
              </template>
              <template v-if="batteryLocked && !automationCleanup">
                <p role="status" v-if="battery.active">Em teste: {{ batteryLabels[battery.active.mode] }} · {{ minutes(battery.active.elapsedMs) }} min decorridos.</p>
                <p role="status" v-else>O teste foi interrompido. Encerre para voltar às configurações anteriores.</p>
                <p v-if="battery.active && battery.active.elapsedMs >= 1800000">Já decorreram 30 minutos. Você pode encerrar o teste.</p>
                <p>Este é um teste manual. Volte aqui para encerrar manualmente após cerca de 30 minutos.</p>
                <div class="settings-actions"><button type="button" class="settings-primary" :disabled="!canAct" @click="finishBattery"><SettingsIcon name="check" />Encerrar teste e voltar às configurações anteriores</button></div>
              </template>
              <p v-if="batteryLocked" class="settings-muted">Os controles normais ficam suspensos até o encerramento.</p>
            </div>
            <p v-if="props.platform === 'android' && !state.assistantSelected" class="settings-muted">Selecione a Aegis como assistente no Android antes de iniciar os testes.</p>
            <p v-else-if="!state.permissionGranted" class="settings-muted">Para a sequência automática, permita o microfone nos controles acima.</p>
            <p v-else-if="!state.modelReady" class="settings-muted">Para a sequência automática, importe e confira o modelo de detecção nos controles acima.</p>
            <div v-if="automationSupported && !batteryLocked" class="settings-row">
              <span class="settings-row-icon"><SettingsIcon name="play" /></span>
              <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canStartAuto()" @click="startAuto()">Iniciar comparação automática</button></div>
            </div>
            <details v-if="!batteryLocked" class="battery-advanced settings-help" :open="!automationSupported">
              <summary>Opções avançadas</summary>
              <template v-if="automationSupported">
                <p>Verifique apenas a passagem entre as três etapas, com cerca de 1 minuto em cada uma. São cerca de 3 minutos de verificação, além da preparação entre etapas, após apagar a tela. As trocas podem atrasar no Android. Esta verificação não mede consumo.</p>
                <div class="settings-group"><div class="settings-row">
                  <span class="settings-row-icon"><SettingsIcon name="check" /></span>
                  <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canStartAuto()" @click="startAuto(true)">Verificar automação (sem medir consumo)</button></div>
                </div></div>
              </template>
              <p>Testes manuais: cada botão inicia uma etapa de 30 minutos. Apague a tela e volte aqui para encerrar manualmente; os botões abaixo não executam a sequência automática.</p>
              <div class="settings-group">
                <div class="settings-row">
                  <span class="settings-row-icon"><SettingsIcon name="power" /></span>
                  <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canStartBattery('off')" @click="startBattery('off')">A · Escuta desligada</button></div>
                </div>
                <div class="settings-row">
                  <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
                  <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canStartBattery('capture_only')" @click="startBattery('capture_only')">B · Somente microfone</button></div>
                </div>
                <div class="settings-row">
                  <span class="settings-row-icon"><SettingsIcon name="activity" /></span>
                  <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canStartBattery('detection')" @click="startBattery('detection')">C · Detecção local (sem comandos)</button></div>
                </div>
              </div>
            </details>
            <details class="battery-help settings-help" :open="batteryLocked">
              <summary>Saiba mais</summary>
              <p v-if="automationSupported">Inicie uma vez e apague a tela. A Aegis compara A → B → C automaticamente, por 30 minutos de medição em cada etapa: cerca de 1h30, além da preparação entre etapas. Apague a tela para começar. As trocas podem atrasar no Android.</p>
              <p>Comece com carga entre 50% e 80%, aparelho frio e fora do carregador. Mantenha a tela apagada e o mesmo ambiente. Durante os testes, a Aegis não responde a chamadas e nenhum áudio é salvo ou enviado.</p>
              <p>A mede o aparelho com a escuta desligada. B mantém apenas a captura do microfone. C acrescenta a detecção local, sem transcrição, resposta, sinal sonoro ou coleta de ativações.</p>
            </details>
            <div class="settings-row">
              <span class="settings-row-icon"><SettingsIcon name="download" /></span>
              <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="!canAct || Boolean(battery.active) || automationLive" @click="exportBattery">Exportar relatório de bateria (sem áudio)</button></div>
            </div>
          </div>
          <template v-if="battery.runs.length">
            <h4 class="settings-group-title">Resultados de bateria</h4>
            <div class="settings-group">
              <p v-if="!comparisonVisible" class="settings-muted">{{ automation?.validation ? 'A verificação funcional fica somente no histórico, sem comparação de consumo.' : 'A comparação desta sequência aparece após a conclusão das três etapas. Os dados parciais ficam no histórico.' }}</p>
              <template v-if="comparisonVisible">
                <div class="battery-table-scroll"><table class="battery-table">
                  <caption>Último resultado de cada cenário no grupo comparável mais recente. Os valores de descarga são do aparelho inteiro.</caption>
                  <thead><tr><th scope="col">Cenário</th><th scope="col">Duração</th><th scope="col">Descarga do aparelho</th><th scope="col">Taxa do aparelho</th></tr></thead>
                  <tbody><tr v-for="row in batteryRows" :key="row.mode"><th scope="row">{{ batteryLabels[row.mode] }}</th><template v-if="row.run"><td>{{ minutes(row.run.durationMs) }} min</td><td>{{ measured(row.run.summary.phoneChargeMah, 'mAh') }}</td><td>{{ measured(row.run.summary.phoneDischargeMahPerHour, 'mAh/h') }}</td></template><td v-else colspan="3">Sem teste elegível</td></tr></tbody>
                </table></div>
                <p>Estimativa do custo adicional de captura (B − A): <strong>{{ measured(captureDifference, 'mAh/h', true) }}</strong>. Estimativa adicional da detecção (C − B): <strong>{{ measured(detectionDifference, 'mAh/h', true) }}</strong>.</p>
                <details class="settings-help">
                  <summary>Como ler os resultados</summary>
                  <p>Somente testes do mesmo aparelho, versão, modelo e configuração são comparados. As diferenças estimam mudanças entre testes do telefone inteiro; não medem energia exclusiva da Aegis. Valores negativos são preservados e podem refletir variação das condições. Sensores indisponíveis aparecem como “Indisponível”.</p>
                </details>
              </template>
              <details class="battery-history settings-help"><summary>Histórico dos últimos {{ battery.runs.length }} testes e CPU</summary>
                <article v-for="result in [...battery.runs].reverse()" :key="result.id" class="battery-result">
                  <h5>{{ batteryLabels[result.mode] }} · {{ minutes(result.durationMs) }} min</h5>
                  <p v-if="result.preparationMs !== undefined && result.preparationMs !== null" class="settings-muted">Preparação: {{ seconds(result.preparationMs) }} s, fora da janela de medição.</p>
                  <p v-if="result.measurementStartBasis === 'first_positive_pcm'" class="settings-muted">A medição começou após a confirmação de áudio do microfone.</p>
                  <p v-else-if="result.measurementStartBasis === 'capture_disabled'" class="settings-muted">A medição começou após confirmar a captura desligada.</p>
                  <p v-else class="settings-muted">Este registro não informa o marco de início da medição.</p>
                  <p v-if="isValidationRun(result.id)">Verificação funcional: este resultado não mede consumo.</p>
                  <p v-else>{{ result.eligible ? 'Condições aceitas para comparação.' : 'Não elegível para comparação: duração, condições ou disponibilidade precisam ser verificadas na exportação.' }}</p>
                  <p v-if="result.issues.length">{{ result.issues.length }} observação(ões) registrada(s). A exportação conserva os motivos do resultado.</p>
                  <dl class="battery-cpu"><dt>Energia do aparelho</dt><dd>{{ measured(result.summary.phoneEnergyMwh, 'mWh') }}</dd><dt>Variação da bateria</dt><dd>{{ measured(result.summary.batteryPercentPoints, 'p.p.') }}</dd><dt>Tempo do aparelho acordado</dt><dd>{{ measured(result.summary.awakeMs, 'ms') }}</dd><dt>Tela ligada</dt><dd>{{ measured(result.summary.screenOnMs, 'ms') }}</dd></dl>
                  <dl class="battery-cpu"><dt>CPU do processo</dt><dd>{{ measured(result.summary.processCpuMs, 'ms') }}</dd><dt>CPU da captura</dt><dd>{{ measured(result.summary.captureThreadCpuMs, 'ms') }}</dd><dt>CPU do detector</dt><dd>{{ measured(result.summary.detectorCpuMs, 'ms') }}</dd><dt>CPU do verificador</dt><dd>{{ measured(result.summary.verifierCpuMs, 'ms') }}</dd></dl>
                  <p class="settings-muted">CPU é tempo de trabalho medido, em milissegundos; não é consumo em mAh. Os tempos podem se sobrepor; não some as linhas.</p>
                </article>
              </details>
            </div>
          </template>
        </div>
      </details>
    </template>
  </section>
</template>
<style scoped>
.hf-header { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-top: 20px; }
.hf-header .settings-group-title { margin: 0 4px; }
.hf-header + .settings-group { margin-top: 0; }
.hf-header .settings-primary { margin-bottom: 8px; }
.hf-chevron { flex: none; margin-left: auto; color: var(--quiet); }
.hf-danger { color: var(--warn); }
.hf-wrap > .settings-group { margin-top: 0; }
.hf-wrap > .settings-group-title:not(:first-child) { margin-top: 20px; }
.hf-stack { display: flex; flex-direction: column; gap: 10px; }
.hf-stack p, .hf-confirm p { margin: 0; }
.hf-confirm .settings-actions { margin-top: 10px; }
.settings-row-action:disabled { opacity: .5; cursor: not-allowed; }
.settings-help > .settings-group { margin-bottom: 10px; }
.battery-table-scroll { overflow-x: auto; }
.battery-table { width: 100%; border-collapse: collapse; font-size: .875rem; }
.battery-table th, .battery-table td { padding: 10px 8px; text-align: left; border-bottom: 1px solid var(--line); }
.battery-table caption { text-align: left; padding-bottom: 10px; color: var(--muted); font-size: .8125rem; }
.battery-result { border-top: 1px solid var(--line); padding-top: 8px; margin-top: 12px; }
.battery-result h5 { margin: 0 0 6px; font-size: .9375rem; }
.battery-cpu { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 8px; }
.battery-cpu dd { margin: 0; }
</style>
