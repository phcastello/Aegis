// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Mirrors GET /api/nodes/trips ("Viagem"). The last answer is kept on the device so that times, codes and addresses open without a connection.
export interface TripItem {
  itemId: string; trip: string; kind: 'flight' | 'ground' | 'lodging' | 'other'; title: string; place: string | null; code: string | null; details: string | null;
  start: string | null; startZone: string | null; end: string | null; endZone: string | null; cancelled: boolean; check: string | null; origin: string; link: string | null;
}
export interface TripAnswer { generatedAt: string; trip: { items: TripItem[]; hasMore: boolean; missing: string[] } }
export interface TripCopy { nodeId: string; savedAt: string; answer: TripAnswer }

export const TRIP_COPY_KEY = 'aegis.trips.v1';
const kinds = ['flight', 'ground', 'lodging', 'other'];
const text = (value: unknown, max: number) => typeof value === 'string' && value.length <= max;
const maybe = (value: unknown, max: number) => value === null || value === undefined || text(value, max);
const moment = (value: unknown) => value === null || value === undefined || (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2})?$/.test(value));
const orNull = (value: unknown) => (typeof value === 'string' ? value : null);

function item(value: unknown): TripItem | null {
  const v = value as Record<string, unknown> | null;
  if (!v || typeof v !== 'object' || !text(v.itemId, 64) || !text(v.trip, 80) || !kinds.includes(v.kind as string) || !text(v.title, 120)
    || !maybe(v.place, 300) || !maybe(v.code, 40) || !maybe(v.details, 300) || !moment(v.start) || !moment(v.end)
    || !maybe(v.startZone, 64) || !maybe(v.endZone, 64) || !maybe(v.check, 200) || !text(v.origin, 400) || !maybe(v.link, 600)) return null;
  return { itemId: v.itemId as string, trip: v.trip as string, kind: v.kind as TripItem['kind'], title: v.title as string, place: orNull(v.place), code: orNull(v.code), details: orNull(v.details),
    start: orNull(v.start), startZone: orNull(v.startZone), end: orNull(v.end), endZone: orNull(v.endZone), cancelled: v.cancelled === true, check: orNull(v.check), origin: v.origin as string,
    link: typeof v.link === 'string' && v.link.startsWith('https://') ? v.link : null };
}

// Anything that is not exactly the shape above is dropped, so a damaged or hand-edited copy never reaches the screen.
export function parseTripAnswer(value: unknown): TripAnswer | null {
  const v = value as { generatedAt?: unknown; trip?: { items?: unknown; hasMore?: unknown; missing?: unknown } } | null;
  if (!v || typeof v !== 'object' || typeof v.generatedAt !== 'string' || Number.isNaN(Date.parse(v.generatedAt)) || !v.trip || !Array.isArray(v.trip.items) || v.trip.items.length > 100) return null;
  const items = v.trip.items.map(item);
  const missing = Array.isArray(v.trip.missing) ? v.trip.missing : [];
  if (items.some(entry => entry === null) || missing.length > 100 || missing.some(entry => !text(entry, 300))) return null;
  return { generatedAt: v.generatedAt, trip: { items: items as TripItem[], hasMore: v.trip.hasMore === true, missing: missing as string[] } };
}

// `nodeId` null reads whatever copy is there (the identity is still being checked); the caller drops it if the device turns out to be another one.
export function loadTripCopy(nodeId: string | null, storage: Pick<Storage, 'getItem' | 'removeItem'> = localStorage): TripCopy | null {
  try {
    const raw = storage.getItem(TRIP_COPY_KEY);
    if (!raw) return null;
    const value = JSON.parse(raw) as { nodeId?: unknown; savedAt?: unknown; answer?: unknown };
    const answer = parseTripAnswer(value.answer);
    if (typeof value.nodeId === 'string' && (nodeId === null || value.nodeId === nodeId) && answer && typeof value.savedAt === 'string' && !Number.isNaN(Date.parse(value.savedAt))) return { nodeId: value.nodeId, savedAt: value.savedAt, answer };
    if (nodeId !== null || !answer) storage.removeItem(TRIP_COPY_KEY); // another device, or a damaged copy
  } catch { try { storage.removeItem(TRIP_COPY_KEY); } catch { /* storage unavailable */ } }
  return null;
}
export function saveTripCopy(nodeId: string, answer: TripAnswer, now = new Date(), storage: Pick<Storage, 'setItem'> = localStorage) {
  try { storage.setItem(TRIP_COPY_KEY, JSON.stringify({ nodeId, savedAt: now.toISOString(), answer })); } catch { /* the screen still works online */ }
}
export function clearTripCopy(storage: Pick<Storage, 'removeItem'> = localStorage) { try { storage.removeItem(TRIP_COPY_KEY); } catch { /* nothing to clear */ } }

// Fetches the answer and keeps it. Returns null when the server cannot be reached or answers something unexpected: the caller keeps the old copy.
export async function refreshTripCopy(nodeId: string, fetchAnswer: () => Promise<unknown>, now = new Date()): Promise<TripCopy | null> {
  try {
    const answer = parseTripAnswer(await fetchAnswer());
    if (!answer) return null;
    saveTripCopy(nodeId, answer, now);
    return { nodeId, savedAt: now.toISOString(), answer };
  } catch { return null; }
}

// ---- display ----
const months = ['janeiro', 'fevereiro', 'março', 'abril', 'maio', 'junho', 'julho', 'agosto', 'setembro', 'outubro', 'novembro', 'dezembro'];
const weekdays = ['domingo', 'segunda-feira', 'terça-feira', 'quarta-feira', 'quinta-feira', 'sexta-feira', 'sábado'];
export function dayLabel(local: string): string {
  const [y, m, d] = local.slice(0, 10).split('-').map(Number);
  return `${weekdays[new Date(Date.UTC(y, m - 1, d)).getUTCDay()]}, ${d} de ${months[m - 1]}`;
}
export function hourLabel(local: string | null): string | null {
  if (!local || local.length < 16) return null;
  const h = Number(local.slice(11, 13)); const min = local.slice(14, 16);
  return min === '00' ? `${h}h` : `${h}h${min}`;
}
function offsetMinutes(at: number, zone: string): number {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-US', { timeZone: zone, hourCycle: 'h23', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' })
    .formatToParts(new Date(at)).map(part => [part.type, part.value]));
  return (Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute, +p.second) - Math.floor(at / 1000) * 1000) / 60000;
}
// The instant of a wall-clock time in a zone (the time of a gap or a repeat is resolved like the server does: the first one).
export function instantOf(local: string, zone: string): number | null {
  try {
    const [date, time] = local.split('T'); const [y, m, d] = date.split('-').map(Number); const [h, min] = time.split(':').map(Number);
    const wall = Date.UTC(y, m - 1, d, h, min);
    const first = wall - offsetMinutes(wall, zone) * 60000;
    return wall - offsetMinutes(first, zone) * 60000;
  } catch { return null; }
}
// "18h30 no seu aparelho" only when the hour there is not the hour written for the place. Empty when the zones agree or anything is unknown.
export function deviceHour(local: string | null, zone: string | null, deviceZone: string): string | null {
  if (!local || local.length < 16 || !zone || zone === deviceZone) return null;
  const at = instantOf(local, zone); if (at === null) return null;
  try {
    const p = Object.fromEntries(new Intl.DateTimeFormat('en-GB', { timeZone: deviceZone, hourCycle: 'h23', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
      .formatToParts(new Date(at)).map(part => [part.type, part.value]));
    const there = `${p.year}-${p.month}-${p.day}T${p.hour}:${p.minute}`;
    if (there === local) return null;
    return there.slice(0, 10) === local.slice(0, 10) ? `${hourLabel(there)} no seu aparelho` : `${hourLabel(there)} de ${+p.day}/${p.month} no seu aparelho`;
  } catch { return null; }
}
export function zoneName(zone: string | null): string | null { return zone ? zone.split('/').pop()!.replace(/_/g, ' ') : null; }
export function savedLabel(iso: string): string {
  const d = new Date(iso); const two = (n: number) => String(n).padStart(2, '0');
  return `${two(d.getDate())}/${two(d.getMonth() + 1)}, ${two(d.getHours())}:${two(d.getMinutes())}`;
}
export const kindLabels: Record<TripItem['kind'], string> = { flight: 'Voo', ground: 'Ônibus ou trem', lodging: 'Hospedagem', other: 'Reserva' };
// Items of one day, in order; an item without a date goes last.
export function groupByDay(items: TripItem[]): { day: string | null; items: TripItem[] }[] {
  const sorted = [...items].sort((a, b) => ((a.start ?? '~') < (b.start ?? '~') ? -1 : (a.start ?? '~') > (b.start ?? '~') ? 1 : 0));
  const groups: { day: string | null; items: TripItem[] }[] = [];
  for (const entry of sorted) {
    const day = entry.start ? entry.start.slice(0, 10) : null;
    const last = groups[groups.length - 1];
    if (last && last.day === day) last.items.push(entry); else groups.push({ day, items: [entry] });
  }
  return groups;
}
