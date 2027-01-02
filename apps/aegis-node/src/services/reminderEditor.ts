// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import type { DeliveryPolicy, RecurrenceRule } from './domains.js';

export interface ReminderEditorFields {
  kind: 'one' | 'series' | 'geographic'; text: string; due: string; timezone: string; policy: DeliveryPolicy; urgent: boolean; items: string;
  rule: RecurrenceRule; ending: 'never' | 'date' | 'count'; untilDate: string; count: number;
  placeIds: string[]; observer: string; transition: 'enter' | 'exit'; repeat: boolean; starts: string; ends: string; delayMinutes?: number; notBefore?: string;
}

// One item per line, blanks dropped; the server keeps the same limits (20 items of 80 characters).
export function itemLines(text: string): string[] { return (text ?? '').split('\n').map(line => line.trim()).filter(Boolean); }
export function itemsError(lines: string[]): string | null { return lines.length > 20 || lines.some(line => line.length > 80) ? 'Use até 20 itens, de até 80 caracteres cada.' : null; }

// Compare the fields that the current form will save. Hidden defaults and the
// order of a place selection do not create a false unsaved-change warning.
export function reminderEditorSnapshot(fields: ReminderEditorFields): string {
  const common = { kind: fields.kind, text: fields.text, timezone: fields.timezone };
  if (fields.kind === 'one') return JSON.stringify({ ...common, due: fields.due, policy: fields.policy, urgent: fields.urgent, items: itemLines(fields.items) });
  if (fields.kind === 'geographic') return JSON.stringify({ ...common, placeIds: [...fields.placeIds].sort(), observer: fields.observer, transition: fields.transition, repeat: fields.repeat, starts: fields.starts, ends: fields.ends, delayMinutes: fields.delayMinutes ?? 0, notBefore: fields.notBefore ?? '', urgent: fields.urgent, items: itemLines(fields.items) });
  const { frequency, interval, localTime, startDate, weekdays, monthDay, lastDay, month, moreTimes } = fields.rule;
  return JSON.stringify({ ...common, policy: fields.policy, urgent: fields.urgent, items: itemLines(fields.items), rule: { frequency, interval, localTime, startDate, moreTimes: [...(moreTimes ?? [])].filter(Boolean).sort(),
    ...(frequency === 'weekly' ? { weekdays: [...(weekdays ?? [])].sort() } : {}),
    ...(frequency === 'yearly' ? { month, monthDay } : {}),
    ...(frequency === 'monthly' ? lastDay ? { lastDay: true } : { monthDay } : {}),
    ...(fields.ending === 'date' ? { untilDate: fields.untilDate } : fields.ending === 'count' ? { count: fields.count } : {}),
  } });
}
