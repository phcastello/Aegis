// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Mirrors GET /api/nodes/settings/initiative: what the initiative has gone through and investigated. The reasons already come in plain Portuguese.
/** waiting: a notice was found and is held until the conversation ends, so it was not told yet. */
export interface InitiativeSubject { subject: string; question: string | null; date: string; told: boolean; why: string; next: string | null; waiting?: boolean }
export interface InitiativeStatus {
  recent: string[]; nextRunAt: string | null; covered: number; pool: number; problem: string | null; looks: string[] | null;
  passSince: string | null; late: boolean; boundDays: number; subjects: InitiativeSubject[] | null;
  /** Characters of memory the rotation must read, what it can read inside the bound, and whether the first is more than the second. */
  memoryChars?: number; readableChars?: number; tooBig?: boolean; longestWaitDays?: number | null;
}
/** state: "none" (never turned on) or the sentinel's own state; status is null until the first round. */
export interface InitiativeScreen { state: string; status: InitiativeStatus | null }

/** "2027-01-05" to "05/01/2027", with no time zone in the way. */
export function dayText(iso: string): string {
  const [year, month, day] = iso.slice(0, 10).split('-');
  return `${day}/${month}/${year}`;
}

const number = (value: number) => value.toLocaleString('pt-BR');

/** How much of the memory the present pass has gone through, and since when. */
export function coverageText(status: InitiativeStatus): string {
  if (status.pool <= 0) return 'Ainda não passei pelas suas memórias.';
  const since = status.passSince ? ` desde ${dayText(status.passSince)}` : '';
  if (status.covered >= status.pool) return `Passei por todas as ${number(status.pool)} memórias neste ciclo${since}.`;
  return `Já passei por ${number(status.covered)} de ${number(status.pool)} memórias${since}.`;
}

export function coveragePercent(status: InitiativeStatus): number {
  return status.pool > 0 ? Math.min(100, Math.round(status.covered / status.pool * 100)) : 0;
}

/** The limit for the next look, in the owner's zone. It is a limit, not a promised hour. */
export function nextLookText(status: InitiativeStatus): string {
  if (!status.nextRunAt) return 'Ainda não há uma próxima olhada marcada.';
  const when = new Date(status.nextRunAt).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', dateStyle: 'short', timeStyle: 'short' });
  return `Olho de novo quando houver novidade ou, no mais tardar, até ${when.replace(',', ' às')}.`;
}

/** Why the bound cannot be kept when the memory is bigger than the rotation can read in the time: the size, in thousands of characters. */
export function tooBigText(status: InitiativeStatus): string {
  const thousands = (value: number | undefined) => Math.round((value ?? 0) / 1000).toLocaleString('pt-BR');
  return `Suas memórias são grandes demais para eu passar por todas a cada ${status.boundDays} dias: elas somam cerca de ${thousands(status.memoryChars)} mil caracteres e eu leio, nesse prazo, no máximo cerca de ${thousands(status.readableChars)} mil. Por isso algumas esperam mais do que a meta.`;
}

/** The delay in plain words, with its cause when the server knows it (memory too big); otherwise the usual suspects. */
export function lateText(status: InitiativeStatus): string {
  const wait = status.longestWaitDays ? ` A que espera há mais tempo está há ${status.longestWaitDays} dias sem ser lida.` : '';
  const cause = status.tooBig ? tooBigText(status) : 'Pode ser falha, limite de gasto do dia ou o servidor parado.';
  return `Estou atrasada: a meta é passar por toda a memória a cada ${status.boundDays} dias e este ciclo não está nesse ritmo.${wait} ${cause}`;
}

export function subjectDetail(subject: InitiativeSubject): string {
  const parts = [dayText(subject.date), subject.told ? 'Avisei' : subject.waiting ? 'Aviso guardado' : 'Fiquei em silêncio', subject.why];
  return parts.join(' · ');
}
