// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { invoke } from '@tauri-apps/api/core';
import { reasonText as callReasonText, sendText } from './callRecord.js';

/**
 * "Teste de eco" (phone only): does the phone tell the owner's voice from hers while she talks? Three ways, one at a time:
 * 60 s of her alone, 12 lines said over her, 20 s with the TV on. Audio crosses this boundary only when the owner plays one clip.
 */
export type EchoWayId = 'speaker_builtin' | 'speaker_own' | 'headphones';
export type EchoTestOperation = 'echoTestState' | 'echoTestStart' | 'echoTestPause' | 'echoTestEnd' | 'echoTestList' | 'echoTestClip' | 'echoTestDiscard' | 'echoTestSend';
export type EchoTestStatus = 'idle' | 'ready' | 'running' | 'waiting' | 'finished' | 'stopped' | 'failed';
export type EchoPart = 'alone' | 'phrase' | 'tv';

export const WAYS: readonly { id: EchoWayId; label: string; how: string }[] = [
  { id: 'speaker_builtin', label: 'Alto-falante, cancelador do celular', how: 'Sem fone. O celular tira sozinho o eco da voz dela. Deixe-o onde você conversa, com o volume de sempre.' },
  { id: 'speaker_own', label: 'Alto-falante, cancelador da Aegis', how: 'Sem fone, no mesmo lugar e volume da anterior. Aqui quem tira o eco é a Aegis, numa conta feita depois.' },
  { id: 'headphones', label: 'Fone', how: 'Coloque o fone e deixe o microfone do celular como sempre.' }
];
export const wayLabel = (id: string): string => WAYS.find(way => way.id === id)?.label ?? id;

/** What you say over her, in order. The codes are the ones the phone and the server use; a test compares them with the phone's list. */
export const PHRASES: Readonly<Record<string, string>> = {
  aham: 'aham', hum: 'hum', nossa_que_legal: 'nossa, que legal', serio: 'sério?', para: 'para', espera: 'espera',
  nao_e_terca: 'não, é terça', nao_e_quarta: 'não, é quarta', e_amanha: 'e amanhã?', e_depois: 'e depois?'
};
export const phraseText = (code: string): string => PHRASES[code] ?? code;

/** Seconds of each part of a way, the same as the constants of HandsFreeEchoTest.kt (a test compares them). */
export const TIMING = { ready: 3, alone: 60, lines: 12, lineSlot: 3, tv: 20 } as const;

export interface EchoStep { kind: 'preparing' | 'ready' | 'alone' | 'lead' | 'line' | 'tv' | 'finishing' | 'done'; secondsLeft: number; index: number; phrase: string | null; next: string | null }
export interface EchoProgress { way: EchoWayId; stage: number }
export interface EchoTestState {
  status: EchoTestStatus; reason: string | null; step: EchoStep | null; echo: EchoProgress | null; stages: Record<EchoWayId, number>;
  collection: boolean; kept: number; waiting: number; sendStatus: string;
}
export interface KeptEcho { id: string; way: EchoWayId; part: EchoPart; phrase: string; at: number; level: number }

export class EchoTestError extends Error { constructor() { super('invalid_response'); } }
const bad = (): never => { throw new EchoTestError(); };
const record = (value: unknown): Record<string, unknown> => (value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : bad());
const finite = (value: unknown): number => (typeof value === 'number' && Number.isFinite(value) ? value : bad());
const wayId = (value: unknown): EchoWayId => (WAYS.some(way => way.id === value) ? value as EchoWayId : bad());

const STATUSES: readonly string[] = ['idle', 'ready', 'running', 'waiting', 'finished', 'stopped', 'failed'];
const STEPS: readonly string[] = ['preparing', 'ready', 'alone', 'lead', 'line', 'tv', 'finishing', 'done'];

export function parseEchoTestState(value: unknown): EchoTestState {
  const row = record(value);
  if (!STATUSES.includes(String(row.status))) bad();
  const step = row.step === undefined || row.step === null ? null : record(row.step);
  if (step && !STEPS.includes(String(step.kind))) bad();
  const echo = row.echo === undefined || row.echo === null ? null : record(row.echo);
  const stages = record(row.stages);
  return {
    status: row.status as EchoTestStatus, reason: typeof row.reason === 'string' ? row.reason : null,
    step: step && { kind: step.kind as EchoStep['kind'], secondsLeft: finite(step.secondsLeft), index: finite(step.index),
      phrase: typeof step.phrase === 'string' ? step.phrase : null, next: typeof step.next === 'string' ? step.next : null },
    echo: echo && { way: wayId(echo.way), stage: finite(echo.stage) },
    stages: { speaker_builtin: finite(stages.speaker_builtin), speaker_own: finite(stages.speaker_own), headphones: finite(stages.headphones) },
    collection: row.collection === true, kept: finite(row.kept), waiting: finite(row.waiting), sendStatus: typeof row.sendStatus === 'string' ? row.sendStatus : 'ready'
  };
}

export function parseKeptEchoes(value: unknown): KeptEcho[] {
  const row = record(value);
  if (!Array.isArray(row.clips)) bad();
  return (row.clips as unknown[]).map(item => {
    const clip = record(item);
    if (typeof clip.id !== 'string' || !['alone', 'phrase', 'tv'].includes(String(clip.part))) bad();
    return { id: clip.id as string, way: wayId(clip.way), part: clip.part as EchoPart, phrase: typeof clip.phrase === 'string' ? clip.phrase : '', at: finite(clip.at), level: finite(clip.level) };
  });
}

async function call(operation: EchoTestOperation, callArg?: string): Promise<unknown> {
  try { return await invoke<unknown>('node_hands_free', callArg === undefined ? { operation } : { operation, callArg }); }
  catch { throw new EchoTestError(); }
}

/** An empty [way] continues the paused one. */
export const echoTestState = async (): Promise<EchoTestState> => parseEchoTestState(await call('echoTestState'));
export const echoTestStart = async (way?: EchoWayId): Promise<EchoTestState> => parseEchoTestState(await call('echoTestStart', way ?? ''));
export const echoTestPause = async (): Promise<EchoTestState> => parseEchoTestState(await call('echoTestPause'));
export const echoTestEnd = async (): Promise<EchoTestState> => parseEchoTestState(await call('echoTestEnd'));
export const echoTestSend = async (): Promise<EchoTestState> => parseEchoTestState(await call('echoTestSend'));
export const echoTestList = async (): Promise<KeptEcho[]> => parseKeptEchoes(await call('echoTestList'));
export const echoTestDiscard = async (id: string): Promise<EchoTestState> => parseEchoTestState(await call('echoTestDiscard', id));
export async function echoTestClip(id: string): Promise<string> {
  const wav = record(await call('echoTestClip', id)).wav;
  return typeof wav === 'string' && wav.length > 0 ? wav : bad();
}

const REASONS: Record<string, string> = {
  need_speaker: 'Tire o fone e deixe o som sair pelo alto-falante do celular. Depois continue.',
  need_headphones: 'Coloque o fone para esta parte. Depois continue.',
  reading_unavailable: 'Não consegui pegar a voz dela no seu servidor. Confira a conexão e se o servidor de voz está no ar. Depois tente de novo.',
  tv: 'Ligue a TV, com o volume que você usa, e toque em “Continuar”.'
};
export const reasonText = (code: string | null): string => (code && REASONS[code]) || callReasonText(code);
export { sendText };

/** What each way has done: 0 not started, 1 and 2 paused part way, 3 done. */
export const wayDone = (state: EchoTestState | null, id: EchoWayId): boolean => (state?.stages[id] ?? 0) >= 3;
export const allDone = (state: EchoTestState | null): boolean => WAYS.every(way => wayDone(state, way.id));
/** Below this the microphone heard almost nothing. */
export const QUIET_DB = -55;
export const partName = (clip: KeptEcho): string => (clip.part === 'alone' ? 'Só ela' : clip.part === 'tv' ? 'Com a TV' : `Frase: ${phraseText(clip.phrase)}`);
