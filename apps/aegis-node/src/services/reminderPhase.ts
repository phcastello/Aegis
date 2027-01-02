// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import type { Reminder } from './domains.js';

// The server names the phase of every row (v0.11.0). The fallback reads the old fields, so a row from an older server still sorts into a section.
export type ReminderPhase = 'scheduled' | 'rang' | 'seen' | 'untimed' | 'waiting' | 'failed' | 'paused' | 'done' | 'expired' | 'cancelled' | 'acknowledged';
export const openPhases: ReminderPhase[] = ['rang', 'seen', 'failed', 'waiting', 'untimed'];
const known: ReminderPhase[] = [...openPhases, 'scheduled', 'paused', 'done', 'expired', 'cancelled', 'acknowledged'];

export function phaseOf(item: Pick<Reminder, 'phase' | 'status' | 'acknowledgedAt' | 'triggeredAt'>): ReminderPhase {
  if (item.phase && (known as string[]).includes(item.phase)) return item.phase as ReminderPhase;
  const status = item.status.toLowerCase();
  if (status === 'cancelled' || status === 'skipped') return 'cancelled';
  if (item.acknowledgedAt) return 'acknowledged';
  if (status === 'paused') return 'paused';
  if (status === 'failed') return 'failed';
  return item.triggeredAt ? 'rang' : 'scheduled';
}
// Open means the task still has to be done: it is what the "Em aberto" and "Agendados" sections show.
export const isOpenPhase = (phase: ReminderPhase) => openPhases.includes(phase) || phase === 'scheduled' || phase === 'paused';

export const phaseLabels: Record<ReminderPhase, string> = {
  scheduled: 'Agendado', rang: 'Tocou', seen: 'Vista', untimed: 'Sem horário', waiting: 'Esperando', failed: 'Não chegou', paused: 'Pausado',
  done: 'Feita', expired: 'Sem resposta', cancelled: 'Cancelado', acknowledged: 'Reconhecido',
};

export type ReminderSection = { key: 'open' | 'scheduled' | 'history'; title: string; items: Reminder[] };
// The server already orders the rows; the sections only group them, and the history shows only when asked.
export function reminderSections(items: Reminder[], showHistory: boolean): ReminderSection[] {
  const sections: ReminderSection[] = [
    { key: 'open', title: 'Em aberto', items: items.filter(item => openPhases.includes(phaseOf(item))) },
    { key: 'scheduled', title: 'Agendados', items: items.filter(item => ['scheduled', 'paused'].includes(phaseOf(item))) },
    { key: 'history', title: 'Histórico', items: showHistory ? items.filter(item => !isOpenPhase(phaseOf(item))) : [] },
  ];
  return sections.filter(section => section.items.length);
}
