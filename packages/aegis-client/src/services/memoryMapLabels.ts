// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import type { MemoryMapFact, MemoryMapLink } from '../types/memoryMap';

// Generic predicates only. Anything else is shown as the text of its supporting fact.
const RELATION_WORDS: Record<string, { from: string; to: string }> = {
  'friend of': { from: 'é amigo de', to: 'é amigo de' },
  owns: { from: 'tem', to: 'pertence a' },
  'lives in': { from: 'mora em', to: 'tem morador' },
  'works at': { from: 'trabalha em', to: 'tem funcionário' },
  'part of': { from: 'faz parte de', to: 'tem parte' },
  'member of': { from: 'é membro de', to: 'tem membro' },
  uses: { from: 'usa', to: 'é usado por' },
  likes: { from: 'gosta de', to: 'é gostado por' },
  prefers: { from: 'prefere', to: 'é preferido por' },
  develops: { from: 'desenvolve', to: 'é desenvolvido por' },
  dating: { from: 'namora', to: 'namora' },
  'married to': { from: 'é casado com', to: 'é casado com' },
  'parent of': { from: 'é pai ou mãe de', to: 'tem como pai ou mãe' },
  'sibling of': { from: 'é irmão de', to: 'é irmão de' },
  knows: { from: 'conhece', to: 'é conhecido por' },
  'located in': { from: 'fica em', to: 'tem' },
  'has component': { from: 'tem componente', to: 'é componente de' },
  'studies at': { from: 'estuda em', to: 'tem aluno' }
};

// Keys: the predicate in words, lower case, '_' and '-' turned into spaces.
export function predicateKey(label: string): string {
  return label.replace(/[_-]+/g, ' ').replace(/\s+/g, ' ').trim().toLowerCase();
}

const CODE_LIKE = /^[A-Z0-9_]+$/;

export function shortenText(text: string, max = 48): string {
  const clean = text.replace(/\s+/g, ' ').trim();
  const chars = Array.from(clean);
  return chars.length <= max ? clean : `${chars.slice(0, max - 1).join('').trimEnd()}…`;
}

type LinkLike = Pick<MemoryMapLink, 'label' | 'facts' | 'from'>;

// Sentence fragment between two names, seen from the side of `fromId`.
export function relationPhrase(link: LinkLike, factTextById: ReadonlyMap<string, string>, fromId: string): string {
  const words = RELATION_WORDS[predicateKey(link.label)];
  if (words) return link.from === fromId ? words.from : words.to;
  const fact = link.facts.map(id => factTextById.get(id)).find(text => text);
  if (fact) return shortenText(fact, 48);
  return 'está ligado a';
}

// Used for chips and the list: never a raw code such as FRIEND_OF.
export function linkChipText(link: LinkLike, factTextById: ReadonlyMap<string, string>, fromId: string): string {
  const phrase = relationPhrase(link, factTextById, fromId);
  return CODE_LIKE.test(phrase) ? 'ligado a' : phrase;
}

const KIND_NAMES: Record<string, { one: string; many: string; hue: string; icon: string }> = {
  pessoa: { one: 'Pessoa', many: 'Pessoas', hue: '#b9a8ff', icon: 'M12 12a3.8 3.8 0 1 0 0-7.6 3.8 3.8 0 0 0 0 7.6ZM4.6 20c.5-3.5 3.4-5.4 7.4-5.4s6.9 1.9 7.4 5.4' },
  animal: { one: 'Animal', many: 'Animais', hue: '#ff9f8c', icon: 'M12 20c-2.7 0-4.6-1.3-4.6-3.2 0-2 2.1-3.9 4.6-3.9s4.6 1.9 4.6 3.9c0 1.9-1.9 3.2-4.6 3.2ZM5.8 11.2a1.4 1.4 0 1 0 .01 0ZM9.6 7.4a1.4 1.4 0 1 0 .01 0ZM14.4 7.4a1.4 1.4 0 1 0 .01 0ZM18.2 11.2a1.4 1.4 0 1 0 .01 0Z' },
  projeto: { one: 'Projeto', many: 'Projetos', hue: '#8fd0ff', icon: 'M12 3.5 3.5 8 12 12.5 20.5 8 12 3.5ZM3.5 12 12 16.5 20.5 12M3.5 16 12 20.5 20.5 16' },
  lugar: { one: 'Lugar', many: 'Lugares', hue: '#7fe3b6', icon: 'M12 21s6.5-5.6 6.5-10.8a6.5 6.5 0 0 0-13 0C5.5 15.4 12 21 12 21ZM12 12.8a2.6 2.6 0 1 0 0-5.2 2.6 2.6 0 0 0 0 5.2Z' },
  coisa: { one: 'Coisa', many: 'Coisas', hue: '#d6e0f5', icon: 'M12 3 4.5 7.3v9.4L12 21l7.5-4.3V7.3L12 3ZM4.5 7.3 12 11.6l7.5-4.3M12 11.6V21' },
  evento: { one: 'Evento', many: 'Eventos', hue: '#ffd27a', icon: 'M12 3.5v4M12 16.5v4M3.5 12h4M16.5 12h4M6 6l2.6 2.6M15.4 15.4 18 18M18 6l-2.6 2.6M8.6 15.4 6 18' }
};

const NEUTRAL = { hue: '#c9d2e6', icon: 'M12 12m-6 0a6 6 0 1 0 12 0a6 6 0 1 0-12 0' };

export function normalizeKind(kind: string | null): string | null {
  const key = kind?.trim().toLowerCase() ?? '';
  return key && key in KIND_NAMES ? key : null;
}

export function kindName(kind: string | null, plural = false): string | null {
  const key = normalizeKind(kind);
  return key ? KIND_NAMES[key][plural ? 'many' : 'one'] : null;
}

export function kindLook(kind: string | null): { hue: string; icon: string; known: boolean } {
  const key = normalizeKind(kind);
  return key ? { hue: KIND_NAMES[key].hue, icon: KIND_NAMES[key].icon, known: true } : { ...NEUTRAL, known: false };
}

// Search: case and accent insensitive.
export function foldText(value: string): string {
  return value.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
}

// Mentions and unlinked facts are shown as they are; only the words of the fact count here.
export function factLine(fact: MemoryMapFact): string {
  return fact.text.replace(/\s+/g, ' ').trim();
}
