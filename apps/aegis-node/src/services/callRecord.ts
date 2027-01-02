// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { invoke } from '@tauri-apps/api/core';

/** "Gravar chamadas": one block of calls in one situation. Audio crosses this boundary only when the owner plays one clip. */
export type CallSituation = 'near' | 'far' | 'other_room' | 'tv_on' | 'shower' | 'fan' | 'quiet_voice' | 'sleepy' | 'hurry' | 'street' | 'other';
export type CallSpeaker = 'me' | 'other_man' | 'woman';
export type CallWord = 'aegis' | 'other';
export type CallRecordOperation = 'callRecordState' | 'callRecordStart' | 'callRecordPause' | 'callRecordEnd' | 'callRecordList' | 'callRecordClip' | 'callRecordDiscard' | 'callRecordSend';
export type CallRecordStatus = 'idle' | 'ready' | 'running' | 'finished' | 'stopped' | 'failed';

export const SITUATIONS: readonly { id: CallSituation; label: string }[] = [
  { id: 'near', label: 'Perto' }, { id: 'far', label: 'Longe' }, { id: 'other_room', label: 'Outro cômodo' }, { id: 'tv_on', label: 'TV ligada' },
  { id: 'shower', label: 'Chuveiro' }, { id: 'fan', label: 'Ventilador' }, { id: 'quiet_voice', label: 'Falando baixo' }, { id: 'sleepy', label: 'Com sono' },
  { id: 'hurry', label: 'Com pressa' }, { id: 'street', label: 'Na rua' }, { id: 'other', label: 'Outra' }
];
export const SPEAKERS: readonly { id: CallSpeaker; label: string }[] = [{ id: 'me', label: 'Eu' }, { id: 'other_man', label: 'Outro homem' }, { id: 'woman', label: 'Uma mulher' }];
export const WORDS: readonly { id: CallWord; label: string }[] = [{ id: 'aegis', label: 'A palavra Aegis' }, { id: 'other', label: 'Outras coisas' }];
export const COUNTS: readonly number[] = [10, 20, 30, 50];
/** Seconds of each part of a block, the same as the constants of HandsFreeCallRecording.kt (a test compares them). */
export const TIMING = { ready: 5, rest: 2, wait: 0.5, window: 4 } as const;
export const blockSeconds = (count: number): number => TIMING.ready + count * (TIMING.rest + TIMING.wait + TIMING.window);
/** The real length of a block in everyday words, to the nearest half minute. */
export function blockText(count: number): string {
  const halves = Math.max(1, Math.round(blockSeconds(count) / 30));
  const minutes = Math.floor(halves / 2);
  const whole = minutes === 0 ? 'meio minuto' : `${minutes} ${minutes === 1 ? 'minuto' : 'minutos'}`;
  return halves % 2 === 0 ? whole : minutes === 0 ? whole : `${whole} e meio`;
}
export const label = (list: readonly { id: string; label: string }[], id: string): string => list.find(item => item.id === id)?.label ?? id;

export interface CallRecordStep { kind: 'preparing' | 'ready' | 'rest' | 'ask' | 'lead' | 'call' | 'finishing' | 'done'; secondsLeft: number }
export interface CallRecordProgress { done: number; target: number; situation: CallSituation; speaker: CallSpeaker; withCall: boolean }
export interface CallRecordState {
  status: CallRecordStatus; reason: string | null; step: CallRecordStep | null; record: CallRecordProgress | null;
  collection: boolean; kept: number; waiting: number; sendStatus: string;
}
export interface KeptClip { id: string; situation: CallSituation; speaker: CallSpeaker; withCall: boolean; at: number; level: number; block: string }

export class CallRecordError extends Error { constructor() { super('invalid_response'); } }
const bad = (): never => { throw new CallRecordError(); };
const record = (value: unknown): Record<string, unknown> => (value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : bad());
const finite = (value: unknown): number => (typeof value === 'number' && Number.isFinite(value) ? value : bad());
const oneOf = <T extends string>(list: readonly { id: T }[], value: unknown): T => (list.some(item => item.id === value) ? value as T : bad());

const STATUSES: readonly string[] = ['idle', 'ready', 'running', 'finished', 'stopped', 'failed'];
const STEPS: readonly string[] = ['preparing', 'ready', 'rest', 'ask', 'lead', 'call', 'finishing', 'done'];

export function parseCallRecordState(value: unknown): CallRecordState {
  const row = record(value);
  if (!STATUSES.includes(String(row.status))) bad();
  const step = row.step === undefined || row.step === null ? null : record(row.step);
  if (step && !STEPS.includes(String(step.kind))) bad();
  const rec = row.record === undefined || row.record === null ? null : record(row.record);
  return {
    status: row.status as CallRecordStatus, reason: typeof row.reason === 'string' ? row.reason : null,
    step: step && { kind: step.kind as CallRecordStep['kind'], secondsLeft: finite(step.secondsLeft) },
    record: rec && { done: finite(rec.done), target: finite(rec.target), situation: oneOf(SITUATIONS, rec.situation), speaker: oneOf(SPEAKERS, rec.speaker), withCall: rec.withCall === true },
    collection: row.collection === true, kept: finite(row.kept), waiting: finite(row.waiting), sendStatus: typeof row.sendStatus === 'string' ? row.sendStatus : 'ready'
  };
}

export function parseKeptClips(value: unknown): KeptClip[] {
  const row = record(value);
  if (!Array.isArray(row.clips)) bad();
  return (row.clips as unknown[]).map(item => {
    const clip = record(item);
    if (typeof clip.id !== 'string' || typeof clip.withCall !== 'boolean') bad();
    return { id: clip.id as string, situation: oneOf(SITUATIONS, clip.situation), speaker: oneOf(SPEAKERS, clip.speaker), withCall: clip.withCall as boolean, at: finite(clip.at), level: finite(clip.level), block: typeof clip.block === 'string' ? clip.block : '' };
  });
}

async function call(operation: CallRecordOperation, callArg?: string): Promise<unknown> {
  try { return await invoke<unknown>('node_hands_free', callArg === undefined ? { operation } : { operation, callArg }); }
  catch { throw new CallRecordError(); }
}

/** An empty [choice] continues the paused block. */
export const callRecordState = async (): Promise<CallRecordState> => parseCallRecordState(await call('callRecordState'));
export const callRecordStart = async (choice?: { situation: CallSituation; speaker: CallSpeaker; word: CallWord; count: number }): Promise<CallRecordState> =>
  parseCallRecordState(await call('callRecordStart', choice ? `${choice.situation}|${choice.speaker}|${choice.word}|${choice.count}` : ''));
export const callRecordPause = async (): Promise<CallRecordState> => parseCallRecordState(await call('callRecordPause'));
export const callRecordEnd = async (): Promise<CallRecordState> => parseCallRecordState(await call('callRecordEnd'));
export const callRecordSend = async (): Promise<CallRecordState> => parseCallRecordState(await call('callRecordSend'));
export const callRecordList = async (): Promise<KeptClip[]> => parseKeptClips(await call('callRecordList'));
export const callRecordDiscard = async (id: string): Promise<CallRecordState> => parseCallRecordState(await call('callRecordDiscard', id));
export async function callRecordClip(id: string): Promise<string> {
  const wav = record(await call('callRecordClip', id)).wav;
  return typeof wav === 'string' && wav.length > 0 ? wav : bad();
}

const REASONS: Record<string, string> = {
  no_collection: 'A coleta de amostras está desligada. Ligue em “Amostras e coleta” e comece de novo.',
  capture_failed: 'O microfone parou de responder. O que já foi gravado ficou guardado; continue quando quiser.',
  no_permission: 'Falta permitir o microfone. Volte às configurações das mãos livres e toque em “Permitir microfone”.',
  microphone_muted: 'O microfone do celular está desligado. Ligue e comece de novo.',
  in_call: 'O celular está em chamada ou em outro uso do áudio. Termine e continue depois.',
  busy: 'A Aegis está ocupada neste momento. Espere um instante e tente de novo.',
  no_model: 'O modelo da palavra “Aegis” não está instalado. Importe o modelo nas configurações das mãos livres.',
  left: 'Parei porque você saiu da tela ou a tela apagou. A escuta voltou ao normal; o que foi gravado ficou guardado.',
  paused: 'Pausado. A escuta da Aegis já voltou ao normal.',
  stopped: 'Parado. A escuta da Aegis já voltou ao normal.',
  storage_full: 'A fila de amostras do celular encheu. Envie ou jogue fora o que já gravou.',
  silenced: 'Outro aplicativo pegou o microfone. Continue quando ele largar.',
  unexpected: 'Algo deu errado no meio da gravação. A escuta voltou ao normal; o que foi gravado ficou guardado.'
};
/** On a computer the same words say "computador" where the phone's say "celular". */
export const forDevice = (text: string, desktop: boolean): string => (desktop ? text.replace(/celular/g, 'computador') : text);
export const reasonText = (code: string | null, desktop = false): string => forDevice(REASONS[code ?? ''] ?? REASONS.unexpected, desktop);

const SENDS: Record<string, string> = {
  waiting: 'Esperando conexão ou enviando.', sent: 'Tudo enviado para o seu servidor.',
  server_full: 'O servidor está sem espaço para amostras. Apague amostras antigas em “Amostras e coleta”; as suas ficam guardadas aqui.',
  server_old: 'O servidor ainda não é a versão que recebe estas gravações. Atualize o servidor; elas ficam guardadas aqui e sobem sozinhas depois.',
  queue_full: 'A fila do celular encheu. Jogue fora o que não quiser guardar.', rejected: 'O servidor recusou uma das gravações.'
};
export const sendText = (status: string, desktop = false): string => forDevice(SENDS[status] ?? '', desktop);

export function clipName(clip: KeptClip): string {
  return `${label(SITUATIONS, clip.situation)} · ${label(SPEAKERS, clip.speaker)} · ${clip.withCall ? 'Aegis' : 'outras coisas'}`;
}
/** Below this the microphone heard almost nothing: the word is probably not in the clip. */
export const QUIET_DB = -55;
