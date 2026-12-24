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

// What the map prints for a link, read from `from` to `to`: the word of the table, else the supporting fact, else a neutral phrase.
export function relationInfo(link: LinkLike, factTextById: ReadonlyMap<string, string>): { phrase: string; sentence: string | null } {
  const words = RELATION_WORDS[predicateKey(link.label)];
  if (words) return { phrase: words.from, sentence: null };
  const fact = link.facts.map(id => factTextById.get(id)).find(text => text);
  if (fact) return { phrase: shortenText(fact, 48), sentence: fact.replace(/\s+/g, ' ').trim() };
  // a label written as plain lower case words ("planeja expandir"), not as a code, reads as it is
  if (/^[^\s_\d]+( [^\s_\d]+)*$/.test(link.label.trim()) && link.label === link.label.toLowerCase() && link.label.length > 2) return { phrase: shortenText(link.label, 48), sentence: null };
  return { phrase: 'ligado a', sentence: null };
}

// Used for chips and the list: never a raw code such as FRIEND_OF.
export function linkChipText(link: LinkLike, factTextById: ReadonlyMap<string, string>, fromId: string): string {
  const phrase = relationPhrase(link, factTextById, fromId);
  return CODE_LIKE.test(phrase) ? 'ligado a' : phrase;
}

// Looks of the map. The server stores English upper case kinds (PERSON, PET, SOFTWARE...); the prototype's own words work too.
export type KindKey = 'pessoa' | 'animal' | 'projeto' | 'lugar' | 'coisa' | 'jogo' | 'evento' | 'organizacao';
export type Family = 'people' | 'places' | 'things' | 'events';

export const KIND_LOOKS: Record<KindKey, { one: string; many: string; hue: string; icon: string; family: Family }> = {
  pessoa: { one: 'Pessoa', many: 'Pessoas', hue: '#b9a8ff', family: 'people', icon: 'M12 12a3.8 3.8 0 1 0 0-7.6 3.8 3.8 0 0 0 0 7.6ZM4.6 20c.5-3.5 3.4-5.4 7.4-5.4s6.9 1.9 7.4 5.4' },
  animal: { one: 'Animal', many: 'Animais', hue: '#ff9f8c', family: 'people', icon: 'M12 20c-2.7 0-4.6-1.3-4.6-3.2 0-2 2.1-3.9 4.6-3.9s4.6 1.9 4.6 3.9c0 1.9-1.9 3.2-4.6 3.2ZM5.8 11.2a1.4 1.4 0 1 0 .01 0ZM9.6 7.4a1.4 1.4 0 1 0 .01 0ZM14.4 7.4a1.4 1.4 0 1 0 .01 0ZM18.2 11.2a1.4 1.4 0 1 0 .01 0Z' },
  projeto: { one: 'Projeto', many: 'Projetos', hue: '#8fd0ff', family: 'things', icon: 'M12 3.5 3.5 8 12 12.5 20.5 8 12 3.5ZM3.5 12 12 16.5 20.5 12M3.5 16 12 20.5 20.5 16' },
  lugar: { one: 'Lugar', many: 'Lugares', hue: '#7fe3b6', family: 'places', icon: 'M12 21s6.5-5.6 6.5-10.8a6.5 6.5 0 0 0-13 0C5.5 15.4 12 21 12 21ZM12 12.8a2.6 2.6 0 1 0 0-5.2 2.6 2.6 0 0 0 0 5.2Z' },
  coisa: { one: 'Coisa', many: 'Coisas', hue: '#d6e0f5', family: 'things', icon: 'M12 3 4.5 7.3v9.4L12 21l7.5-4.3V7.3L12 3ZM4.5 7.3 12 11.6l7.5-4.3M12 11.6V21' },
  jogo: { one: 'Jogo', many: 'Jogos', hue: '#a9e27a', family: 'things', icon: 'M7.5 8h9a4.5 4.5 0 0 1 4.4 5.4l-.6 2.8a2.3 2.3 0 0 1-4 1L14.5 15h-5l-1.8 2.2a2.3 2.3 0 0 1-4-1l-.6-2.8A4.5 4.5 0 0 1 7.5 8ZM8.5 10.2v3M7 11.7h3M15.5 11.7h.01M17.5 11.7h.01' },
  evento: { one: 'Evento', many: 'Eventos', hue: '#ffd27a', family: 'events', icon: 'M12 3.5v4M12 16.5v4M3.5 12h4M16.5 12h4M6 6l2.6 2.6M15.4 15.4 18 18M18 6l-2.6 2.6M8.6 15.4 6 18' },
  organizacao: { one: 'Organização', many: 'Organizações', hue: '#f0a6d2', family: 'things', icon: 'M4.5 20V9.5L12 5l7.5 4.5V20M9 20v-5h6v5M4.5 20h15' }
};
export const OWNER_LOOK = { hue: '#ffefcf', icon: 'M12 15.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7ZM12 3v2.2M12 18.8V21M3 12h2.2M18.8 12H21M5.6 5.6l1.5 1.5M16.9 16.9l1.5 1.5M18.4 5.6l-1.5 1.5M7.1 16.9l-1.5 1.5' };
// Unknown kinds stay quiet but still shine: silver, with a four point spark.
export const NEUTRAL_LOOK = { hue: '#d6e0f5', icon: 'M12 3.5l1.9 6.6 6.6 1.9-6.6 1.9-1.9 6.6-1.9-6.6-6.6-1.9 6.6-1.9Z' };

export const FAMILY_CAPTION: Record<Family, string> = { people: 'Pessoas', places: 'Lugares', things: 'Coisas e projetos', events: 'Eventos' };
export const FAMILY_ORDER: Family[] = ['people', 'places', 'things', 'events'];

// Words the server or the owner may use for each look; compared in lower case, letters only.
const KIND_WORDS: Record<KindKey, string[]> = {
  pessoa: ['pessoa', 'person', 'people', 'human', 'man', 'woman', 'child', 'user', 'contact', 'friend', 'family', 'relative', 'colleague', 'voce', 'pessoas'],
  animal: ['animal', 'pet', 'dog', 'cat', 'bird', 'horse', 'fish', 'creature', 'animais'],
  projeto: ['projeto', 'project', 'task', 'goal', 'plan', 'idea', 'repository', 'repo', 'course', 'study', 'projetos'],
  lugar: ['lugar', 'place', 'location', 'city', 'town', 'country', 'region', 'state', 'address', 'venue', 'home', 'house', 'building', 'street', 'store', 'shop', 'restaurant', 'park', 'school', 'office', 'geo', 'gpe', 'loc', 'fac', 'lugares'],
  coisa: ['coisa', 'thing', 'object', 'item', 'device', 'software', 'app', 'application', 'service', 'tool', 'product', 'vehicle', 'car', 'book', 'document', 'file', 'account', 'food', 'drink', 'medication', 'medicine', 'brand', 'website', 'concept', 'topic', 'skill', 'hobby', 'music', 'movie', 'song', 'artwork', 'media', 'work', 'misc', 'coisas', 'objeto', 'objetos'],
  jogo: ['jogo', 'game', 'jogos', 'games', 'videogame', 'videogames'],
  evento: ['evento', 'event', 'meeting', 'trip', 'travel', 'party', 'appointment', 'holiday', 'birthday', 'occasion', 'celebration', 'eventos'],
  organizacao: ['organizacao', 'organization', 'organisation', 'org', 'company', 'team', 'group', 'club', 'band', 'institution', 'business', 'employer', 'community', 'corporation', 'agency', 'union', 'organizacoes']
};
const KIND_LOOKUP = new Map<string, KindKey>();
for (const key of Object.keys(KIND_WORDS) as KindKey[]) for (const word of KIND_WORDS[key]) KIND_LOOKUP.set(word, key);

export function normalizeKind(kind: string | null): KindKey | null {
  const key = (kind ?? '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z]/g, '');
  return KIND_LOOKUP.get(key) ?? null;
}

export function kindName(kind: string | null, plural = false): string | null {
  const key = normalizeKind(kind);
  return key ? KIND_LOOKS[key][plural ? 'many' : 'one'] : null;
}

export function kindLook(kind: string | null): { hue: string; icon: string; known: boolean } {
  const key = normalizeKind(kind);
  return key ? { hue: KIND_LOOKS[key].hue, icon: KIND_LOOKS[key].icon, known: true } : { ...NEUTRAL_LOOK, known: false };
}

export function kindFamily(kind: string | null): Family {
  const key = normalizeKind(kind);
  return key ? KIND_LOOKS[key].family : 'things';
}

// Search: case and accent insensitive.
export function foldText(value: string): string {
  return value.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
}

// Mentions and unlinked facts are shown as they are; only the words of the fact count here.
export function factLine(fact: MemoryMapFact): string {
  return fact.text.replace(/\s+/g, ' ').trim();
}
