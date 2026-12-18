// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export interface SpokenReminder {
  reminderId: string;
  revision: number;
  generation: number;
  conversationId: string;
  messageId: string;
  requiresPrivateAudio: boolean;
}

export interface NativeSpokenReminder extends SpokenReminder {
  spokenAt: number;
  focusedAtCompletion: boolean;
}
export interface SpokenReminderReadiness { idleMilliseconds: number; privateAudio: boolean; mediaPlaying: boolean }
export type SpokenReminderAction = { action: 'acknowledge' } | { action: 'snooze'; snoozeMinutes: number };
export interface SpokenReminderAdapter {
  nativeDelivery?: boolean;
  opportunity(): Promise<{ requiresPrivateAudio: boolean } | null>;
  readiness(privateOnly: boolean): Promise<SpokenReminderReadiness | null>;
  claim(readiness?: SpokenReminderReadiness): Promise<SpokenReminder | null>;
  apply(reminder: SpokenReminder, action: SpokenReminderAction, actionId: string): Promise<{ applied: boolean; pending?: boolean }>;
}

const numbers: Readonly<Record<string, number>> = {
  um: 1, uma: 1, dois: 2, duas: 2, tres: 3, quatro: 4, cinco: 5, seis: 6, sete: 7, oito: 8, nove: 9,
  dez: 10, onze: 11, doze: 12, treze: 13, quatorze: 14, catorze: 14, quinze: 15, dezesseis: 16,
  dezessete: 17, dezoito: 18, dezenove: 19, vinte: 20, trinta: 30, quarenta: 40, cinquenta: 50, sessenta: 60,
};

export function spokenReminderAction(transcript: string): SpokenReminderAction | null {
  const text = transcript.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '')
    .trim().replace(/[.!?]+$/u, '').replace(/,?\s+por favor$/u, '').replace(/\s+/gu, ' ');
  if (/^(ok|okay|oquei|recebido|entendido|reconhecer(?: o lembrete)?|pode marcar como recebido)$/u.test(text)) {
    return { action: 'acknowledge' };
  }
  if (/^(?:(?:pode )?(?:adiar|adia)(?: o lembrete)?|me lembr[ea](?: de novo)? mais tarde)$/u.test(text)) {
    return { action: 'snooze', snoozeMinutes: 10 };
  }
  const match = /^(?:(?:pode )?(?:adiar|adia)(?: o lembrete)?|me lembr[ea](?: de novo)?)\s+(?:(?:por|daqui a|em|mais)\s+)?(?:(meia hora)|([0-9]{1,4}|[a-z]+)\s+(minutos?|horas?))$/u.exec(text);
  if (!match) return null;
  const amount = match[1] ? 30 : Number(match[2]) || numbers[match[2]];
  const minutes = amount * (match[3]?.startsWith('hora') ? 60 : 1);
  return Number.isInteger(minutes) && minutes >= 1 && minutes <= 1440
    ? { action: 'snooze', snoozeMinutes: minutes }
    : null;
}
