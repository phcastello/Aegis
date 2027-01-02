// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// The "Adiar" menu of v0.11.0: minutes, or a moment of the day the owner speaks in ("hoje à noite" is 20:00, "amanhã" is 09:00).
export type SnoozeOption = { key: 'ten' | 'hour' | 'tonight' | 'tomorrow'; label: string; when: Date; minutes?: number };

export function snoozeOptions(now: Date): SnoozeOption[] {
  const at = (days: number, hour: number) => new Date(now.getFullYear(), now.getMonth(), now.getDate() + days, hour, 0, 0, 0);
  const options: SnoozeOption[] = [
    { key: 'ten', label: '10 min', when: new Date(now.getTime() + 10 * 60000), minutes: 10 },
    { key: 'hour', label: '1 hora', when: new Date(now.getTime() + 60 * 60000), minutes: 60 },
  ];
  if (now.getTime() < at(0, 20).getTime()) options.push({ key: 'tonight', label: 'Hoje à noite', when: at(0, 20) });
  options.push({ key: 'tomorrow', label: 'Amanhã', when: at(1, 9) });
  return options;
}
// What goes on the wire: minutes, or an absolute instant (the server ignores snoozeMinutes when it gets `until`).
export const snoozePayload = (option: { minutes?: number; when: Date }) => option.minutes ? { snoozeMinutes: option.minutes } : { until: option.when.toISOString() };

// "hoje, 20:09", "amanhã, 09:00" or the date: what the owner reads on each option.
export function whenLabel(when: Date, now: Date): string {
  const time = when.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
  const days = Math.round((new Date(when.getFullYear(), when.getMonth(), when.getDate()).getTime() - new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()) / 86400000);
  return days === 0 ? `hoje, ${time}` : days === 1 ? `amanhã, ${time}` : `${when.toLocaleDateString('pt-BR')}, ${time}`;
}

export function changeSummary(changed: number, unchanged: number): string {
  return [changed ? `${changed} ${changed === 1 ? 'mudou' : 'mudaram'}.` : '', unchanged ? `${unchanged} ${unchanged === 1 ? 'não mudou' : 'não mudaram'}.` : ''].filter(Boolean).join(' ');
}
