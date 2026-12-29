<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { musicTest, reasonText, summarize, type MusicTestAnswer, type MusicTestOperation, type MusicTestState } from '../services/musicTest';

const props = defineProps<{ permissionGranted: boolean; modelReady: boolean }>();
const emit = defineEmits<{ close: [] }>();

const state = ref<MusicTestState | null>(null);
const failed = ref(false);
const working = ref(false);
let timer: ReturnType<typeof setInterval> | undefined;
let alive = true;

const mode = ref<'test' | 'record'>('test');
const accepted = ref(false);
const recordMode = computed(() => mode.value === 'record' || state.value?.mode === 'record');
const record = computed(() => state.value?.record ?? null);
const KIND_TEXT = { calm: 'calma, sem cantor', singing: 'com cantor', heavy: 'pesada ou eletrônica' } as const;
const recordText = computed(() => {
  const current = step.value;
  const meters = `${current?.distance ?? 1} ${current?.distance === 1 ? 'metro' : 'metros'}`;
  const where = record.value ? `Bloco ${record.value.block} de 3 · chamada ${Math.min(record.value.done + 1, record.value.total)} de ${record.value.total}` : '';
  switch (current?.kind) {
    case 'block': return { big: `Troque a música: ${KIND_TEXT[record.value?.kind ?? 'calm']}`, small: `Deixe tocando no volume que você gosta. Comece a ${meters} do celular. ${where}` };
    case 'prompt': return { big: `Fique a ${meters} do celular`, small: `Já vem a chamada. ${where}` };
    case 'call': return { big: 'Agora: diga “Aegis”', small: `A ${meters} do celular. ${where}` };
    default: return { big: 'Fique em silêncio', small: 'Só a música, por alguns segundos.' };
  }
});
const running = computed(() => state.value?.status === 'running');
const ended = computed(() => ['finished', 'stopped', 'failed'].includes(state.value?.status ?? ''));
const step = computed(() => state.value?.step ?? null);
const blocker = computed(() => !props.permissionGranted ? reasonText('no_permission') : !props.modelReady ? reasonText('no_model') : '');
const summary = computed(() => (state.value?.result ? summarize(state.value.result) : []));
const stepText = computed(() => {
  const current = step.value;
  if (!current) return { big: 'Preparando…', small: '' };
  const meters = `${current.distance} ${current.distance === 1 ? 'metro' : 'metros'}`;
  switch (current.kind) {
    case 'music': return { big: 'Fique em silêncio', small: 'Só a música. Não fale. Depois você anda até o primeiro ponto.' };
    case 'prompt': return current.attempt === 1
      ? { big: `Vá para ${meters} do celular`, small: `Ande agora e fique parado. Chamada ${current.attempt} de ${current.attempts}.` }
      : { big: `Continue a ${meters} do celular`, small: `Não ande. Chamada ${current.attempt} de ${current.attempts}.` };
    case 'call': return { big: 'Agora: diga “Aegis”', small: `A ${meters} do celular. Chamada ${current.attempt} de ${current.attempts}.` };
    case 'pause': return { big: 'Um instante', small: 'Já vem a próxima etapa. A música continua tocando.' };
    case 'question': return { big: 'A música mudou?', small: 'Volte ao celular e responda. Pense nesta última etapa.' };
    case 'opening': case 'settle': return { big: 'Preparando o microfone', small: 'Deixe a música tocando. Fique em silêncio.' };
    default: return { big: 'Preparando…', small: '' };
  }
});
const showCount = computed(() => ['music', 'prompt', 'call', 'settle'].includes(step.value?.kind ?? '') && (step.value?.secondsLeft ?? 0) > 0);

async function call(operation: MusicTestOperation, answer?: MusicTestAnswer): Promise<void> {
  if (!alive) return;
  try { const next = await musicTest(operation, answer); if (alive) { state.value = next; failed.value = false; } }
  catch { if (alive) failed.value = true; }
}
async function startRecord() { if (working.value || blocker.value) return; working.value = true; await call('musicTestRecord'); working.value = false; }
const endRecording = () => call('musicTestRecordEnd');
function openRecord(): void { mode.value = 'record'; accepted.value = false; }
async function start(): Promise<void> {
  if (working.value || blocker.value) return;
  working.value = true;
  await call('musicTestStart');
  working.value = false;
}
const stop = () => call('musicTestStop');
const answer = (value: MusicTestAnswer) => call('musicTestAnswer', value);
const send = () => call('musicTestSend');
function leaveWhenHidden(): void { if (document.visibilityState !== 'visible' && running.value) void stop(); }

onMounted(() => {
  void call('musicTestState').then(() => { if (state.value?.mode === 'record') { mode.value = 'record'; accepted.value = true; } });
  timer = setInterval(() => { if (running.value || state.value?.send === 'sending') void call('musicTestState'); }, 500);
  document.addEventListener('visibilitychange', leaveWhenHidden);
});
onBeforeUnmount(() => {
  clearInterval(timer);
  document.removeEventListener('visibilitychange', leaveWhenHidden);
  // Leaving the screen ends the test; the native side restores the listening either way.
  if (running.value) void musicTest('musicTestStop').catch(() => undefined);
  alive = false;
});
</script>

<template>
  <section class="music-test" aria-labelledby="music-test-title">
    <h4 id="music-test-title" class="music-test-title">Teste com música</h4>

    <template v-if="recordMode">
      <template v-if="running">
        <p class="music-test-progress">{{ record ? `${record.done} de ${record.total} chamadas guardadas` : '' }}</p>
        <div class="music-test-stage" role="status" aria-live="polite">
          <p class="music-test-big-text" :class="{ 'music-test-now': step?.kind === 'call' }">{{ recordText.big }}</p>
          <p class="music-test-small-text">{{ recordText.small }}</p>
          <p v-if="(step?.secondsLeft ?? 0) > 0" class="music-test-count" aria-hidden="true">{{ step?.secondsLeft }}</p>
        </div>
        <div class="music-test-actions">
          <button type="button" class="music-test-big music-test-stop" @click="stop">Pausar</button>
          <button type="button" class="music-test-big" @click="endRecording">Encerrar</button>
        </div>
      </template>
      <template v-else-if="!accepted">
        <p class="music-test-note">Vou gravar só alguns segundos de cada uma de 30 chamadas suas, “Aegis”, com a música tocando. Fica o que sobra da música no microfone depois do cancelador de eco. Não anoto qual música é.</p>
        <p class="music-test-note">As gravações ficam só no seu servidor, para treinar o reconhecimento. Você apaga tudo em “Amostras e coleta”. Leva uns 5 minutos, em 3 blocos de 10 chamadas, e você pode pausar e continuar depois.</p>
        <div class="music-test-actions">
          <button type="button" class="music-test-big music-test-go" @click="accepted = true">Aceito e quero gravar</button>
          <button type="button" class="music-test-big" @click="mode = 'test'">Voltar</button>
        </div>
      </template>
      <template v-else>
        <p v-if="state?.mode === 'record' && state.status === 'finished'" class="music-test-note" role="status">Terminei as 30 chamadas. A escuta da Aegis já voltou ao normal; as gravações sobem sozinhas quando houver conexão.</p>
        <p v-else-if="state?.mode === 'record' && state.status !== 'idle'" class="music-test-warn" role="alert">{{ state.reason === 'stopped' ? 'Pausado. A escuta da Aegis já voltou ao normal.' : reasonText(state.reason) }}</p>
        <p v-else class="music-test-note">Ponha a música para tocar, deixe o celular onde você o deixa e deixe a tela ligada.</p>
        <p v-if="record && state?.status !== 'finished'" class="music-test-note">{{ record.done }} de {{ record.total }} chamadas guardadas.</p>
        <p v-if="blocker" class="music-test-warn" role="alert">{{ blocker }}</p>
        <p v-if="failed" class="music-test-warn" role="alert">Não consegui falar com o celular agora. Tente de novo.</p>
        <div class="music-test-actions">
          <button type="button" class="music-test-big music-test-go" :disabled="working || Boolean(blocker)" @click="startRecord">{{ record && record.done > 0 && state?.status !== 'finished' ? 'Continuar' : 'Começar a gravar' }}</button>
          <button v-if="record && record.done > 0 && state?.status !== 'finished'" type="button" class="music-test-big" @click="endRecording">Encerrar</button>
          <button type="button" class="music-test-big" @click="emit('close')">Fechar</button>
        </div>
      </template>
    </template>

    <template v-else-if="!running && !ended">
      <ol class="music-test-steps">
        <li>Ponha a música para tocar no seu aplicativo, no volume que você gosta.</li>
        <li>Deixe o celular onde você o deixa.</li>
        <li>Quando eu pedir, diga “Aegis” de longe: 1, 2 e 3 metros.</li>
      </ol>
      <p class="music-test-note">Leva uns 6 minutos. Você pode parar quando quiser. Nada é gravado: ficam só números. Deixe a tela ligada.</p>
      <p v-if="blocker" class="music-test-warn" role="alert">{{ blocker }}</p>
      <p v-if="failed" class="music-test-warn" role="alert">Não consegui falar com o celular agora. Tente de novo.</p>
      <div class="music-test-actions">
        <button type="button" class="music-test-big music-test-go" :disabled="working || Boolean(blocker)" @click="start">Começar o teste</button>
        <button type="button" class="music-test-big" :disabled="Boolean(blocker)" @click="openRecord">Gravar chamadas com música</button>
        <button type="button" class="music-test-big" @click="emit('close')">Voltar</button>
      </div>
    </template>

    <template v-else-if="running">
      <p class="music-test-progress">Etapa {{ step?.way || 1 }} de {{ step?.ways || 4 }}</p>
      <div v-if="step?.kind === 'question'" class="music-test-stage" role="group" aria-label="A música mudou?">
        <p class="music-test-big-text">{{ stepText.big }}</p>
        <p class="music-test-small-text">{{ stepText.small }}</p>
        <div class="music-test-answers">
          <button type="button" class="music-test-big" @click="answer('same')">Não mudou</button>
          <button type="button" class="music-test-big" @click="answer('little')">Mudou um pouco</button>
          <button type="button" class="music-test-big" @click="answer('much')">Mudou muito</button>
        </div>
      </div>
      <div v-else class="music-test-stage" role="status" aria-live="polite">
        <p class="music-test-big-text" :class="{ 'music-test-now': step?.kind === 'call' }">{{ stepText.big }}</p>
        <p class="music-test-small-text">{{ stepText.small }}</p>
        <p v-if="showCount" class="music-test-count" aria-hidden="true">{{ step?.secondsLeft }}</p>
      </div>
      <div class="music-test-actions">
        <button type="button" class="music-test-big music-test-stop" @click="stop">Parar o teste</button>
      </div>
    </template>

    <template v-else>
      <p v-if="state?.status !== 'finished'" class="music-test-warn" role="alert">{{ reasonText(state?.reason ?? 'stopped') }}</p>
      <p v-else class="music-test-note">Terminei. A escuta da Aegis já voltou ao normal.</p>
      <div v-for="part in summary" :key="part.title" class="music-test-part">
        <h5>{{ part.title }}</h5>
        <p v-for="line in part.lines" :key="line">{{ line }}</p>
      </div>
      <p v-if="state?.send === 'sent'" class="music-test-note" role="status">Resultado enviado para o seu servidor.</p>
      <p v-else-if="state?.send === 'failed'" class="music-test-warn" role="alert">Não consegui enviar. Veja a conexão e toque de novo.</p>
      <p v-if="blocker" class="music-test-warn" role="alert">{{ blocker }}</p>
      <div class="music-test-actions">
        <button v-if="state?.sendable" type="button" class="music-test-big music-test-go" :disabled="state.send === 'sending' || state.send === 'sent'" @click="send">{{ state.send === 'sending' ? 'Enviando…' : 'Enviar resultado' }}</button>
        <button type="button" class="music-test-big" :disabled="working || Boolean(blocker)" @click="start">Fazer de novo</button>
        <button type="button" class="music-test-big" :disabled="Boolean(blocker)" @click="openRecord">Gravar chamadas com música</button>
        <button type="button" class="music-test-big" @click="emit('close')">Fechar</button>
      </div>
    </template>
  </section>
</template>

<style scoped>
.music-test { display: flex; flex-direction: column; gap: 14px; padding: 16px; margin-top: 12px; border: 1px solid var(--line-strong); border-radius: var(--radius-md); background: var(--surface); color: var(--text); }
.music-test-title { margin: 0; font-size: 1.375rem; }
.music-test-steps { margin: 0; padding-left: 1.4em; list-style: decimal; display: flex; flex-direction: column; gap: 10px; font-size: 1.25rem; line-height: 1.35; }
.music-test-note, .music-test-small-text, .music-test-progress { margin: 0; color: var(--muted); font-size: 1.0625rem; line-height: 1.4; }
.music-test-warn { margin: 0; color: var(--warn); font-size: 1.125rem; line-height: 1.4; }
.music-test-stage { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 18px 8px; text-align: center; min-height: 14rem; justify-content: center; }
.music-test-big-text { margin: 0; font-size: 1.875rem; font-weight: 700; line-height: 1.2; overflow-wrap: anywhere; }
.music-test-now { color: var(--accent-strong); }
.music-test-count { margin: 0; font-size: 4rem; font-weight: 700; line-height: 1; color: var(--accent); }
.music-test-actions, .music-test-answers { display: flex; flex-direction: column; gap: 10px; width: 100%; }
.music-test-big { min-height: 64px; padding: 12px 16px; font-size: 1.25rem; font-weight: 600; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
.music-test-big:disabled { opacity: .5; cursor: not-allowed; }
.music-test-go { border-color: transparent; color: var(--accent-ink); background: var(--accent); }
.music-test-stop { color: var(--warn); background: transparent; border-color: color-mix(in srgb, var(--warn) 45%, transparent); }
.music-test-part { border-top: 1px solid var(--line); padding-top: 8px; }
.music-test-part h5 { margin: 0 0 6px; font-size: 1.0625rem; }
.music-test-part p { margin: 0 0 4px; font-size: 1rem; line-height: 1.4; }
</style>
