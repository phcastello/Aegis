// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import type { ReminderItem } from './domains.js';

// Ticks at the market are kept on the phone and sent later. They go by item text, never by position, so sending them twice or after
// the list changed elsewhere never conflicts: the server applies the same rules as applyShopping below.
export type ShoppingOp = { action: 'add' | 'remove' | 'tick' | 'untick' | 'clear_done'; item?: string };

export const normalize = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().split(/\s+/).filter(Boolean).join(' ');
function find(items: ReminderItem[], text: string, exactOnly: boolean) {
  const q = normalize(text); if (!q) return -1;
  const exact = items.findIndex(i => normalize(i.text) === q);
  if (exact >= 0 || exactOnly) return exact;
  const near = items.map((i, n) => normalize(i.text).includes(q) ? n : -1).filter(n => n >= 0);
  return near.length === 1 ? near[0]! : -1;
}

export function applyShopping(items: ReminderItem[], ops: ShoppingOp[]): ReminderItem[] {
  let list = items.map(i => ({ ...i }));
  for (const op of ops) {
    const at = op.item === undefined ? -1 : find(list, op.item, op.action === 'add');
    if (op.action === 'add' && op.item?.trim()) { if (at < 0) list.push({ number: 0, text: op.item.trim(), done: false }); else list[at]!.done = false; }
    else if (op.action === 'remove' && at >= 0) list.splice(at, 1);
    else if ((op.action === 'tick' || op.action === 'untick') && at >= 0) list[at]!.done = op.action === 'tick';
    else if (op.action === 'clear_done') list = list.filter(i => !i.done);
  }
  return [...list.filter(i => !i.done), ...list.filter(i => i.done)].map((i, n) => ({ ...i, number: n + 1 }));
}

const KEY = 'aegis.shopping.pending';
export function loadQueue(storage: Pick<Storage, 'getItem'> = localStorage): ShoppingOp[] {
  try { const v = JSON.parse(storage.getItem(KEY) ?? '[]'); return Array.isArray(v) ? v.filter(o => o && typeof o.action === 'string') : []; } catch { return []; }
}
export function saveQueue(ops: ShoppingOp[], storage: Pick<Storage, 'setItem' | 'removeItem'> = localStorage) {
  if (ops.length) storage.setItem(KEY, JSON.stringify(ops)); else storage.removeItem(KEY);
}

// The last list the server sent, kept so the screen opens at the market without a connection. The server's list replaces it whenever it arrives.
const LIST_KEY = 'aegis.shopping.list';
export function loadList(storage: Pick<Storage, 'getItem'> = localStorage): ReminderItem[] {
  try { const v = JSON.parse(storage.getItem(LIST_KEY) ?? '[]'); return Array.isArray(v) ? v.filter(i => i && typeof i.text === 'string' && typeof i.done === 'boolean') : []; } catch { return []; }
}
export function saveList(items: ReminderItem[], storage: Pick<Storage, 'setItem' | 'removeItem'> = localStorage) {
  if (items.length) storage.setItem(LIST_KEY, JSON.stringify(items)); else storage.removeItem(LIST_KEY);
}

// Sends the queue in order; what was not sent stays. The send must throw only when the op could not be delivered (no connection, or this device
// not allowed): that keeps everything. An answer, including a refusal by the server ({ refused: true }), takes the op out so it never blocks the rest.
export async function flushQueue(ops: ShoppingOp[], send: (op: ShoppingOp) => Promise<unknown>): Promise<ShoppingOp[]> {
  const left = [...ops];
  while (left.length) {
    try { await send(left[0]!); } catch { return left; }
    left.shift();
  }
  return left;
}
