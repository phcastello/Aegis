<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import {
  allDone, echoTestClip, echoTestDiscard, echoTestEnd, echoTestList, echoTestPause, echoTestSend, echoTestStart, echoTestState,
  partName, phraseText, QUIET_DB, reasonText, sendText, wayDone, wayLabel, WAYS,
  type EchoTestState, type EchoWayId, type KeptEcho
} from '../services/echoTest';

const props = defineProps<{ permissionGranted: boolean }>();
const emit = defineEmits<{ close: [] }>();

const state = ref<EchoTestState | null>(null);
const failed = ref(false);
const working = ref(false);
const reviewing = ref(false);
const accepted = ref(false);
const clips = ref<KeptEcho[]>([]);
const playing = ref('');
let timer: ReturnType<typeof setInterval> | undefined;
let player: HTMLAudioElement | undefined;
let playerUrl = '';
let alive = true;

const running = computed(() => state.value?.status === 'running');
const waitingForTv = computed(() => state.value?.status === 'waiting' && state.value.reason === 'tv');
const step = computed(() => state.value?.step ?? null);
const current = computed(() => state.value?.echo?.way ?? null);
const blocker = computed(() => !props.permissionGranted ? reasonText('no_permission') : state.value && !state.value.collection ? reasonText('no_collection') : '');
const sending = computed(() => sendText(state.value?.sendStatus ?? ''));
const prompt = computed(() => {
  const s = step.value;
  switch (s?.kind) {
    case 'ready': return { big: 'Prepare-se', small: 'Já vai começar. Fique em silêncio até eu pedir.' };
    case 'alone': return { big: 'Só ela fala', small: 'Fique em silêncio e deixe o celular onde está.' };
    case 'lead': return { big: 'Prepare-se', small: s.next ? `Já vem: “${phraseText(s.next)}”` : '' };
    case 'line': return { big: `Diga: “${phraseText(s.phrase ?? '')}”`, small: `Por cima da voz dela, como falaria de verdade.${s.next ? ` Depois: “${phraseText(s.next)}”.` : ''}` };
    case 'tv': return { big: 'A TV fala, você não', small: 'Fique em silêncio e deixe a TV e ela falarem.' };
    default: return { big: 'Preparando…', small: '' };
  }
});
const progress = computed(() => {
  const s = step.value;
  if (!s || !current.value) return '';
  const name = wayLabel(current.value);
  return s.kind === 'lead' || s.kind === 'line' ? `${name} · frase ${s.index} de 12` : name;
});

const apply = (next: EchoTestState): void => { if (alive) { state.value = next; failed.value = false; } };
async function run(action: () => Promise<EchoTestState>): Promise<void> {
  if (!alive) return;
  try { apply(await action()); } catch { if (alive) failed.value = true; }
}
const refresh = () => run(echoTestState);
async function start(way?: EchoWayId): Promise<void> {
  if (working.value || blocker.value) return;
  working.value = true;
  await run(() => echoTestStart(way));
  working.value = false;
}
const pause = () => run(echoTestPause);
const endAll = () => run(echoTestEnd);
async function loadClips(): Promise<void> {
  try { clips.value = await echoTestList(); failed.value = false; } catch { failed.value = true; }
}
async function openReview(): Promise<void> { reviewing.value = true; await loadClips(); }
async function closeReview(): Promise<void> { reviewing.value = false; await refresh(); }
async function discard(ids: string[]): Promise<void> {
  try { for (const id of ids) apply(await echoTestDiscard(id)); failed.value = false; } catch { failed.value = true; }
  await loadClips();
}
async function send(): Promise<void> { await run(echoTestSend); await loadClips(); }
/** A Blob URL, as the other review screens: the app's content policy allows `blob:` for media and refuses `data:`. */
function stopPlayer(): void {
  player?.pause();
  player = undefined;
  if (playerUrl) URL.revokeObjectURL(playerUrl);
  playerUrl = '';
  playing.value = '';
}
async function play(id: string): Promise<void> {
  const same = playing.value === id;
  stopPlayer();
  if (same) return;
  try {
    const data = Uint8Array.from(atob(await echoTestClip(id)), character => character.charCodeAt(0));
    if (!alive) return;
    const url = URL.createObjectURL(new Blob([data], { type: 'audio/wav' }));
    const audio = new Audio(url);
    player = audio; playerUrl = url; playing.value = id;
    audio.onended = () => { if (player === audio) stopPlayer(); };
    await audio.play();
  } catch { stopPlayer(); failed.value = true; }
}
const byWay = computed(() => WAYS.map(way => ({ way, clips: clips.value.filter(clip => clip.way === way.id) })).filter(group => group.clips.length > 0));
const time = (at: number) => new Date(at).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
/** A way that was paused part way continues; a finished one is done again from its start. */
const resumable = (id: EchoWayId): boolean => current.value === id && (state.value?.stages[id] ?? 0) > 0 && !wayDone(state.value, id);
const startLabel = (id: EchoWayId): string => (resumable(id) ? 'Continuar' : wayDone(state.value, id) ? 'Refazer' : 'Começar');
const go = (id: EchoWayId): Promise<void> => start(resumable(id) ? undefined : id);
function leaveWhenHidden(): void { if (document.visibilityState !== 'visible' && running.value) void pause(); }

onMounted(() => {
  void refresh().then(() => { if ((state.value?.kept ?? 0) > 0 || running.value || state.value?.echo) accepted.value = true; });
  // While a run is on, often; after "Enviar tudo", every 3 s until the phone says how the upload ended (sent, refused, server full).
  let ticks = 0;
  timer = setInterval(() => { ticks++; if (running.value || (state.value?.sendStatus === 'waiting' && ticks % 12 === 0)) void refresh(); }, 250);
  document.addEventListener('visibilitychange', leaveWhenHidden);
});
onBeforeUnmount(() => {
  clearInterval(timer);
  stopPlayer();
  document.removeEventListener('visibilitychange', leaveWhenHidden);
  if (running.value) void echoTestPause().catch(() => undefined);
  alive = false;
});
</script>

<template>
  <section class="echo-test" aria-labelledby="echo-test-title">
    <h4 id="echo-test-title" class="echo-test-title">Teste de eco</h4>

    <template v-if="running">
      <p class="echo-test-progress">{{ progress }}</p>
      <div class="echo-test-stage" role="status" aria-live="polite">
        <p class="echo-test-big-text" :class="{ 'echo-test-now': step?.kind === 'line' }">{{ prompt.big }}</p>
        <p class="echo-test-small-text">{{ prompt.small }}</p>
        <p v-if="(step?.secondsLeft ?? 0) > 0 && step?.kind !== 'lead' && step?.kind !== 'line'" class="echo-test-count" aria-hidden="true">{{ step?.secondsLeft }}</p>
      </div>
      <div class="echo-test-actions">
        <button type="button" class="echo-test-big echo-test-stop" @click="pause">Pausar</button>
      </div>
    </template>

    <template v-else-if="reviewing">
      <p class="echo-test-note">Ouça, jogue fora o que saiu ruim e depois envie. Nada sobe antes de você tocar em “Enviar tudo”. Você ouve só o que o microfone pegou; a voz dela que tocou vai junto, sem você ouvir.</p>
      <p v-if="!clips.length" class="echo-test-note" role="status">Nenhuma gravação esperando.</p>
      <div v-for="group in byWay" :key="group.way.id" class="echo-test-part">
        <h5>{{ group.way.label }} · {{ group.clips.length }} {{ group.clips.length === 1 ? 'gravação' : 'gravações' }}</h5>
        <ul class="echo-test-list">
          <li v-for="clip in group.clips" :key="clip.id">
            <span class="echo-test-clip">{{ partName(clip) }} · {{ time(clip.at) }}<strong v-if="clip.level < QUIET_DB"> · quase sem som</strong></span>
            <button type="button" class="echo-test-small" :aria-label="`${playing === clip.id ? 'Parar' : 'Ouvir'} ${partName(clip)} ${time(clip.at)}`" @click="play(clip.id)">{{ playing === clip.id ? 'Parar' : 'Ouvir' }}</button>
            <button type="button" class="echo-test-small" :aria-label="`Jogar fora ${partName(clip)} ${time(clip.at)}`" @click="discard([clip.id])">Jogar fora</button>
          </li>
        </ul>
        <button type="button" class="echo-test-big" @click="discard(group.clips.map(clip => clip.id))">Jogar fora este jeito</button>
      </div>
      <p v-if="sending" class="echo-test-note" role="status">{{ sending }}</p>
      <p v-if="(state?.waiting ?? 0) > 0" class="echo-test-note">{{ state?.waiting }} esperando para subir.</p>
      <p v-if="failed" class="echo-test-warn" role="alert">Não consegui falar com o celular agora. Tente de novo.</p>
      <div class="echo-test-actions">
        <button type="button" class="echo-test-big echo-test-go" :disabled="!clips.length" @click="send">Enviar tudo ({{ clips.length }})</button>
        <button type="button" class="echo-test-big" :disabled="!clips.length" @click="discard(clips.map(clip => clip.id))">Jogar tudo fora</button>
        <button type="button" class="echo-test-big" @click="closeReview">Voltar</button>
      </div>
    </template>

    <template v-else-if="!accepted">
      <p class="echo-test-note">Isto grava o ambiente em volta: tudo o que o microfone ouvir, não só a sua voz, e a voz dela que toca durante o teste.</p>
      <p class="echo-test-note">São três jeitos, um de cada vez, cerca de 2 minutos cada e uns 6 no total: só ela falando, doze frases suas por cima da voz dela e a TV ligada. Nada começa sozinho e nada muda no volume. As gravações ficam no celular até você ouvir e mandar para o seu servidor, só para medir se ela separa a sua voz da dela. Você apaga tudo em “Amostras e coleta”.</p>
      <div class="echo-test-actions">
        <button type="button" class="echo-test-big echo-test-go" @click="accepted = true">Entendi, quero gravar</button>
        <button type="button" class="echo-test-big" @click="emit('close')">Voltar</button>
      </div>
    </template>

    <template v-else>
      <p v-if="state?.status === 'finished'" class="echo-test-note" role="status">Terminei este jeito. A escuta da Aegis já voltou ao normal.</p>
      <p v-else-if="waitingForTv" class="echo-test-note" role="status">{{ reasonText('tv') }}</p>
      <p v-else-if="state && state.status !== 'idle' && state.reason" class="echo-test-warn" role="alert">{{ reasonText(state.reason) }}</p>
      <p v-if="blocker" class="echo-test-warn" role="alert">{{ blocker }}</p>
      <p v-if="allDone(state)" class="echo-test-note">Os três jeitos estão gravados. Ouça e envie.</p>
      <p v-if="failed" class="echo-test-warn" role="alert">Não consegui falar com o celular agora. Tente de novo.</p>
      <div v-for="way in WAYS" :key="way.id" class="echo-test-part">
        <h5>{{ way.label }}<template v-if="wayDone(state, way.id)"> · pronto</template></h5>
        <p class="echo-test-note">{{ way.how }}</p>
        <button v-if="waitingForTv && current === way.id" type="button" class="echo-test-big echo-test-go" :disabled="working || Boolean(blocker)" @click="start()">Continuar</button>
        <button v-else type="button" class="echo-test-big" :disabled="working || Boolean(blocker) || waitingForTv" @click="go(way.id)">{{ startLabel(way.id) }}</button>
      </div>
      <div class="echo-test-actions">
        <button type="button" class="echo-test-big echo-test-go" :disabled="(state?.kept ?? 0) === 0" @click="openReview">Revisar e enviar ({{ state?.kept ?? 0 }})</button>
        <button v-if="state?.echo" type="button" class="echo-test-big" @click="endAll">Encerrar e esquecer o andamento</button>
        <button type="button" class="echo-test-big" @click="emit('close')">Voltar</button>
      </div>
    </template>
  </section>
</template>

<style scoped>
.echo-test { display: flex; flex-direction: column; gap: 14px; padding: 16px; margin-top: 12px; border: 1px solid var(--line-strong); border-radius: var(--radius-md); background: var(--surface); color: var(--text); }
.echo-test-title { margin: 0; font-size: 1.375rem; }
.echo-test-note, .echo-test-small-text, .echo-test-progress { margin: 0; color: var(--muted); font-size: 1.0625rem; line-height: 1.4; }
.echo-test-warn { margin: 0; color: var(--warn); font-size: 1.125rem; line-height: 1.4; }
.echo-test-label { margin: 0 0 6px; font-size: 1.0625rem; font-weight: 600; }
.echo-test-stage { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 18px 8px; text-align: center; min-height: 14rem; justify-content: center; }
.echo-test-big-text { margin: 0; font-size: 1.875rem; font-weight: 700; line-height: 1.2; overflow-wrap: anywhere; }
.echo-test-now { color: var(--accent-strong); }
.echo-test-count { margin: 0; font-size: 4rem; font-weight: 700; line-height: 1; color: var(--accent); }
.echo-test-actions { display: flex; flex-direction: column; gap: 10px; width: 100%; }
.echo-test-choices { display: flex; flex-wrap: wrap; gap: 8px; }
.echo-test-choice { min-height: 48px; padding: 8px 14px; font-size: 1.0625rem; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
.echo-test-choice[aria-pressed='true'] { border-color: transparent; color: var(--accent-ink); background: var(--accent); font-weight: 600; }
.echo-test-big { min-height: 64px; padding: 12px 16px; font-size: 1.25rem; font-weight: 600; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
.echo-test-big:disabled { opacity: .5; cursor: not-allowed; }
.echo-test-go { border-color: transparent; color: var(--accent-ink); background: var(--accent); }
.echo-test-stop { color: var(--warn); background: transparent; border-color: color-mix(in srgb, var(--warn) 45%, transparent); }
.echo-test-part { border-top: 1px solid var(--line); padding-top: 8px; display: flex; flex-direction: column; gap: 8px; }
.echo-test-part h5 { margin: 0; font-size: 1.0625rem; }
.echo-test-list { margin: 0; padding: 0; list-style: none; display: flex; flex-direction: column; gap: 8px; }
.echo-test-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.echo-test-clip { flex: 1 1 100%; font-size: 1rem; line-height: 1.35; overflow-wrap: anywhere; }
.echo-test-small { min-height: 48px; padding: 8px 14px; flex: 1 1 0; font-size: 1.0625rem; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
</style>
