<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue';
import { getMemoryMap } from '../services/memoryMapApi';
import { buildMapModel, factsAt, linkEnded, linkVisible, monthOf, searchStars, starVisible, type MapModel, type MapStar } from '../services/memoryMapModel';
import { layoutMap, type MapLayout } from '../services/memoryMapLayout';
import { MemoryMapEngine, type Insets } from '../services/memoryMapEngine';
import { kindLook, kindName, linkChipText, normalizeKind } from '../services/memoryMapLabels';
import { densityCurve, monthAt, monthLabel, positionOf, timelineSpan, timelineSummary } from '../services/memoryMapTimeline';
import { navigationLayer } from '../services/navigation';
import type { MemoryMapFact } from '../types/memoryMap';

const emit = defineEmits<{ close: [] }>();

const KIND_ORDER = ['pessoa', 'animal', 'projeto', 'lugar', 'coisa', 'evento'];
const glCanvas = ref<HTMLCanvasElement | null>(null);
const labelCanvas = ref<HTMLCanvasElement | null>(null);
const root = ref<HTMLElement | null>(null);
const status = ref<'loading' | 'ready' | 'empty' | 'error'>('loading');
const model = shallowRef<MapModel | null>(null);
const layout = shallowRef<MapLayout | null>(null);
const engine = shallowRef<MemoryMapEngine | null>(null);
const truncated = ref(false);
const month = ref(0);
const selected = ref<number | null>(null);
const moved = ref(0);
const listOpen = ref(false);
const timelineOpen = ref(false);
const searchOpen = ref(false);
const query = ref('');
const desktop = ref(typeof matchMedia === 'function' ? matchMedia('(min-width: 760px)').matches : false);
const errorMessage = ref('');
let controller: AbortController | null = null;
let resizeObserver: ResizeObserver | null = null;
let releaseBack: (() => void) | null = null;
let openerFocus: HTMLElement | null = null;
const desktopQuery = typeof matchMedia === 'function' ? matchMedia('(min-width: 760px)') : null;
const onDesktopChange = (event: MediaQueryListEvent) => { desktop.value = event.matches; };

const span = computed(() => (model.value ? timelineSpan(model.value) : 0));
const position = computed({
  get: () => (model.value ? positionOf(model.value, month.value) : 0),
  set: (value: number) => { if (model.value) month.value = monthAt(model.value, value); }
});
const atToday = computed(() => !!model.value && month.value >= model.value.monthMax);
const monthText = computed(() => (atToday.value ? `Hoje · ${monthLabel(month.value)}` : monthLabel(month.value)));
const density = computed(() => (model.value ? densityCurve(model.value) : []));
const summary = computed(() => (model.value ? timelineSummary(model.value, month.value) : { stars: 0, links: 0, ended: 0 }));
const results = computed(() => (model.value && query.value.trim() ? searchStars(model.value, query.value, month.value) : []));
const selectedStar = computed<MapStar | null>(() => (model.value && selected.value !== null ? model.value.stars[selected.value] : null));
const sheetOpen = computed(() => selectedStar.value !== null);

const sheetFacts = computed(() => {
  const star = selectedStar.value;
  if (!star || !model.value) return [] as Array<{ year: number; items: MemoryMapFact[] }>;
  const byYear = new Map<number, MemoryMapFact[]>();
  for (const fact of factsAt(star, month.value)) {
    const year = new Date(fact.createdAt).getUTCFullYear();
    byYear.set(year, [...(byYear.get(year) ?? []), fact]);
  }
  return [...byYear].sort((p, q) => q[0] - p[0]).map(([year, items]) => ({ year, items }));
});

const sheetRelations = computed(() => {
  const m = model.value, star = selectedStar.value;
  if (!m || !star) return [] as Array<{ index: number; name: string; chip: string; kind: string | null; ended: boolean; soft: boolean }>;
  return m.links
    .filter(link => (link.a === star.index || link.b === star.index) && linkVisible(link, m, month.value))
    .map(link => {
      const other = m.stars[link.a === star.index ? link.b : link.a];
      return {
        index: other.index, name: other.name, kind: other.kind,
        chip: linkChipText(link, m.factTextById, star.id),
        ended: linkEnded(link, month.value, m.monthMax),
        soft: link.certainty === 'tentative'
      };
    });
});

const sheetMentions = computed(() => (selectedStar.value?.mentions ?? []).filter(fact => (monthOf(fact.createdAt) ?? 0) <= month.value));
const linkCounts = computed(() => {
  const counts = new Map<number, number>();
  const m = model.value;
  if (!m) return counts;
  for (const link of m.links) {
    if (!linkVisible(link, m, month.value)) continue;
    counts.set(link.a, (counts.get(link.a) ?? 0) + 1);
    counts.set(link.b, (counts.get(link.b) ?? 0) + 1);
  }
  return counts;
});

const listSections = computed(() => {
  const m = model.value;
  if (!m) return [] as Array<{ key: string; title: string; items: Array<{ index: number; name: string; facts: number; links: number }> }>;
  const buckets = new Map<string, MapStar[]>();
  for (const star of m.stars) {
    if (star.isOwner || !starVisible(star, month.value)) continue;
    const key = normalizeKind(star.kind) ?? '';
    buckets.set(key, [...(buckets.get(key) ?? []), star]);
  }
  const keys = [...buckets.keys()].sort((p, q) => {
    const rp = KIND_ORDER.indexOf(p), rq = KIND_ORDER.indexOf(q);
    return (rp < 0 ? 99 : rp) - (rq < 0 ? 99 : rq) || p.localeCompare(q);
  });
  return keys.map(key => {
    const stars = buckets.get(key) ?? [];
    return {
      key,
      title: kindName(key || null, true) ?? 'Outros',
      items: stars
        .map(star => ({
          index: star.index, name: star.name,
          facts: factsAt(star, month.value).length,
          links: linkCounts.value.get(star.index) ?? 0
        }))
        .sort((p, q) => q.facts - p.facts || p.name.localeCompare(q.name, 'pt'))
    };
  });
});

const unlinkedVisible = computed(() => (model.value ? model.value.unlinked.filter(fact => (monthOf(fact.createdAt) ?? 0) <= month.value) : []));
const phoneSheetHeight = computed(() => Math.round(Math.max(300, window.innerHeight * 0.46)));

const insets = computed<Insets>(() => {
  const top = 56;
  if (desktop.value) return { top, right: sheetOpen.value ? 390 : 0, bottom: 88, wideMargin: true };
  return { top, right: 0, bottom: sheetOpen.value ? phoneSheetHeight.value + 6 : timelineOpen.value ? 190 : 88, wideMargin: false };
});

watch(insets, value => engine.value?.setInsets(value));
watch(month, value => engine.value?.setMonth(value));
watch(listOpen, open => engine.value?.setPaused(open));

function onSelect(index: number | null): void { selected.value = index; }
function onMoved(count: number): void { moved.value = count; }
function onUnlinked(): void { listOpen.value = true; }

function focusStar(index: number): void {
  engine.value?.focusStar(index);
  listOpen.value = false;
  searchOpen.value = false;
  query.value = '';
}

function openSearch(): void { searchOpen.value = true; void nextTick(() => document.querySelector<HTMLInputElement>('.mm-search input')?.focus()); }
function closeSearch(): void { searchOpen.value = false; query.value = ''; }

// One layer at a time: list, search, sheet, timeline; the view closes last. Shared by Escape and Android back.
function stepBack(): boolean {
  if (listOpen.value) { listOpen.value = false; return true; }
  if (searchOpen.value) { closeSearch(); return true; }
  if (selected.value !== null) { engine.value?.clearFocus(); return true; }
  if (timelineOpen.value) { timelineOpen.value = false; month.value = model.value?.monthMax ?? 0; return true; }
  return false;
}

function closeView(): void { emit('close'); }

// Test seam: only in the development server, so the browser test can read the engine state.
function exposeForTests(): void {
  if (!import.meta.env.DEV) return;
  (window as unknown as { __aegisMemoryMap?: unknown }).__aegisMemoryMap = { engine: () => engine.value, model: () => model.value };
}

function onKey(event: KeyboardEvent): void {
  if (event.key === 'Escape') {
    event.preventDefault();
    if (!stepBack()) closeView();
    return;
  }
  if (listOpen.value || searchOpen.value || (event.target instanceof HTMLElement && event.target.closest('input, textarea'))) return;
  const e = engine.value;
  if (!e) return;
  const arrows: Record<string, [number, number]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
  if (arrows[event.key]) { event.preventDefault(); e.moveFocus(...arrows[event.key]); return; }
  if (event.key === '+' || event.key === '=') e.zoomBy(1.2);
  if (event.key === '-') e.zoomBy(1 / 1.2);
  if (event.key === 'f' || event.key === 'Home') e.fitAll();
}

function reorganize(): void { engine.value?.reorganize(); }

function goToday(): void { if (model.value) month.value = model.value.monthMax; }

function colourOf(index: number): string { return starLook(model.value!.stars[index]).hue; }
function iconOf(index: number): string { return starLook(model.value!.stars[index]).icon; }

async function load(): Promise<void> {
  controller?.abort();
  controller = new AbortController();
  status.value = 'loading';
  errorMessage.value = '';
  try {
    const data = await getMemoryMap(controller.signal);
    const built = buildMapModel(data);
    truncated.value = built.truncated;
    model.value = built;
    if (!built.stars.length && !built.unlinked.length) { status.value = 'empty'; return; }
    layout.value = layoutMap(built);
    month.value = built.monthMax;
    await nextTick();
    status.value = 'ready';
    await nextTick();
    mountEngine();
  } catch (error) {
    if ((error as Error).name === 'AbortError') return;
    errorMessage.value = 'Não foi possível abrir o mapa. Verifique a conexão e tente de novo.';
    status.value = 'error';
  }
}

function mountEngine(): void {
  const m = model.value, l = layout.value, gl = glCanvas.value, text = labelCanvas.value;
  if (!m || !l || !gl || !text) return;
  try {
    const created = MemoryMapEngine.create(gl, text, m, l, { onSelect, onUnlinked, onMoved });
    engine.value = created;
    created.setInsets(insets.value);
    fit();
    created.setMonth(month.value);
    created.kick(1600);
  } catch {
    errorMessage.value = 'Este aparelho não consegue desenhar o mapa.';
    status.value = 'error';
  }
}

function fit(): void {
  const el = root.value;
  if (!el || !engine.value) return;
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  engine.value.resize(el.clientWidth, el.clientHeight, dpr);
}

function disposeEngine(): void {
  engine.value?.dispose();
  engine.value = null;
}

onMounted(() => {
  openerFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  labelCanvas.value?.focus({ preventScroll: true });
  releaseBack = navigationLayer(() => { if (!stepBack()) closeView(); });
  desktopQuery?.addEventListener('change', onDesktopChange);
  window.addEventListener('keydown', onKey);
  exposeForTests();
  if (root.value && typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => { if (engine.value) fit(); });
    resizeObserver.observe(root.value);
  }
  void load();
});

onBeforeUnmount(() => {
  controller?.abort();
  resizeObserver?.disconnect();
  desktopQuery?.removeEventListener('change', onDesktopChange);
  window.removeEventListener('keydown', onKey);
  if (import.meta.env.DEV) delete (window as unknown as { __aegisMemoryMap?: unknown }).__aegisMemoryMap;
  disposeEngine();
  releaseBack?.();
  openerFocus?.focus?.({ preventScroll: true });
  model.value = null; layout.value = null;
});

function starLook(star: MapStar): { hue: string; icon: string } {
  const look = star.isOwner ? kindLook('pessoa') : kindLook(star.kind);
  return { hue: look.hue, icon: look.icon };
}

function sheetKind(star: MapStar): string {
  return star.isOwner ? 'Pessoa · você' : (kindName(star.kind) ?? 'Memória');
}

function factWho(fact: MemoryMapFact): string {
  return fact.saidBy ? `${fact.saidBy} contou` : 'você registrou';
}

function formatMonth(iso: string): string {
  const time = Date.parse(iso);
  return Number.isNaN(time) ? '' : monthLabel(new Date(time).getUTCFullYear() * 12 + new Date(time).getUTCMonth());
}
</script>

<template>
  <div ref="root" class="mm-root" role="dialog" aria-modal="true" aria-label="Mapa da memória" :data-state="status" :data-renderer="engine?.mode"
  >
    <canvas ref="glCanvas" class="mm-picture" aria-hidden="true"></canvas>
    <canvas
      ref="labelCanvas"
      class="mm-text"
      tabindex="0"
      role="img"
      aria-label="Mapa da memória: cada estrela é uma pessoa, lugar, projeto, coisa ou evento. Use a busca e a lista para encontrar uma estrela."
    ></canvas>

    <header class="mm-top">
      <p class="mm-whisper" aria-hidden="true">Mapa da memória</p>
      <p v-if="truncated && status === 'ready'" class="mm-truncated">Mostrando as memórias mais recentes.</p>
      <span class="mm-top-actions">
        <button v-if="moved > 0 && !selected && status === 'ready'" type="button" class="mm-reset" @click="reorganize">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 12a8 8 0 1 0 2.6-5.9M4 4.5v4.2h4.2" /></svg>Reorganizar
        </button>
        <button type="button" class="mm-icon mm-close" aria-label="Fechar mapa" @click="closeView">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg>
        </button>
      </span>
    </header>

    <div v-if="status === 'loading'" class="mm-state" role="status">
      <span class="mm-wait" aria-hidden="true"></span>
      <p>Abrindo o mapa…</p>
    </div>
    <div v-else-if="status === 'empty'" class="mm-state" role="status">
      <p>Ainda não há nada no mapa</p>
    </div>
    <div v-else-if="status === 'error'" class="mm-state" role="alert">
      <p>{{ errorMessage }}</p>
      <button type="button" class="mm-text-button" @click="load">Tentar novamente</button>
    </div>

    <section v-if="timelineOpen && status === 'ready'" class="mm-timeline" aria-label="Linha do tempo do mapa">
      <div class="mm-tl-top">
        <span class="mm-tl-label" aria-live="polite">{{ monthText }}</span>
        <button v-if="!atToday" type="button" class="mm-pill-button" @click="goToday">Voltar a hoje</button>
      </div>
      <svg class="mm-density" viewBox="0 0 96 30" preserveAspectRatio="none" aria-hidden="true">
        <path :d="`M0,30 ${density.map((v, i) => `L${i},${(29 - 26 * v).toFixed(2)}`).join(' ')} L96,30 Z`" />
      </svg>
      <input v-model.number="position" class="mm-range" type="range" min="0" :max="span" step="1" aria-label="Mês do mapa" />
      <p class="mm-tl-info">{{ summary.stars }} estrelas · {{ summary.links }} ligações<template v-if="summary.ended"> · {{ summary.ended }} terminadas</template></p>
    </section>

    <div v-if="searchOpen && status === 'ready'" class="mm-results" role="listbox" aria-label="Resultados da busca">
      <button v-for="hit in results" :key="hit.index" type="button" role="option" @click="focusStar(hit.index)">
        <span class="mm-dot" :style="{ color: starLook(hit).hue }" aria-hidden="true"><svg viewBox="0 0 24 24"><path :d="starLook(hit).icon" /></svg></span>
        <span class="mm-result-name">{{ hit.name }}</span>
        <span class="mm-result-meta">{{ kindName(hit.kind) ?? 'Memória' }}</span>
      </button>
      <p v-if="query.trim() && !results.length" class="mm-none">Nenhuma estrela com esse nome. Tente outro pedaço do nome.</p>
    </div>

    <nav v-if="status === 'ready'" class="mm-pill" aria-label="Ações do mapa">
      <template v-if="!searchOpen">
        <button type="button" class="mm-pill-icon" aria-label="Buscar" title="Buscar" @click="openSearch">
          <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="6.5" /><path d="m16 16 4.5 4.5" /></svg>
        </button>
        <button type="button" class="mm-pill-icon" :aria-pressed="timelineOpen" aria-label="Linha do tempo" title="Linha do tempo" @click="timelineOpen = !timelineOpen">
          <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="8.5" /><path d="M12 7v5l3.2 2" /></svg>
        </button>
        <button type="button" class="mm-pill-icon" aria-label="Lista de memórias" title="Lista" @click="listOpen = true">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6.5h11M9 12h11M9 17.5h11M4.8 6.5h.1M4.8 12h.1M4.8 17.5h.1" /></svg>
        </button>
      </template>
      <div v-else class="mm-search">
        <input v-model="query" type="search" placeholder="Buscar pessoa, lugar, projeto…" aria-label="Buscar na memória" autocomplete="off" enterkeyhint="go" />
        <button type="button" class="mm-pill-icon" aria-label="Fechar busca" @click="closeSearch">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg>
        </button>
      </div>
    </nav>

    <aside v-if="sheetOpen && selectedStar && status === 'ready'" class="mm-sheet" :class="{ 'mm-sheet--wide': desktop }" aria-label="Detalhes da memória" :style="{ height: desktop ? undefined : `${phoneSheetHeight}px`, '--kc': starLook(selectedStar).hue }">
      <div class="mm-sheet-head">
        <span class="mm-glyph" aria-hidden="true"><svg viewBox="0 0 24 24"><path :d="starLook(selectedStar).icon" /></svg></span>
        <div class="mm-sheet-title">
          <p class="mm-kind">{{ sheetKind(selectedStar) }}</p>
          <h2>{{ selectedStar.name }}</h2>
          <p class="mm-meta">{{ factsAt(selectedStar, month).length }} {{ factsAt(selectedStar, month).length === 1 ? 'fato' : 'fatos' }} · {{ sheetRelations.length }} {{ sheetRelations.length === 1 ? 'ligação' : 'ligações' }}</p>
        </div>
        <button type="button" class="mm-icon" aria-label="Fechar detalhes" @click="engine?.clearFocus()">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg>
        </button>
      </div>
      <div class="mm-sheet-body">
        <template v-for="group in sheetFacts" :key="group.year">
          <h3>{{ group.year }} <b>{{ group.items.length }}</b></h3>
          <ul>
            <li v-for="fact in group.items" :key="fact.id" class="mm-fact" :class="{ 'mm-fact--soft': fact.certainty === 'tentative' }">
              <p>{{ fact.text }}</p>
              <small>{{ factWho(fact) }} · {{ formatMonth(fact.createdAt) }}<template v-if="fact.certainty === 'tentative'"> · <span class="mm-warm">ainda sem confirmação</span></template></small>
            </li>
          </ul>
        </template>
        <p v-if="!sheetFacts.length" class="mm-quiet">Ainda não há fatos registrados neste período.</p>

        <h3>Ligações <b>{{ sheetRelations.length }}</b></h3>
        <ul v-if="sheetRelations.length">
          <li v-for="rel in sheetRelations" :key="`${rel.index}-${rel.chip}`">
            <button type="button" class="mm-rel" @click="focusStar(rel.index)">
              <span class="mm-dot" :style="{ color: colourOf(rel.index) }" aria-hidden="true"><svg viewBox="0 0 24 24"><path :d="iconOf(rel.index)" /></svg></span>
              <span class="mm-rel-text"><strong>{{ rel.name }}</strong><span>{{ rel.chip }}</span></span>
              <span class="mm-tag" :class="{ 'mm-tag--soft': rel.soft, 'mm-tag--ended': rel.ended }">{{ rel.ended ? 'terminou' : rel.soft ? 'incerto' : 'certo' }}</span>
            </button>
          </li>
        </ul>
        <p v-else class="mm-quiet">Nenhuma ligação neste período.</p>

        <template v-if="sheetMentions.length">
          <h3>Também citam {{ selectedStar.name }} <b>{{ sheetMentions.length }}</b></h3>
          <ul>
            <li v-for="fact in sheetMentions" :key="fact.id" class="mm-fact"><p>{{ fact.text }}</p><small>{{ factWho(fact) }} · {{ formatMonth(fact.createdAt) }}</small></li>
          </ul>
        </template>
      </div>
    </aside>

    <section v-if="listOpen && status === 'ready'" class="mm-list" role="dialog" aria-modal="true" aria-label="Lista de memórias">
      <div class="mm-list-head">
        <h2>Memórias<small>{{ (model?.stars.length ?? 0) - 1 }} estrelas{{ atToday ? '' : ` em ${monthLabel(month)}` }}</small></h2>
        <button type="button" class="mm-icon" aria-label="Fechar lista" @click="listOpen = false">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg>
        </button>
      </div>
      <template v-for="section in listSections" :key="section.key || 'outros'">
        <h3>{{ section.title }}</h3>
        <ul>
          <li v-for="item in section.items" :key="item.index">
            <button type="button" class="mm-list-item" @click="focusStar(item.index)">
              <span class="mm-list-name">{{ item.name }}</span>
              <span class="mm-list-meta">{{ item.facts }} {{ item.facts === 1 ? 'fato' : 'fatos' }} · {{ item.links }} {{ item.links === 1 ? 'ligação' : 'ligações' }}</span>
            </button>
          </li>
        </ul>
      </template>
      <template v-if="unlinkedVisible.length">
        <h3>Sem ligação <b>{{ unlinkedVisible.length }}</b></h3>
        <ul>
          <li v-for="fact in unlinkedVisible" :key="fact.id" class="mm-fact mm-fact--plain"><p>{{ fact.text }}</p><small>{{ factWho(fact) }} · {{ formatMonth(fact.createdAt) }}</small></li>
        </ul>
      </template>
      <div class="mm-legend">
        <p><span class="mm-line" aria-hidden="true"></span>ligação certa</p>
        <p><span class="mm-line mm-line--dotted" aria-hidden="true"></span>incerta: ainda não confirmada</p>
        <p><span class="mm-line mm-line--cold" aria-hidden="true"></span>terminou</p>
      </div>
    </section>
  </div>
</template>

<style scoped>
.mm-root { position: fixed; inset: 0; z-index: 90; background: #0a1020; color: #e9eefb; font-family: "Noto Sans", "Segoe UI", system-ui, sans-serif; overflow: hidden; touch-action: none; overscroll-behavior: none; }
.mm-picture, .mm-text { position: absolute; inset: 0; width: 100%; height: 100%; display: block; }
.mm-text { touch-action: none; outline: none; cursor: grab; }
.mm-text:focus-visible { outline: 2px solid rgba(157, 180, 245, 0.7); outline-offset: -6px; border-radius: 22px; }
button, input { font: inherit; color: inherit; }
button { cursor: pointer; border: 0; background: none; padding: 0; touch-action: manipulation; }
button:focus-visible, input:focus-visible { outline: 2px solid #9db4f5; outline-offset: 2px; border-radius: 14px; }
svg { width: 22px; height: 22px; fill: none; stroke: currentColor; stroke-width: 1.6; stroke-linecap: round; stroke-linejoin: round; flex: none; }
.mm-top { position: absolute; top: 0; left: 0; right: 0; display: flex; align-items: center; justify-content: space-between; padding: calc(env(safe-area-inset-top) + 10px) 12px 0 18px; pointer-events: none; z-index: 5; }
.mm-top > * { pointer-events: auto; }
.mm-whisper { margin: 0; font-size: 11px; letter-spacing: 0.24em; text-transform: uppercase; color: #c4d1fa; opacity: 0.62; }
.mm-truncated { margin: 0; font-size: 12px; color: #aab6cf; }
.mm-icon { width: 44px; height: 44px; border-radius: 50%; display: grid; place-items: center; color: #aab6cf; background: rgba(157, 180, 245, 0.08); }
.mm-icon:hover { color: #fff; background: rgba(157, 180, 245, 0.16); }
.mm-top-actions { display: flex; align-items: center; gap: 8px; margin-left: auto; }
.mm-reset { display: flex; align-items: center; gap: 6px; height: 30px; padding: 0 12px 0 9px; border-radius: 15px; background: rgba(14, 21, 38, 0.5); border: 1px solid rgba(184, 200, 236, 0.16); font-size: 12.5px; color: #aab6cf; }
.mm-reset svg { width: 15px; height: 15px; }
.mm-state { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 14px; color: #aab6cf; font-size: 14px; text-align: center; padding: 24px; }
.mm-state p { margin: 0; }
.mm-wait { width: 6px; height: 6px; border-radius: 50%; background: #dccaa0; box-shadow: 0 0 14px 4px rgba(157, 180, 245, 0.45); animation: mm-breathe 2.4s ease-in-out infinite; }
@keyframes mm-breathe { 50% { opacity: 0.25; transform: scale(0.7); } }
.mm-text-button { height: 40px; padding: 0 18px; border-radius: 20px; border: 1px solid rgba(184, 200, 236, 0.3); color: #c4d1fa; }
.mm-pill { position: absolute; left: 50%; transform: translateX(-50%); bottom: calc(14px + env(safe-area-inset-bottom)); display: flex; align-items: center; gap: 2px; padding: 4px; border-radius: 30px; background: rgba(16, 24, 42, 0.62); border: 1px solid rgba(184, 200, 236, 0.16); backdrop-filter: blur(16px) saturate(1.3); -webkit-backdrop-filter: blur(16px) saturate(1.3); z-index: 30; }
.mm-pill-icon { width: 48px; height: 44px; border-radius: 24px; display: grid; place-items: center; color: #aab6cf; }
.mm-pill-icon[aria-pressed="true"] { background: rgba(157, 180, 245, 0.2); color: #fff; }
.mm-pill-button { height: 34px; padding: 0 14px; border-radius: 17px; border: 1px solid rgba(184, 200, 236, 0.3); font-size: 12.5px; color: #c4d1fa; }
.mm-search { display: flex; align-items: center; gap: 4px; width: min(86vw, 420px); padding-left: 8px; }
.mm-search input { flex: 1; min-width: 0; height: 44px; border: 0; background: transparent; font-size: 16px; color: #e9eefb; outline: none; }
.mm-search input::placeholder { color: #7f8da9; }
.mm-results { position: absolute; left: 50%; transform: translateX(-50%); bottom: calc(14px + 66px + env(safe-area-inset-bottom)); width: min(92vw, 420px); max-height: 44vh; overflow: auto; padding: 6px; border-radius: 20px; background: rgba(14, 21, 38, 0.86); border: 1px solid rgba(184, 200, 236, 0.16); z-index: 29; }
.mm-results button { display: flex; align-items: center; gap: 12px; width: 100%; min-height: 48px; padding: 6px 12px; border-radius: 14px; text-align: left; }
.mm-results button:hover, .mm-results button:focus-visible { background: rgba(157, 180, 245, 0.12); }
.mm-result-name { font-size: 15px; }
.mm-result-meta { margin-left: auto; font-size: 12.5px; color: #7f8da9; white-space: nowrap; }
.mm-none { margin: 0; padding: 16px 12px; text-align: center; color: #7f8da9; font-size: 14px; }
.mm-dot { flex: none; width: 30px; height: 30px; border-radius: 50%; display: grid; place-items: center; background: radial-gradient(circle, rgba(157, 180, 245, 0.22), transparent 72%); }
.mm-dot svg { width: 17px; height: 17px; }
.mm-timeline { position: absolute; left: 50%; transform: translateX(-50%); bottom: calc(14px + 66px + env(safe-area-inset-bottom)); width: min(92vw, 520px); padding: 12px 16px 8px; border-radius: 22px; background: rgba(16, 24, 42, 0.72); border: 1px solid rgba(184, 200, 236, 0.16); backdrop-filter: blur(16px); z-index: 28; }
.mm-tl-top { display: flex; align-items: baseline; justify-content: space-between; gap: 10px; }
.mm-tl-label { font-size: 22px; font-weight: 600; }
.mm-density { display: block; width: 100%; height: 34px; margin-top: 6px; }
.mm-density path { fill: rgba(157, 180, 245, 0.2); stroke: rgba(157, 180, 245, 0.4); stroke-width: 0.5; vector-effect: non-scaling-stroke; }
.mm-range { display: block; width: 100%; height: 36px; margin: -2px 0 0; background: transparent; -webkit-appearance: none; appearance: none; touch-action: pan-y; }
.mm-range::-webkit-slider-runnable-track { height: 2px; border-radius: 2px; background: linear-gradient(90deg, #9db4f5, rgba(157, 180, 245, 0.25)); }
.mm-range::-webkit-slider-thumb { -webkit-appearance: none; width: 22px; height: 22px; margin-top: -10px; border-radius: 50%; background: radial-gradient(circle, #fff 0 30%, #cdd9ff 36%, rgba(157, 180, 245, 0.35) 62%, transparent 70%); box-shadow: 0 0 14px 2px rgba(157, 180, 245, 0.55); }
.mm-tl-info { margin: 0 0 2px; font-size: 12.5px; color: #7f8da9; text-align: center; }
.mm-sheet { position: absolute; z-index: 40; left: 0; right: 0; bottom: 0; display: flex; flex-direction: column; border-radius: 26px 26px 0 0; background: linear-gradient(180deg, rgba(20, 29, 50, 0.92), rgba(12, 18, 34, 0.96) 40%); border-top: 1px solid rgba(184, 200, 236, 0.3); overflow: hidden; }
.mm-sheet--wide { top: 0; left: auto; width: 390px; border-radius: 0; border-top: 0; border-left: 1px solid rgba(184, 200, 236, 0.3); }
.mm-sheet-head { position: relative; display: flex; align-items: center; gap: 14px; padding: 16px 14px 14px 20px; }
.mm-glyph { flex: none; width: 46px; height: 46px; border-radius: 50%; display: grid; place-items: center; color: var(--kc); background: radial-gradient(circle, color-mix(in srgb, var(--kc) 38%, transparent), transparent 70%); }
.mm-glyph svg { width: 24px; height: 24px; }
.mm-sheet-title { flex: 1; min-width: 0; }
.mm-kind { margin: 0; font-size: 11px; letter-spacing: 0.14em; text-transform: uppercase; color: color-mix(in srgb, var(--kc) 70%, #fff); }
.mm-sheet h2 { margin: 1px 0; font-size: 22px; font-weight: 600; line-height: 1.2; overflow-wrap: anywhere; }
.mm-meta { margin: 0; font-size: 12.5px; color: #aab6cf; }
.mm-sheet-body { flex: 1; min-height: 0; overflow: auto; padding: 0 20px calc(20px + env(safe-area-inset-bottom)); overscroll-behavior: contain; }
.mm-sheet-body h3 { display: flex; align-items: center; gap: 10px; margin: 20px 0 4px; font-size: 11px; font-weight: 600; letter-spacing: 0.16em; text-transform: uppercase; color: #7f8da9; }
.mm-sheet-body h3 b { color: #9db4f5; }
.mm-sheet-body ul, .mm-list ul { list-style: none; margin: 0; padding: 0; }
.mm-fact { padding: 9px 0 9px 14px; border-left: 1px solid rgba(184, 200, 236, 0.16); margin-left: 3px; }
.mm-fact p { margin: 0; font-size: 15px; line-height: 1.42; }
.mm-fact small { display: block; margin-top: 2px; font-size: 12.5px; color: #aab6cf; }
.mm-fact--soft p { font-style: italic; }
.mm-warm { color: #dccaa0; font-style: italic; }
.mm-quiet { margin: 8px 0 0; font-size: 14px; color: #7f8da9; }
.mm-rel { display: flex; align-items: center; gap: 12px; width: 100%; min-height: 58px; text-align: left; padding: 8px 6px; border-radius: 14px; }
.mm-rel:hover, .mm-rel:focus-visible { background: rgba(157, 180, 245, 0.09); }
.mm-rel-text { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.mm-rel-text strong { font-size: 15px; font-weight: 600; }
.mm-rel-text span:last-child { font-size: 12.5px; color: #aab6cf; }
.mm-tag { flex: none; font-size: 11px; color: #aab6cf; border: 1px solid rgba(184, 200, 236, 0.16); border-radius: 99px; padding: 2px 9px; }
.mm-tag--soft { color: #dccaa0; border-style: dashed; }
.mm-tag--ended { opacity: 0.7; }
.mm-list { position: absolute; inset: 0; z-index: 50; overflow: auto; background: radial-gradient(120% 70% at 50% 0, #17213c 0, #0a1020 62%); padding: calc(env(safe-area-inset-top) + 8px) 18px calc(30px + env(safe-area-inset-bottom)); }
.mm-list-head { position: sticky; top: -8px; z-index: 2; display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 10px 0; background: #0d1426; }
.mm-list-head h2 { margin: 0; font-size: 22px; font-weight: 600; }
.mm-list-head small { display: block; font-size: 12.5px; font-weight: 400; color: #7f8da9; margin-top: 2px; }
.mm-list h3 { display: flex; align-items: center; gap: 8px; margin: 22px 0 6px; font-size: 11px; letter-spacing: 0.16em; color: #c4d1fa; text-transform: uppercase; }
.mm-list h3 b { color: #9db4f5; }
.mm-list-item { display: flex; align-items: center; gap: 12px; width: 100%; min-height: 54px; text-align: left; padding: 6px; border-radius: 14px; }
.mm-list-item:hover, .mm-list-item:focus-visible { background: rgba(157, 180, 245, 0.09); }
.mm-list-name { flex: 1; min-width: 0; font-size: 15px; }
.mm-list-meta { font-size: 12.5px; color: #7f8da9; text-align: right; white-space: nowrap; }
.mm-list .mm-fact { margin-left: 0; }
.mm-legend { margin: 26px 0 0; padding: 14px 16px; font-size: 12.5px; color: #aab6cf; border: 1px solid rgba(184, 200, 236, 0.16); border-radius: 18px; background: rgba(16, 24, 42, 0.5); }
.mm-legend p { display: flex; align-items: center; gap: 10px; margin: 8px 0 0; }
.mm-line { display: inline-block; width: 34px; border-top: 1.5px solid #c8d4f2; }
.mm-line--dotted { border-top-style: dotted; border-top-width: 2px; }
.mm-line--cold { border-top-color: #6f86b8; opacity: 0.6; }
@media (min-width: 760px) {
  .mm-list { padding-left: max(18px, calc(50% - 380px)); padding-right: max(18px, calc(50% - 380px)); }
}
@media (prefers-reduced-motion: reduce) {
  .mm-wait { animation: none; }
}
</style>
