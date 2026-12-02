import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { cancelSpeech, getVoiceStatus, streamSpeech } from '../services/aegisApi';
import { VoicePlaybackService, type VoicePlaybackState } from '../services/voicePlaybackService';
import { acquireAudio } from '../services/audioOwnership';
import { clientEnvironment, type ClientEnvironment } from '../services/clientEnvironment';

import { autoSpeak, setAutoSpeakPreference } from '../services/voicePreference';

export function useAegisVoice() {
  const player = new VoicePlaybackService();
  const playbackState = ref<VoicePlaybackState>('idle');
  const voiceAvailable = ref(true);
  const voiceMessage = ref<string | null>(null);
  let activeTurnId: string | null = null;
  let activeSpeechRequestId: string | null = null;
  let activeNativeSpeech: ClientEnvironment['nativeSpeech'];
  let controller: AbortController | null = null;
  let playbackRequest = 0;
  let releaseAudio: (() => Promise<void>) | null = null;
  player.onState((state) => { playbackState.value = state; });

  const isBusy = computed(() => playbackState.value === 'buffering' || playbackState.value === 'playing' || playbackState.value === 'initializing');

  function setAutoSpeak(value: boolean): void {
    setAutoSpeakPreference(value);
    if (value) void prepare();
  }

  async function prepare(): Promise<boolean> {
    try {
      if (!clientEnvironment().nativeSpeech) await player.ensureReady();
      return true;
    } catch {
      voiceAvailable.value = false;
      voiceMessage.value = 'Toque em Ativar áudio para ouvir a Aegis.';
      return false;
    }
  }

  async function speak(turnId: string, assistantMessageId: string, manual = false, privateSpeech?: ClientEnvironment['nativeSpeech']): Promise<boolean> {
    const stopping = stop();
    const request = playbackRequest;
    await stopping;
    if (request !== playbackRequest || (!privateSpeech && !(await prepare())) || request !== playbackRequest) return false;
    if (!manual && !autoSpeak.value) return false;
    let lease: () => Promise<void>;
    try { lease = await acquireAudio('playback'); }
    catch { if (request === playbackRequest) voiceMessage.value = 'O áudio está em uso pela sessão hands-free. Aguarde ou cancele a sessão.'; return false; }
    if (request !== playbackRequest) { await lease().catch(() => undefined); return false; }
    releaseAudio = lease;
    const speechRequestId = crypto.randomUUID();
    const generation = player.begin();
    activeTurnId = turnId;
    activeSpeechRequestId = speechRequestId;
    const native = privateSpeech ?? clientEnvironment().nativeSpeech;
    activeNativeSpeech = native;
    const speechController = new AbortController();
    controller = speechController;
    const ownsSpeech = (): boolean => request === playbackRequest && activeTurnId === turnId &&
      activeSpeechRequestId === speechRequestId && !speechController.signal.aborted;
    voiceMessage.value = 'Preparando voz';
    let played = false;
    try {
      if (native) {
        playbackState.value = 'buffering';
        await native.speak(turnId, assistantMessageId, speechRequestId);
        played = true;
        if (ownsSpeech()) playbackState.value = 'idle';
      } else {
        const playedBefore = player.getMetrics().playedAudioSeconds;
        await streamSpeech({ turnId, speechRequestId, assistantMessageId }, async (chunk) => {
          if (!ownsSpeech()) return;
          await player.enqueuePcm(chunk, generation);
          if (ownsSpeech()) voiceMessage.value = 'Falando';
        }, speechController.signal);
        await player.finish(generation);
        played = player.getMetrics().playedAudioSeconds > playedBefore;
      }
      if (ownsSpeech()) {
        voiceAvailable.value = true;
        voiceMessage.value = null;
      }
    } catch (error) {
      if (ownsSpeech()) {
        if (privateSpeech) {
          player.stop();
          voiceMessage.value = null;
        } else {
          player.fail();
          voiceAvailable.value = false;
          voiceMessage.value = error instanceof TypeError ? 'Serviço de voz indisponível.'
            : error instanceof Error ? error.message : 'Não consegui reproduzir a voz.';
        }
      }
    } finally {
      if (releaseAudio === lease) releaseAudio = null;
      await lease().catch(() => undefined);
    }
    return played && ownsSpeech();
  }

  async function stop(): Promise<void> {
    playbackRequest++;
    const speechRequestId = activeSpeechRequestId;
    const native = activeNativeSpeech;
    activeNativeSpeech = undefined;
    activeTurnId = null;
    activeSpeechRequestId = null;
    const stoppedController = controller;
    controller = null;
    const release = releaseAudio;
    releaseAudio = null;
    player.stop();
    stoppedController?.abort();
    voiceMessage.value = null;
    // Snapshot ownership before asynchronous native cancellation; an old stop must
    // never abort the controller or release the lease of a newer replay.
    if (speechRequestId) await native?.stop(speechRequestId).catch(() => undefined);
    if (release) await release().catch(() => undefined);
    if (speechRequestId) {
      try { await cancelSpeech(speechRequestId); } catch { /* local stop is already complete */ }
    }
  }

  async function refreshStatus(): Promise<void> {
    try { voiceAvailable.value = (await getVoiceStatus()).available; } catch { voiceAvailable.value = false; }
  }

  watch(autoSpeak, enabled => { if (!enabled) void stop(); });
  onBeforeUnmount(() => { void stop(); });
  return { autoSpeak, playbackState, voiceAvailable, voiceMessage, isBusy, setAutoSpeak, prepare, speak, stop, refreshStatus };
}
