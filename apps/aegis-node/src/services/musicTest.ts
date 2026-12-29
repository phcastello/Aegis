// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { invoke } from '@tauri-apps/api/core';

/** "Teste com música": numbers only. Audio never crosses this boundary. */
export type MusicTestAnswer = 'same' | 'little' | 'much';
export type MusicTestOperation = 'musicTestState' | 'musicTestStart' | 'musicTestStop' | 'musicTestSend' | 'musicTestAnswer' | 'musicTestRecord' | 'musicTestRecordEnd';
export type MusicTestStatus = 'idle' | 'ready' | 'running' | 'finished' | 'stopped' | 'failed';
export type MusicTestSend = 'idle' | 'sending' | 'sent' | 'failed';
export type MusicTestStepKind = 'preparing' | 'opening' | 'settle' | 'music' | 'prompt' | 'call' | 'block' | 'pause' | 'question' | 'finishing' | 'done';

export interface MusicTestStep { kind: MusicTestStepKind; secondsLeft: number; distance: number; attempt: number; attempts: number; way: number; ways: number }
export interface MusicTestCall { distance: number; attempt: number; rmsDb: number; peakDb: number; detectorPeak: number; verifierScore: number | null; wouldWake: boolean }
export interface MusicTestChanges { modeChanged?: boolean; volumeChanged?: boolean; routeChanged?: boolean; playerStopped?: boolean }
export interface MusicTestWay {
  way: 'mic' | 'voice_recognition' | 'communication_aec' | 'communication_aec_mode';
  order: number; unavailable: string | null; musicAloneDb: number | null; musicVsMicDb: number | null; musicAloneWakes: boolean;
  calls: MusicTestCall[]; changes: MusicTestChanges; answer: MusicTestAnswer | 'none' | null;
}
export interface MusicTestReference { consent: boolean; hits: number; tries: number; rmsDb: number | null }
export interface MusicTestResult { schemaVersion: 1; status: string; reason: string | null; ways: MusicTestWay[]; reference: MusicTestReference | null; restoreFailed: boolean; restored: Record<string, boolean> | null }
/** Progress of "Gravar chamadas com música": only counts and the kind of music asked for. */
export interface MusicRecordProgress { done: number; total: number; block: number; kind: 'calm' | 'singing' | 'heavy' }
export interface MusicTestState { mode: 'test' | 'record'; record: MusicRecordProgress | null; status: MusicTestStatus; reason: string | null; step: MusicTestStep | null; send: MusicTestSend; sendable: boolean; result: MusicTestResult | null }

const STATUSES: readonly string[] = ['idle', 'ready', 'running', 'finished', 'stopped', 'failed'];
const SENDS: readonly string[] = ['idle', 'sending', 'sent', 'failed'];
const STEPS: readonly string[] = ['preparing', 'opening', 'settle', 'music', 'prompt', 'call', 'block', 'pause', 'question', 'finishing', 'done'];
const WAYS: readonly string[] = ['mic', 'voice_recognition', 'communication_aec', 'communication_aec_mode'];

export class MusicTestError extends Error { constructor() { super('invalid_response'); } }
const bad = (): never => { throw new MusicTestError(); };
const record = (value: unknown): Record<string, unknown> => (value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : bad());
const finite = (value: unknown): number => (typeof value === 'number' && Number.isFinite(value) ? value : bad());
const nullableNumber = (value: unknown): number | null => (value === null || value === undefined ? null : finite(value));

function step(value: unknown): MusicTestStep {
  const row = record(value);
  if (!STEPS.includes(String(row.kind))) bad();
  return { kind: row.kind as MusicTestStepKind, secondsLeft: finite(row.secondsLeft), distance: finite(row.distance), attempt: finite(row.attempt), attempts: finite(row.attempts), way: finite(row.way), ways: finite(row.ways) };
}

function result(value: unknown): MusicTestResult {
  const row = record(value);
  if (row.schemaVersion !== 1 || !Array.isArray(row.ways)) bad();
  const ways = (row.ways as unknown[]).map((entry): MusicTestWay => {
    const way = record(entry);
    if (!WAYS.includes(String(way.way)) || !Array.isArray(way.calls)) bad();
    const calls = (way.calls as unknown[]).map((item): MusicTestCall => {
      const call = record(item);
      if (typeof call.wouldWake !== 'boolean') bad();
      return { distance: finite(call.distance), attempt: finite(call.attempt), rmsDb: finite(call.rmsDb), peakDb: finite(call.peakDb), detectorPeak: finite(call.detectorPeak), verifierScore: nullableNumber(call.verifierScore), wouldWake: call.wouldWake as boolean };
    });
    const answer = way.answer === null || way.answer === undefined ? null : String(way.answer);
    if (answer !== null && !['same', 'little', 'much', 'none'].includes(answer)) bad();
    return {
      way: way.way as MusicTestWay['way'], order: finite(way.order), unavailable: typeof way.unavailable === 'string' ? way.unavailable : null,
      musicAloneDb: nullableNumber(way.musicAloneDb), musicVsMicDb: nullableNumber(way.musicVsMicDb), musicAloneWakes: way.musicAloneWakes === true, calls,
      changes: way.changes && typeof way.changes === 'object' ? way.changes as MusicTestChanges : {}, answer: answer as MusicTestWay['answer']
    };
  });
  const ref = row.reference === null || row.reference === undefined ? null : record(row.reference);
  return {
    schemaVersion: 1, status: String(row.status), reason: typeof row.reason === 'string' ? row.reason : null, ways,
    reference: ref && { consent: ref.consent === true, hits: finite(ref.hits), tries: finite(ref.tries), rmsDb: nullableNumber(ref.rmsDb) },
    restoreFailed: row.restoreFailed === true, restored: row.restored && typeof row.restored === 'object' ? row.restored as Record<string, boolean> : null
  };
}

export function parseMusicTestState(value: unknown): MusicTestState {
  const row = record(value);
  if (!STATUSES.includes(String(row.status))) bad();
  const send = row.send === undefined ? 'idle' : String(row.send);
  if (!SENDS.includes(send)) bad();
  const rec = row.record === undefined || row.record === null ? null : record(row.record);
  if (rec && !['calm', 'singing', 'heavy'].includes(String(rec.kind))) bad();
  return {
    mode: rec ? 'record' : 'test',
    record: rec ? { done: finite(rec.done), total: finite(rec.total), block: finite(rec.block), kind: rec.kind as MusicRecordProgress['kind'] } : null,
    status: row.status as MusicTestStatus, reason: typeof row.reason === 'string' ? row.reason : null,
    step: row.step === undefined || row.step === null ? null : step(row.step), send: send as MusicTestSend,
    sendable: row.sendable === true, result: row.result === undefined || row.result === null ? null : result(row.result)
  };
}

export async function musicTest(operation: MusicTestOperation, answer?: MusicTestAnswer): Promise<MusicTestState> {
  try { return parseMusicTestState(await invoke<unknown>('node_hands_free', answer ? { operation, musicAnswer: answer } : { operation })); }
  catch { throw new MusicTestError(); }
}

const REASONS: Record<string, string> = {
  no_music: 'Não ouvi música tocando neste celular. Ponha a música para tocar e comece de novo.',
  no_collection: 'A coleta de amostras está desligada. Ligue em “Amostras e coleta” e comece de novo.',
  capture_failed: 'O microfone parou de responder. Suas chamadas já gravadas ficaram guardadas; continue quando quiser.',
  no_permission: 'Falta permitir o microfone. Volte às configurações das mãos livres e toque em “Permitir microfone”.',
  microphone_muted: 'O microfone do celular está desligado. Ligue e comece de novo.',
  in_call: 'O celular está em chamada ou em outro uso do áudio. Termine e comece de novo.',
  busy: 'A Aegis está ocupada neste momento. Espere um instante e comece de novo.',
  no_model: 'O modelo da palavra “Aegis” não está instalado. Importe o modelo nas configurações das mãos livres.',
  left: 'O teste parou porque você saiu da tela ou a tela apagou. Tudo voltou ao normal.',
  stopped: 'Teste parado. Tudo voltou ao normal.',
  effect_lost: 'O cancelador de eco do celular parou. Nada foi gravado errado; continue quando quiser.',
  silenced: 'Outro aplicativo pegou o microfone. Continue quando ele largar.',
  unexpected: 'Algo deu errado no meio do teste. Tudo voltou ao normal; pode tentar de novo.'
};
export function reasonText(code: string | null): string { return REASONS[code ?? ''] ?? REASONS.unexpected; }

export const WAY_NAMES: Record<MusicTestWay['way'], string> = {
  mic: 'Como a escuta é hoje',
  voice_recognition: 'Microfone para reconhecer voz',
  communication_aec: 'Cancelador de eco do fabricante, sem mudar o modo do áudio',
  communication_aec_mode: 'Cancelador de eco do fabricante, mudando o modo do áudio'
};
const UNAVAILABLE: Record<string, string> = {
  no_maker_aec: 'este celular não tem cancelador de eco do fabricante', no_aec: 'este celular não tem cancelador de eco',
  sdk_too_old: 'o Android deste celular é antigo demais', capture_failed: 'o microfone parou de responder', record_unavailable: 'o microfone não abriu',
  open_failed: 'não foi possível abrir', silenced: 'uma chamada ou outro aplicativo tomou o microfone no meio da etapa', effect_lost: 'o cancelador de eco desligou no meio da etapa', aec_not_enabled: 'o cancelador não ligou', native_aec_non_speaker_route: 'a música não está saindo pelo alto-falante do celular'
};
const ANSWERS: Record<string, string> = { same: 'Você disse que a música não mudou.', little: 'Você disse que a música mudou um pouco.', much: 'Você disse que a música mudou muito.', none: 'Você não respondeu se a música mudou.' };
const DISTANCE = (m: number) => `${m} ${m === 1 ? 'metro' : 'metros'}`;
const dB = (value: number) => `${value.toLocaleString('pt-BR', { maximumFractionDigits: 1, minimumFractionDigits: 1 })} dB`;

export interface MusicTestSummary { title: string; lines: string[] }

/** What the screen shows at the end: plain words first, the numbers inside them. */
export function summarize(value: MusicTestResult): MusicTestSummary[] {
  const rows = [...value.ways].sort((a, b) => a.order - b.order).map((way): MusicTestSummary => {
    if (way.unavailable) return { title: WAY_NAMES[way.way], lines: [`Não deu para medir: ${UNAVAILABLE[way.unavailable] ?? 'não ficou disponível'}.`] };
    const lines: string[] = [];
    const distances = [...new Set(way.calls.map(call => call.distance))];
    for (const distance of distances) {
      const calls = way.calls.filter(call => call.distance === distance);
      const woke = calls.filter(call => call.wouldWake).length;
      lines.push(`A ${DISTANCE(distance)}: a Aegis acordaria em ${woke} de ${calls.length} chamadas.`);
    }
    const total = way.calls.filter(call => call.wouldWake).length;
    lines.push(`No total: ${total} de ${way.calls.length}.`);
    if (way.musicAloneDb !== null) lines.push(`A música sozinha chega ao microfone a ${dB(way.musicAloneDb)}${way.way !== 'mic' && way.musicVsMicDb !== null ? `, ${dB(Math.abs(way.musicVsMicDb))} ${way.musicVsMicDb < 0 ? 'menos' : 'mais'} que hoje` : ''}.`);
    const changes = way.changes;
    const moved = [changes.volumeChanged && 'o volume', changes.routeChanged && 'o caminho do som'].filter(Boolean);
    lines.push(moved.length ? `O celular mudou ${moved.join(' e ')}.` : 'O celular não mudou volume nem caminho do som.');
    if (changes.playerStopped) lines.push('A música parou no meio desta etapa. As chamadas dela podem não valer.');
    if (way.musicAloneWakes) lines.push('Só com a música, sem ninguém falar, a Aegis também acordaria. Estas chamadas não provam nada.');
    if (way.answer) lines.push(ANSWERS[way.answer]);
    return { title: WAY_NAMES[way.way], lines };
  });
  const ref = value.reference;
  rows.push({
    title: 'Permissão para ouvir o áudio do celular',
    lines: [!ref || !ref.consent ? 'Você ainda não deu essa permissão; não medi. Ela não foi pedida agora.'
      : ref.hits > 0 ? `O aplicativo de música deixou passar: ${ref.hits} de ${ref.tries} leituras com som.`
        : `O aplicativo de música não deixou passar nada: 0 de ${ref.tries} leituras com som.`]
  });
  if (value.restoreFailed || (value.restored && Object.values(value.restored).some(ok => !ok))) {
    rows.push({ title: 'Atenção', lines: ['Algo do celular pode não ter voltado ao que era antes. Confira o volume e a escuta.'] });
  }
  return rows;
}
