// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Markup of the sheet, the list and the search results, as in the approved prototype. Every text from the server goes through esc().
export const esc = (s: string): string => String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c] as string));
export const icon = (path: string): string => `<svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="${esc(path)}"/></svg>`;
const CLOSE = '<svg class="ic" viewBox="0 0 24 24"><path d="m6 6 12 12M18 6 6 18"/></svg>';
const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

// who: when it was told; happened: when it took place; ended: when it stopped being true (the fact is then marked as past)
export interface FactLine { t: string; who: string; u: boolean; happened?: string | null; ended?: string | null }
export interface SheetData {
  name: string; tag: string; glyph: string; facts: number; links: number; monthNote: string;
  years: Array<{ year: number; items: FactLine[] }>;
  rels: Array<{ id: string; name: string; kc: string; glyph: string; sentence: string; tag: string; soft: boolean; ended: boolean }>;
  mentions: FactLine[];
  also: Array<{ key: string; label: string }>;    // the other groups of the star
  totalNote: string;                               // facts or links the map did not bring yet, "" when it has all
  canLoad: boolean;                                // the rest can be asked of the server
}

const factLi = (f: FactLine) => `<li class="fact${f.u ? ' soft' : ''}${f.ended ? ' past' : ''}"><p>${esc(f.t)}</p>${f.happened ? `<small class="when">Aconteceu: ${esc(f.happened)}</small>` : ''}<small>${esc(f.who)}${f.u ? ' · <span class="soft">ainda sem confirmação</span>' : ''}</small>${f.ended ? `<small class="over">${esc(f.ended[0].toUpperCase() + f.ended.slice(1))}</small>` : ''}</li>`;

export function sheetHeadHtml(d: SheetData): string {
  return `<div class="shead"><span class="sglyph">${icon(d.glyph)}</span><div class="tx"><p class="kind">${esc(d.tag)}</p><h2 id="shName">${esc(d.name)}</h2><p class="meta">${plural(d.facts, 'fato', 'fatos')} · ${plural(d.links, 'ligação', 'ligações')}${esc(d.monthNote)}</p></div><button class="xb" type="button" data-act="close" aria-label="Fechar detalhes">${CLOSE}</button></div>`;
}

export function sheetBodyHtml(d: SheetData): string {
  const facts = d.years.map(y => `<h3>${y.year} <b>${y.items.length}</b></h3><ul>${y.items.map(factLi).join('')}</ul>`).join('');
  const rels = d.rels.map(r => `<li><button class="rel" type="button" data-id="${esc(r.id)}" style="--kc:${esc(r.kc)}"><span class="kdot">${icon(r.glyph)}</span><span class="rl"><strong>${esc(r.name)}</strong><span class="rs">${esc(r.sentence)}</span></span>${r.tag ? `<span class="tag${r.soft ? ' soft' : ''}${r.ended ? ' ended' : ''}">${esc(r.tag)}</span>` : ''}</button></li>`).join('');
  const mentions = d.mentions.length ? `<h3>Também citam ${esc(d.name)} <b>${d.mentions.length}</b></h3><ul>${d.mentions.map(factLi).join('')}</ul>` : '';
  const also = d.also.length ? `<nav class="also" aria-label="Outros grupos desta estrela"><span>Também em</span>${d.also.map(g => `<button type="button" class="chip" data-group="${esc(g.key)}">${esc(g.label)}</button>`).join('')}</nav>` : '';
  return also + (d.totalNote ? `<p class="meta2" data-more="1">${esc(d.totalNote)}${d.canLoad ? ' <button type="button" class="loadmore" data-act="load">Carregar o resto</button>' : ''}</p>` : '') + (facts || '<p class="meta2">Ainda não há fatos registrados neste período.</p>') +
    `<h3>Ligações <b>${d.rels.length}</b></h3>` + (rels ? `<ul>${rels}</ul>` : '<p class="meta2">Nenhuma ligação neste período.</p>') + mentions;
}

export interface ListData {
  sub: string;
  sections: Array<{ id?: string; title: string; items: Array<{ id: string; name: string; kc: string; glyph: string; meta: string; group: string }> }>;
  unlinked: FactLine[];
}
export function listHtml(d: ListData): string {
  const sections = d.sections.map(s => `<h3${s.id ? ` id="${esc(s.id)}"` : ''}>${esc(s.title)}${s.id ? ` <b>${s.items.length}</b>` : ''}</h3><ul>${s.items.map(n => `<li><button type="button" data-id="${esc(n.id)}" style="--kc:${esc(n.kc)}"><span class="kdot">${icon(n.glyph)}</span><span class="li-name">${esc(n.name)}</span><span class="li-meta">${esc(n.meta)}${n.group ? `<br>${esc(n.group)}` : ''}</span></button></li>`).join('')}</ul>`).join('');
  const dust = d.unlinked.length ? `<h3 id="listUnlinked">Sem ligação <b>${d.unlinked.length}</b></h3><ul>${d.unlinked.map(f => `<li class="fact plain"><p>${esc(f.t)}</p><small>${esc(f.who)}</small></li>`).join('')}</ul>` : '';
  return sections + dust;
}

// group: the key of a group, when the hit is a group and not a star (id is then empty)
export interface ResultItem { id: string; name: string; kc: string; glyph: string; meta: string; group?: string }
export function resultsHtml(hits: ResultItem[], pastNote: boolean): string {
  if (!hits.length) return `<div class="none"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" aria-hidden="true"><circle cx="6" cy="16" r="1.4"/><circle cx="12" cy="7" r="1.4"/><circle cx="18" cy="14" r="1.4"/><path d="M6 16 12 7l6 7" stroke-dasharray="1.5 3"/></svg><b>Nenhuma estrela com esse nome</b><small>Tente outro pedaço do nome${pastNote ? ' ou mude o mês na linha do tempo' : ''}.</small></div>`;
  return hits.map((h, i) => `<button type="button" role="option" aria-selected="${i ? 'false' : 'true'}" ${h.group ? `data-group="${esc(h.group)}"` : `data-id="${esc(h.id)}"`} class="${i ? '' : 'sel'}" style="--kc:${esc(h.kc)}"><span class="kdot">${icon(h.glyph)}</span><span class="rname">${esc(h.name)}</span><span class="rmeta">${esc(h.meta)}</span></button>`).join('');
}
