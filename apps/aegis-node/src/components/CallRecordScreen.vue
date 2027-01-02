<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import {
  callRecordClip, callRecordDiscard, callRecordEnd, callRecordList, callRecordPause, callRecordSend, callRecordStart, callRecordState,
  blockText, clipName, COUNTS, forDevice, label, QUIET_DB, reasonText, sendText, SITUATIONS, SPEAKERS, WORDS,
  type CallRecordState, type CallSituation, type CallSpeaker, type CallWord, type KeptClip
} from '../services/callRecord';

const props = defineProps<{ permissionGranted: boolean; modelReady: boolean; platform?: 'android' | 'windows' | 'linux' }>();
/** A computer has no vibration, and the recording works without the detector installed. */
const desktop = props.platform === 'windows' || props.platform === 'linux';
const dev = (text: string): string => forDevice(text, desktop);
const emit = defineEmits<{ close: [] }>();

const state = ref<CallRecordState | null>(null);
const failed = ref(false);
const working = ref(false);
const reviewing = ref(false);
const accepted = ref(false);
const clips = ref<KeptClip[]>([]);
const playing = ref('');
const situation = ref<CallSituation>('near');
const speaker = ref<CallSpeaker>('me');
const word = ref<CallWord>('aegis');
const count = ref(20);
let timer: ReturnType<typeof setInterval> | undefined;
let player: HTMLAudioElement | undefined;
let playerUrl = '';
let alive = true;

const running = computed(() => state.value?.status === 'running');
const record = computed(() => state.value?.record ?? null);
const open = computed(() => Boolean(record.value && record.value.done < record.value.target));
const step = computed(() => state.value?.step ?? null);
const blocker = computed(() => !props.permissionGranted ? reasonText('no_permission', desktop) : !props.modelReady && !desktop ? reasonText('no_model') : state.value && !state.value.collection ? reasonText('no_collection', desktop) : '');
const sending = computed(() => sendText(state.value?.sendStatus ?? '', desktop));
const prompt = computed(() => {
  const asking = record.value ? record.value.withCall : word.value === 'aegis';
  switch (step.value?.kind) {
    case 'ready': return { big: 'Prepare-se', small: dev('Deixe o celular onde ele fica e vá para o lugar da situação. Já vai começar.') };
    case 'ask': case 'lead': return { big: 'Prepare-se', small: 'A gravação já começou. Só fale quando aparecer “Agora”.' };
    case 'call': return { big: asking ? 'Agora: diga “Aegis”' : 'Agora: diga outra coisa', small: asking ? 'Fale como falaria de verdade.' : 'Uma frase curta do dia a dia, sem dizer “Aegis”.' };
    case 'rest': return { big: 'Aguarde', small: desktop ? 'A próxima chamada vem logo. Nenhum som toca, para não entrar na gravação.' : 'A próxima chamada vem com uma vibração. Nenhum som toca, para não entrar na gravação.' };
    default: return { big: 'Preparando…', small: '' };
  }
});

const apply = (next: CallRecordState): void => { if (alive) { state.value = next; failed.value = false; } };
async function run(action: () => Promise<CallRecordState>): Promise<void> {
  if (!alive) return;
  try { apply(await action()); } catch { if (alive) failed.value = true; }
}
const refresh = () => run(callRecordState);
async function start(fresh: boolean): Promise<void> {
  if (working.value || blocker.value) return;
  working.value = true;
  await run(() => callRecordStart(fresh ? { situation: situation.value, speaker: speaker.value, word: word.value, count: count.value } : undefined));
  working.value = false;
}
const pause = () => run(callRecordPause);
const endBlock = () => run(callRecordEnd);
async function loadClips(): Promise<void> {
  try { clips.value = await callRecordList(); failed.value = false; } catch { failed.value = true; }
}
async function openReview(): Promise<void> { reviewing.value = true; await loadClips(); }
async function closeReview(): Promise<void> { reviewing.value = false; await refresh(); }
async function discard(ids: string[]): Promise<void> {
  try { for (const id of ids) apply(await callRecordDiscard(id)); failed.value = false; } catch { failed.value = true; }
  await loadClips();
}
async function send(): Promise<void> { await run(callRecordSend); await loadClips(); }
/** A Blob URL, as WakeDatasetReview does: the app's content policy allows `blob:` for media and refuses `data:`. */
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
    const data = Uint8Array.from(atob(await callRecordClip(id)), character => character.charCodeAt(0));
    if (!alive) return;
    const url = URL.createObjectURL(new Blob([data], { type: 'audio/wav' }));
    const audio = new Audio(url);
    player = audio; playerUrl = url; playing.value = id;
    audio.onended = () => { if (player === audio) stopPlayer(); };
    await audio.play();
  } catch { stopPlayer(); failed.value = true; }
}
const blocks = computed(() => [...new Set(clips.value.map(clip => clip.block))].map(block => ({ block, clips: clips.value.filter(clip => clip.block === block) })));
const time = (at: number) => new Date(at).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
function leaveWhenHidden(): void { if (document.visibilityState !== 'visible' && running.value) void pause(); }

onMounted(() => {
  void refresh().then(() => { if (open.value || (state.value?.kept ?? 0) > 0 || running.value) accepted.value = true; });
  timer = setInterval(() => { if (running.value) void refresh(); }, 500);
  document.addEventListener('visibilitychange', leaveWhenHidden);
});
onBeforeUnmount(() => {
  clearInterval(timer);
  stopPlayer();
  document.removeEventListener('visibilitychange', leaveWhenHidden);
  if (running.value) void callRecordPause().catch(() => undefined);
  alive = false;
});
</script>

<template>
  <section class="call-record" aria-labelledby="call-record-title">
    <h4 id="call-record-title" class="call-record-title">Gravar chamadas</h4>

    <template v-if="running">
      <p class="call-record-progress">{{ record ? `${record.done} de ${record.target} chamadas guardadas` : '' }}</p>
      <div class="call-record-stage" role="status" aria-live="polite">
        <p class="call-record-big-text" :class="{ 'call-record-now': step?.kind === 'call' }">{{ prompt.big }}</p>
        <p class="call-record-small-text">{{ prompt.small }}</p>
        <p v-if="(step?.secondsLeft ?? 0) > 0 && step?.kind !== 'ask' && step?.kind !== 'lead'" class="call-record-count" aria-hidden="true">{{ step?.secondsLeft }}</p>
      </div>
      <div class="call-record-actions">
        <button type="button" class="call-record-big call-record-stop" @click="pause">Pausar</button>
        <button type="button" class="call-record-big" @click="endBlock">Encerrar</button>
      </div>
    </template>

    <template v-else-if="reviewing">
      <p class="call-record-note">Ouça, jogue fora o que saiu ruim e depois envie. Nada sobe antes de você tocar em “Enviar”.</p>
      <p v-if="!clips.length" class="call-record-note" role="status">Nenhuma gravação esperando.</p>
      <div v-for="group in blocks" :key="group.block" class="call-record-part">
        <h5>{{ group.clips.length }} {{ group.clips.length === 1 ? 'chamada' : 'chamadas' }} · {{ time(group.clips[0].at) }}</h5>
        <ul class="call-record-list">
          <li v-for="clip in group.clips" :key="clip.id">
            <span class="call-record-clip">{{ clipName(clip) }} · {{ time(clip.at) }}<strong v-if="clip.level < QUIET_DB"> · quase sem som</strong></span>
            <button type="button" class="call-record-small" :aria-label="`${playing === clip.id ? 'Parar' : 'Ouvir'} ${clipName(clip)} ${time(clip.at)}`" @click="play(clip.id)">{{ playing === clip.id ? 'Parar' : 'Ouvir' }}</button>
            <button type="button" class="call-record-small" :aria-label="`Jogar fora ${clipName(clip)} ${time(clip.at)}`" @click="discard([clip.id])">Jogar fora</button>
          </li>
        </ul>
        <button type="button" class="call-record-big" @click="discard(group.clips.map(clip => clip.id))">Jogar fora este bloco</button>
      </div>
      <p v-if="sending" class="call-record-note" role="status">{{ sending }}</p>
      <p v-if="(state?.waiting ?? 0) > 0" class="call-record-note">{{ state?.waiting }} esperando para subir.</p>
      <p v-if="failed" class="call-record-warn" role="alert">{{ dev('Não consegui falar com o celular agora. Tente de novo.') }}</p>
      <div class="call-record-actions">
        <button type="button" class="call-record-big call-record-go" :disabled="!clips.length" @click="send">Enviar tudo ({{ clips.length }})</button>
        <button type="button" class="call-record-big" :disabled="!clips.length" @click="discard(clips.map(clip => clip.id))">Jogar tudo fora</button>
        <button type="button" class="call-record-big" @click="closeReview">Voltar</button>
      </div>
    </template>

    <template v-else-if="!accepted">
      <p class="call-record-note">Isto grava o ambiente em volta: tudo o que o microfone ouvir durante cada chamada, não só a sua voz.</p>
      <p class="call-record-note">Eu peço uma chamada a cada poucos segundos {{ desktop ? 'só pela tela' : 'com uma vibração curta' }}, nunca com som. As gravações ficam {{ desktop ? 'no computador' : 'no celular' }} até você ouvir e mandar para o seu servidor, só para treinar a palavra “Aegis”. Você apaga tudo em “Amostras e coleta”.</p>
      <div class="call-record-actions">
        <button type="button" class="call-record-big call-record-go" @click="accepted = true">Entendi, quero gravar</button>
        <button type="button" class="call-record-big" @click="emit('close')">Voltar</button>
      </div>
    </template>

    <template v-else>
      <p v-if="state?.status === 'finished'" class="call-record-note" role="status">Terminei o bloco. A escuta da Aegis já voltou ao normal.</p>
      <p v-else-if="state && state.status !== 'idle' && state.reason" class="call-record-warn" role="alert">{{ reasonText(state.reason, desktop) }}</p>
      <template v-if="open && record">
        <p class="call-record-note">Bloco parado: {{ label(SITUATIONS, record.situation) }}, {{ label(SPEAKERS, record.speaker) }}, {{ record.withCall ? 'a palavra Aegis' : 'outras coisas' }}. {{ record.done }} de {{ record.target }} chamadas guardadas.</p>
      </template>
      <template v-else>
        <div class="call-record-group" role="group" aria-label="Situação">
          <p class="call-record-label">Onde você está</p>
          <div class="call-record-choices">
            <button v-for="item in SITUATIONS" :key="item.id" type="button" class="call-record-choice" :aria-pressed="situation === item.id" @click="situation = item.id">{{ item.label }}</button>
          </div>
        </div>
        <div class="call-record-group" role="group" aria-label="Quem fala">
          <p class="call-record-label">Quem fala</p>
          <div class="call-record-choices">
            <button v-for="item in SPEAKERS" :key="item.id" type="button" class="call-record-choice" :aria-pressed="speaker === item.id" @click="speaker = item.id">{{ item.label }}</button>
          </div>
        </div>
        <div class="call-record-group" role="group" aria-label="O que diz">
          <p class="call-record-label">O que diz</p>
          <div class="call-record-choices">
            <button v-for="item in WORDS" :key="item.id" type="button" class="call-record-choice" :aria-pressed="word === item.id" @click="word = item.id">{{ item.label }}</button>
          </div>
        </div>
        <div class="call-record-group" role="group" aria-label="Quantas chamadas">
          <p class="call-record-label">Quantas chamadas neste bloco</p>
          <div class="call-record-choices">
            <button v-for="item in COUNTS" :key="item" type="button" class="call-record-choice" :aria-pressed="count === item" @click="count = item">{{ item }}</button>
          </div>
        </div>
      </template>
      <p v-if="!(state?.status === 'finished') && !open" class="call-record-note">{{ desktop ? 'A cada chamada a tela mostra “Prepare-se”. Diga a palavra com calma, cerca de um segundo e meio depois, quando aparecer “Agora” na tela.' : 'A cada chamada o celular vibra uma vez. Diga a palavra com calma, cerca de um segundo e meio depois da vibração, quando aparecer “Agora” na tela; longe da tela, conte só pela vibração.' }} Deixe a tela ligada: {{ count }} chamadas levam cerca de {{ blockText(count) }} e você pode pausar e continuar.</p>
      <p v-if="blocker" class="call-record-warn" role="alert">{{ blocker }}</p>
      <p v-if="failed" class="call-record-warn" role="alert">{{ dev('Não consegui falar com o celular agora. Tente de novo.') }}</p>
      <div class="call-record-actions">
        <button type="button" class="call-record-big call-record-go" :disabled="working || Boolean(blocker)" @click="start(!open)">{{ open ? 'Continuar' : 'Começar a gravar' }}</button>
        <button v-if="open" type="button" class="call-record-big" @click="endBlock">Encerrar bloco</button>
        <button v-if="(state?.kept ?? 0) > 0" type="button" class="call-record-big" @click="openReview">Revisar e enviar ({{ state?.kept }})</button>
        <button type="button" class="call-record-big" @click="emit('close')">Fechar</button>
      </div>
    </template>
  </section>
</template>

<style scoped>
.call-record { display: flex; flex-direction: column; gap: 14px; padding: 16px; margin-top: 12px; border: 1px solid var(--line-strong); border-radius: var(--radius-md); background: var(--surface); color: var(--text); }
.call-record-title { margin: 0; font-size: 1.375rem; }
.call-record-note, .call-record-small-text, .call-record-progress { margin: 0; color: var(--muted); font-size: 1.0625rem; line-height: 1.4; }
.call-record-warn { margin: 0; color: var(--warn); font-size: 1.125rem; line-height: 1.4; }
.call-record-label { margin: 0 0 6px; font-size: 1.0625rem; font-weight: 600; }
.call-record-stage { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 18px 8px; text-align: center; min-height: 14rem; justify-content: center; }
.call-record-big-text { margin: 0; font-size: 1.875rem; font-weight: 700; line-height: 1.2; overflow-wrap: anywhere; }
.call-record-now { color: var(--accent-strong); }
.call-record-count { margin: 0; font-size: 4rem; font-weight: 700; line-height: 1; color: var(--accent); }
.call-record-actions { display: flex; flex-direction: column; gap: 10px; width: 100%; }
.call-record-choices { display: flex; flex-wrap: wrap; gap: 8px; }
.call-record-choice { min-height: 48px; padding: 8px 14px; font-size: 1.0625rem; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
.call-record-choice[aria-pressed='true'] { border-color: transparent; color: var(--accent-ink); background: var(--accent); font-weight: 600; }
.call-record-big { min-height: 64px; padding: 12px 16px; font-size: 1.25rem; font-weight: 600; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
.call-record-big:disabled { opacity: .5; cursor: not-allowed; }
.call-record-go { border-color: transparent; color: var(--accent-ink); background: var(--accent); }
.call-record-stop { color: var(--warn); background: transparent; border-color: color-mix(in srgb, var(--warn) 45%, transparent); }
.call-record-part { border-top: 1px solid var(--line); padding-top: 8px; display: flex; flex-direction: column; gap: 8px; }
.call-record-part h5 { margin: 0; font-size: 1.0625rem; }
.call-record-list { margin: 0; padding: 0; list-style: none; display: flex; flex-direction: column; gap: 8px; }
.call-record-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.call-record-clip { flex: 1 1 100%; font-size: 1rem; line-height: 1.35; overflow-wrap: anywhere; }
.call-record-small { min-height: 48px; padding: 8px 14px; flex: 1 1 0; font-size: 1.0625rem; border-radius: var(--radius-sm); border: 1px solid var(--line-strong); color: var(--text); background: var(--surface-raised); cursor: pointer; }
</style>
