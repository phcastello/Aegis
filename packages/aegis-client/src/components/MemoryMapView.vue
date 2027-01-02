<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, shallowRef } from 'vue';
import { getMemoryMap, getMemoryMapEntity } from '../services/memoryMapApi';
import { buildMapModel } from '../services/memoryMapModel';
import { buildScene, sceneExtra } from '../services/memoryMapScene';
import { createMemoryMapEngine, type MapEngine } from '../services/memoryMapEngine';
import { navigationLayer } from '../services/navigation';

const emit = defineEmits<{ close: [] }>();

const root = ref<HTMLElement | null>(null);
const status = ref<'loading' | 'ready' | 'empty' | 'error'>('loading');
const errorMessage = ref('');
const truncated = ref(false);
const engine = shallowRef<MapEngine | null>(null);
let controller: AbortController | null = null;
let releaseBack: (() => void) | null = null;
let releaseIsolation: (() => void) | null = null;
let openerFocus: HTMLElement | null = null;

// The map is a modal dialog: everything around it is inert (not read, not reachable) while it is open.
function isolateBackground(): () => void {
  const touched: HTMLElement[] = [];
  let node: HTMLElement | null = root.value;
  while (node && node !== document.body && node.parentElement) {
    const parent: HTMLElement = node.parentElement;
    for (const sibling of Array.from(parent.children)) {
      if (sibling !== node && sibling instanceof HTMLElement && !sibling.hasAttribute('inert')) { sibling.setAttribute('inert', ''); touched.push(sibling); }
    }
    node = parent;
  }
  return () => { for (const element of touched) element.removeAttribute('inert'); };
}

function closeView(): void { emit('close'); }
// One layer at a time: list, search, sheet, timeline; the view closes last. Shared by Escape and Android back.
function stepBack(): void { if (!engine.value?.back()) closeView(); }
function onKey(event: KeyboardEvent): void {
  if (event.key !== 'Escape') return;
  event.preventDefault();
  stepBack();
}

async function load(): Promise<void> {
  controller?.abort();
  controller = new AbortController();
  status.value = 'loading';
  errorMessage.value = '';
  engine.value?.dispose(); engine.value = null;
  try {
    performance.mark('mm-open');
    const data = await getMemoryMap(controller.signal);
    performance.mark('mm-data');
    const model = buildMapModel(data);
    truncated.value = model.truncated;
    if (!model.stars.length && !model.unlinked.length) { status.value = 'empty'; return; }
    const scene = buildScene(model);
    performance.mark('mm-scene');
    status.value = 'ready';
    await Promise.resolve();
    if (!root.value) return;
    const signal = controller.signal;
    engine.value = createMemoryMapEngine(root.value, scene, {
      loadEntity: async id => { const detail = await getMemoryMapEntity(id, signal); return detail ? sceneExtra(model, scene.base, detail, id) : null; }
    });
    performance.mark('mm-engine');
    root.value.querySelector<HTMLElement>('#txt')?.focus({ preventScroll: true });
  } catch (error) {
    if ((error as Error).name === 'AbortError') return;
    errorMessage.value = engine.value ? 'Este aparelho não consegue desenhar o mapa.' : 'Não foi possível abrir o mapa. Verifique a conexão e tente de novo.';
    status.value = 'error';
  }
}

onMounted(() => {
  openerFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  releaseIsolation = isolateBackground();
  releaseBack = navigationLayer(stepBack);
  void load();
});

onBeforeUnmount(() => {
  controller?.abort();
  engine.value?.dispose(); engine.value = null;
  releaseBack?.();
  releaseIsolation?.();
  if (openerFocus?.isConnected) openerFocus.focus({ preventScroll: true });
});
</script>

<template>
  <div ref="root" class="mm-root" role="dialog" aria-modal="true" aria-label="Mapa da memória" :data-state="status" :data-renderer="engine?.mode" @keydown="onKey">
    <canvas id="gl" aria-hidden="true"></canvas>
    <canvas id="txt" class="mm-text" tabindex="0" role="img" aria-label="Mapa da memória: um céu de estrelas, cada estrela é uma memória sobre uma pessoa, lugar, projeto, coisa ou evento. Use os botões de busca e de lista para navegar por texto."></canvas>
    <div id="probe" aria-hidden="true"></div>

    <div id="whisper" aria-hidden="true">Mapa da memória</div>
    <p v-if="truncated && status === 'ready'" class="mm-truncated">Mostrando as memórias mais recentes.</p>
    <div id="hint" aria-hidden="true">Arraste uma estrela para movê-la · arraste o céu para navegar · toque duas vezes no vazio para ver tudo</div>
    <button type="button" class="mm-close" aria-label="Fechar mapa" @click="closeView"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg></button>

    <button id="more" type="button"><span></span></button>
    <button id="reset" type="button" aria-label="Reorganizar: devolver as estrelas ao lugar original"><span><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="M4 12a8 8 0 1 0 2.6-5.9M4 4.5v4.2h4.2" /></svg>Reorganizar</span></button>

    <section id="tl" aria-label="Linha do tempo do mapa">
      <div class="tl-top"><span id="tlLbl" aria-live="polite">Hoje</span><button id="tlNow" type="button">Voltar a hoje</button></div>
      <div class="dens" aria-hidden="true">
        <svg class="lo" viewBox="0 0 100 30" preserveAspectRatio="none"><path id="dLo" fill="rgba(157,180,245,.14)" stroke="rgba(157,180,245,.3)" stroke-width=".5" vector-effect="non-scaling-stroke" /></svg>
        <svg id="dHiW" class="hi" viewBox="0 0 100 30" preserveAspectRatio="none"><defs><linearGradient id="mm-dg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#cfdcff" stop-opacity=".75" /><stop offset="1" stop-color="#9db4f5" stop-opacity=".12" /></linearGradient></defs><path id="dHi" fill="url(#mm-dg)" stroke="#dbe5ff" stroke-width="1" vector-effect="non-scaling-stroke" /></svg>
      </div>
      <input id="tlr" type="range" min="0" max="95" step="1" value="95" aria-label="Mês do mapa">
      <p id="tlInfo">&nbsp;</p>
    </section>

    <div id="res" role="listbox" aria-label="Resultados da busca" hidden></div>

    <nav id="pill" aria-label="Ações do mapa">
      <button id="bSearch" class="pb" type="button" aria-label="Buscar" title="Buscar"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="6.5" /><path d="m16 16 4.5 4.5" /></svg></button>
      <button id="bTl" class="pb" type="button" aria-label="Linha do tempo" aria-pressed="false" aria-controls="tl" title="Linha do tempo"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="8.5" /><path d="M12 7v5l3.2 2" /></svg></button>
      <button id="bList" class="pb" type="button" aria-label="Lista de memórias" aria-controls="list" title="Lista"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6.5h11M9 12h11M9 17.5h11" /><circle cx="4.8" cy="6.5" r=".6" /><circle cx="4.8" cy="12" r=".6" /><circle cx="4.8" cy="17.5" r=".6" /></svg></button>
      <div class="sbox">
        <svg class="ic" viewBox="0 0 24 24" aria-hidden="true" style="color:var(--quiet)"><circle cx="11" cy="11" r="6.5" /><path d="m16 16 4.5 4.5" /></svg>
        <input id="q" type="search" role="combobox" aria-expanded="false" aria-controls="res" aria-autocomplete="list" placeholder="Buscar pessoa, lugar, projeto…" aria-label="Buscar na memória" autocomplete="off" enterkeyhint="go">
        <button id="qx" class="pb qx" type="button" aria-label="Fechar busca"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg></button>
      </div>
    </nav>

    <aside id="sheet" aria-label="Detalhes da memória">
      <div id="gz" class="grabzone"><div class="grab" aria-hidden="true"><span></span></div><div id="shead"></div></div>
      <div id="sbody"></div>
    </aside>

    <section id="list" role="dialog" aria-modal="true" aria-label="Lista de memórias" hidden>
      <div class="list-head"><h2>Memórias<small id="listSub"></small></h2><button id="listClose" class="xb" type="button" aria-label="Fechar lista"><svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg></button></div>
      <div id="listBody"></div>
      <div class="lg">
        <div class="row"><span class="ln"></span>ligação certa</div>
        <div class="row"><span class="ln unsure"></span>incerta: ainda não confirmada</div>
        <div class="row"><span class="ln ended"></span>terminou (fica fria e quase apagada)</div>
        <p>Cada estrela é uma memória: quanto mais fatos, mais ela brilha. Cada tipo tem uma cor e um desenho pequeno ao lado do nome. A poeira de fundo são fatos que ainda não têm ligação com nada.</p>
      </div>
    </section>

    <div id="live" class="sr" role="status" aria-live="polite"></div>

    <div v-if="status === 'loading'" class="mm-state" role="status"><span class="mm-wait" aria-hidden="true"></span><p>Abrindo o mapa…</p></div>
    <div v-else-if="status === 'empty'" class="mm-state" role="status"><p>Ainda não há nada no mapa</p></div>
    <div v-else-if="status === 'error'" class="mm-state" role="alert"><p>{{ errorMessage }}</p><button type="button" class="mm-retry" @click="load">Tentar novamente</button></div>
  </div>
</template>

<style>
.mm-root{
  --canvas:#0a1020; --ink:#e9eefb; --muted:#aab6cf; --quiet:#7f8da9; --accent:#9db4f5; --accent-strong:#c4d1fa;
  --glass:rgba(16,24,42,.62); --glass-strong:rgba(14,21,38,.86); --edge:rgba(184,200,236,.16); --edge2:rgba(184,200,236,.3);
  --warm:#dccaa0; --pillb:14px; --ease:cubic-bezier(.22,.7,.18,1);
  --kc:#b9a8ff;
}
.mm-root,.mm-root *{box-sizing:border-box}
.mm-root{position:fixed;inset:0;z-index:90;margin:0;height:100%;background:var(--canvas);color:var(--ink);font-family:"Noto Sans",Inter,"Segoe UI",system-ui,sans-serif;overflow:hidden;-webkit-font-smoothing:antialiased;-webkit-tap-highlight-color:transparent;overscroll-behavior:none}
.mm-root canvas{position:absolute;inset:0;width:100%;height:100%;display:block}
.mm-root #gl{z-index:0}
.mm-root #txt{z-index:1;touch-action:none;outline:none;cursor:grab}
.mm-root.kb #txt:focus-visible{outline:2px solid rgba(157,180,245,.7);outline-offset:-6px;border-radius:22px;box-shadow:none}
.mm-root button,.mm-root input{font:inherit;color:inherit}
.mm-root button{cursor:pointer;border:0;background:none;padding:0;touch-action:manipulation}
.mm-root button:focus-visible,.mm-root input:focus-visible,.mm-root [tabindex]:focus-visible{outline:2px solid var(--accent);outline-offset:2px;border-radius:14px;box-shadow:0 0 0 5px rgba(157,180,245,.16);transition:outline-offset .18s var(--ease),box-shadow .25s}
.mm-root .pb:focus-visible,.mm-root .xb:focus-visible{border-radius:24px}
.mm-root [hidden]{display:none!important}
.mm-root .sr{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap}
.mm-root svg.ic{width:22px;height:22px;fill:none;stroke:currentColor;stroke-width:1.6;stroke-linecap:round;stroke-linejoin:round;flex:none}
.mm-root #whisper{position:fixed;z-index:3;top:calc(env(safe-area-inset-top) + 14px);left:18px;font-size:11px;letter-spacing:.24em;text-transform:uppercase;color:var(--accent-strong);opacity:.62;pointer-events:none;transition:opacity 1.2s ease 5s}
.mm-root.calm #whisper{opacity:0}
.mm-root #hint{position:fixed;z-index:4;left:50%;transform:translateX(-50%);bottom:calc(var(--pillb) + 66px + env(safe-area-inset-bottom));max-width:86vw;text-align:center;font-size:14px;color:var(--muted);padding:10px 16px;border-radius:18px;background:rgba(10,16,32,.62);border:1px solid var(--edge);backdrop-filter:blur(10px);-webkit-backdrop-filter:blur(10px);pointer-events:none;opacity:0;transition:opacity .7s ease}
.mm-root #hint.on{opacity:.9}
.mm-root #pill{position:fixed;z-index:30;left:50%;bottom:calc(var(--pillb) + env(safe-area-inset-bottom));transform:translateX(-50%);display:flex;align-items:center;gap:2px;padding:4px;border-radius:30px;background:var(--glass);border:1px solid var(--edge);backdrop-filter:blur(16px) saturate(1.3);-webkit-backdrop-filter:blur(16px) saturate(1.3);box-shadow:0 8px 30px rgba(2,5,14,.55),inset 0 1px 0 rgba(255,255,255,.05);transition:opacity .3s var(--ease),transform .4s var(--ease),bottom .4s var(--ease),width .4s var(--ease)}
.mm-root.sheet-mid #pill,.mm-root.sheet-full #pill{opacity:0;pointer-events:none;transform:translateX(-50%) translateY(20px)}
.mm-root .pb{width:48px;height:44px;border-radius:24px;display:grid;place-items:center;color:var(--muted);transition:background .25s,color .25s}
.mm-root .pb:hover{background:rgba(157,180,245,.1);color:var(--ink)}
.mm-root .pb[aria-pressed="true"]{background:rgba(157,180,245,.2);color:#fff}
.mm-root .sbox{display:none;align-items:center;gap:4px;width:min(86vw,420px);padding-left:8px}
.mm-root #pill.searching .pb:not(.qx){display:none}
.mm-root #pill.searching .sbox{display:flex}
.mm-root #q{flex:1;min-width:0;height:44px;border:0;background:transparent;font-size:16px;color:var(--ink);outline:none}
.mm-root #q:focus-visible{outline:none;box-shadow:none}
.mm-root #pill:focus-within{border-color:var(--edge2)}
.mm-root #q::placeholder{color:var(--quiet)}
.mm-root #q::-webkit-search-cancel-button{display:none}
.mm-root #res{position:fixed;z-index:29;left:50%;transform:translateX(-50%);bottom:calc(var(--pillb) + 66px + env(safe-area-inset-bottom));width:min(92vw,420px);max-height:44vh;overflow:auto;padding:6px;border-radius:20px;background:var(--glass-strong);border:1px solid var(--edge);backdrop-filter:blur(18px);-webkit-backdrop-filter:blur(18px);box-shadow:0 10px 40px rgba(2,5,14,.6)}
.mm-root #res button{display:flex;align-items:center;gap:12px;width:100%;min-height:48px;padding:6px 12px;border-radius:14px;text-align:left}
.mm-root #res button:hover,.mm-root #res button:focus-visible,.mm-root #res button.sel{background:rgba(157,180,245,.12)}
.mm-root #res .none{display:flex;flex-direction:column;align-items:center;gap:6px;padding:18px 12px 16px;color:var(--quiet);font-size:14px;text-align:center}
.mm-root #res .none svg{width:34px;height:34px;opacity:.7;color:var(--accent)}
.mm-root #res .none b{font-weight:500;color:var(--muted)}
.mm-root #res .none small{font-size:12.5px}
.mm-root .kdot{flex:none;width:30px;height:30px;border-radius:50%;display:grid;place-items:center;color:var(--kc);background:radial-gradient(circle,color-mix(in srgb,var(--kc) 32%,transparent),transparent 72%)}
.mm-root .kdot svg.ic{width:17px;height:17px}
.mm-root .rmeta{margin-left:auto;font-size:12.5px;color:var(--quiet);white-space:nowrap;padding-left:8px}
.mm-root .rname{font-size:15px}
.mm-root #tl{position:fixed;z-index:28;left:50%;transform:translateX(-50%) translateY(14px);bottom:calc(var(--pillb) + 66px + env(safe-area-inset-bottom));width:min(92vw,520px);padding:12px 16px 8px;border-radius:22px;background:var(--glass);border:1px solid var(--edge);backdrop-filter:blur(16px) saturate(1.3);-webkit-backdrop-filter:blur(16px) saturate(1.3);box-shadow:0 10px 36px rgba(2,5,14,.55);opacity:0;pointer-events:none;transition:opacity .3s var(--ease),transform .45s var(--ease)}
.mm-root #tl.on{opacity:1;pointer-events:auto;transform:translateX(-50%)}
.mm-root.sheet-mid #tl,.mm-root.sheet-full #tl{opacity:0;pointer-events:none}
.mm-root .tl-top{display:flex;align-items:baseline;justify-content:space-between;gap:10px}
.mm-root #tlLbl{font-size:22px;font-weight:600;letter-spacing:.01em}
.mm-root #tl.past #tlLbl{color:#f3dfae}
.mm-root #tlNow{height:34px;padding:0 14px;border-radius:17px;border:1px solid var(--edge2);font-size:12.5px;color:var(--accent-strong);opacity:0;pointer-events:none;transition:opacity .25s}
.mm-root #tl.past #tlNow{opacity:1;pointer-events:auto}
.mm-root .dens{position:relative;height:34px;margin:6px 0 0}
.mm-root .dens svg{position:absolute;inset:0;width:100%;height:100%}
.mm-root .dens .hi{clip-path:inset(0 0 0 0)}
.mm-root #tlr{position:relative;display:block;width:100%;height:36px;margin:-2px 0 0;background:transparent;-webkit-appearance:none;appearance:none;touch-action:pan-y}
.mm-root #tlr::-webkit-slider-runnable-track{height:2px;border-radius:2px;background:linear-gradient(90deg,var(--accent),rgba(157,180,245,.25))}
.mm-root #tlr::-moz-range-track{height:2px;border-radius:2px;background:rgba(157,180,245,.35)}
.mm-root #tlr::-webkit-slider-thumb{-webkit-appearance:none;width:22px;height:22px;margin-top:-10px;border-radius:50%;background:radial-gradient(circle,#fff 0 30%,#cdd9ff 36%,rgba(157,180,245,.35) 62%,transparent 70%);border:0;box-shadow:0 0 14px 2px rgba(157,180,245,.55)}
.mm-root #tlr::-moz-range-thumb{width:22px;height:22px;border-radius:50%;background:radial-gradient(circle,#fff 0 30%,#cdd9ff 36%,rgba(157,180,245,.35) 62%,transparent 70%);border:0}
.mm-root #tlInfo{margin:0 0 2px;font-size:12.5px;color:var(--quiet);text-align:center}
.mm-root #sheet{position:fixed;z-index:40;left:0;right:0;bottom:0;height:0;max-height:100%;display:flex;flex-direction:column;border-radius:26px 26px 0 0;background:linear-gradient(180deg,rgba(20,29,50,.9),rgba(12,18,34,.95) 40%);border-top:1px solid var(--edge2);box-shadow:0 -14px 50px rgba(2,5,14,.55);backdrop-filter:blur(22px) saturate(1.25);-webkit-backdrop-filter:blur(22px) saturate(1.25);visibility:hidden;transition:height .5s cubic-bezier(.2,.9,.25,1.04),visibility .42s,transform .42s var(--ease);overflow:hidden}
.mm-root #sheet.on{visibility:visible}
.mm-root #sheet.drag{transition:none}
.mm-root .grabzone{flex:none;touch-action:none;cursor:grab;position:relative}
.mm-root .grab{display:flex;justify-content:center;padding:9px 0 3px}
.mm-root .grab span{width:40px;height:4px;border-radius:3px;background:rgba(190,205,240,.38)}
.mm-root .shead{position:relative;display:flex;align-items:center;gap:14px;padding:6px 14px 14px 20px}
.mm-root .shead::before{content:"";position:absolute;left:-30px;top:-50px;width:300px;height:170px;background:radial-gradient(closest-side,color-mix(in srgb,var(--kc) 40%,transparent),color-mix(in srgb,var(--kc) 10%,transparent) 55%,transparent);pointer-events:none}
.mm-root .sglyph{position:relative;flex:none;width:46px;height:46px;border-radius:50%;display:grid;place-items:center;color:var(--kc);background:radial-gradient(circle,color-mix(in srgb,var(--kc) 38%,transparent),transparent 70%)}
.mm-root .sglyph svg.ic{width:24px;height:24px}
.mm-root .shead .tx{position:relative;flex:1;min-width:0}
.mm-root .kind{margin:0;font-size:11px;letter-spacing:.14em;text-transform:uppercase;color:color-mix(in srgb,var(--kc) 70%,#fff)}
.mm-root #sheet h2{margin:1px 0 1px;font-size:22px;font-weight:600;line-height:1.2;text-shadow:0 0 24px color-mix(in srgb,var(--kc) 55%,transparent)}
.mm-root .meta{margin:0;font-size:12.5px;color:var(--muted)}
.mm-root .xb{position:relative;flex:none;width:44px;height:44px;border-radius:50%;display:grid;place-items:center;color:var(--muted);background:rgba(157,180,245,.08)}
.mm-root .xb:hover{color:#fff;background:rgba(157,180,245,.16)}
.mm-root #sbody{flex:1;min-height:0;overflow:auto;padding:0 20px calc(20px + env(safe-area-inset-bottom));overscroll-behavior:contain}
.mm-root #sheet.peek #sbody{overflow:hidden}
.mm-root #sbody h3{display:flex;align-items:center;gap:10px;margin:20px 0 4px;font-size:11px;font-weight:600;letter-spacing:.16em;text-transform:uppercase;color:var(--quiet)}
.mm-root #sbody h3::after{content:"";flex:1;height:1px;background:linear-gradient(90deg,var(--edge),transparent)}
.mm-root #sbody h3 b{font-weight:600;color:var(--accent);letter-spacing:.06em}
.mm-root #sbody ul{list-style:none;margin:0;padding:0}
.mm-root .fact{padding:9px 0 9px 14px;border-left:1px solid var(--edge);margin-left:3px;position:relative}
.mm-root .fact::before{content:"";position:absolute;left:-3px;top:17px;width:5px;height:5px;border-radius:50%;background:var(--kc);opacity:.8}
.mm-root .fact.soft::before{background:transparent;border:1px solid var(--warm)}
.mm-root .fact p{margin:0;font-size:15px;line-height:1.42}
.mm-root .fact small{display:block;margin-top:2px;font-size:12.5px;color:var(--muted)}
.mm-root .fact .soft{color:var(--warm);font-style:italic}
.mm-root .rel{display:flex;align-items:center;gap:12px;width:100%;min-height:58px;text-align:left;padding:8px 6px;border-radius:14px}
.mm-root .rel:hover,.mm-root .rel:focus-visible{background:rgba(157,180,245,.09)}
.mm-root .rel .rl{flex:1;min-width:0;display:flex;flex-direction:column}
.mm-root .rel strong{font-size:15px;font-weight:600}
.mm-root .rel .rs{font-size:12.5px;color:var(--muted)}
.mm-root .rel .tag{flex:none;font-size:11px;color:var(--muted);border:1px solid var(--edge);border-radius:99px;padding:2px 9px;white-space:nowrap}
.mm-root .rel .tag.soft{color:var(--warm);border-style:dashed;border-color:rgba(220,202,160,.4)}
.mm-root .rel .tag.ended{opacity:.7}
.mm-root .meta2{margin:8px 0 0;font-size:14px;color:var(--quiet)}
.mm-root .also{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin:14px 0 2px}
.mm-root .also span{font-size:11px;font-weight:600;letter-spacing:.16em;text-transform:uppercase;color:var(--quiet);margin-right:2px}
.mm-root .chip{min-height:36px;padding:0 14px;border-radius:18px;border:1px solid var(--edge2);background:rgba(157,180,245,.08);font-size:13px;color:var(--accent-strong)}
.mm-root .chip:hover,.mm-root .chip:focus-visible{background:rgba(157,180,245,.2)}
.mm-root .loadmore{min-height:36px;margin:6px 0 0;padding:0 14px;border-radius:18px;border:1px solid var(--edge2);font-size:13px;color:var(--accent-strong);display:block}
.mm-root .loadmore:hover,.mm-root .loadmore:focus-visible{background:rgba(157,180,245,.16)}
.mm-root .fact small.when{color:var(--accent-strong)}
.mm-root .fact small.over{color:var(--quiet);font-style:italic}
.mm-root .fact.past p{color:var(--muted)}
.mm-root .fact.past::before{opacity:.35}
.mm-root #more{position:fixed;z-index:6;min-width:44px;height:44px;padding:0 6px;background:none;opacity:0;transform:translateY(10px);visibility:hidden;pointer-events:none;transition:opacity .35s var(--ease) .35s,transform .45s var(--ease) .35s,visibility 0s .8s}
.mm-root #more span{display:flex;align-items:center;gap:6px;height:32px;padding:0 14px;border-radius:16px;background:rgba(14,21,38,.72);border:1px solid var(--edge2);font-size:12.5px;font-weight:600;color:var(--accent-strong);backdrop-filter:blur(8px)}
.mm-root #more:hover span{background:rgba(157,180,245,.18)}
.mm-root #more.on{opacity:1;transform:none;visibility:visible;pointer-events:auto;transition:opacity .4s var(--ease) .55s,transform .5s var(--ease) .55s,visibility 0s}
.mm-root #list{position:fixed;inset:0;z-index:50;overflow:hidden auto;transform:scale(1.015);background:radial-gradient(120% 70% at 50% 0,#17213c 0,#0a1020 62%);padding:calc(env(safe-area-inset-top) + 8px) 18px calc(30px + env(safe-area-inset-bottom));opacity:0;transition:opacity .28s var(--ease),transform .4s var(--ease)}
.mm-root #list.on{opacity:1;transform:none}
.mm-root .list-head{position:sticky;top:-8px;z-index:2;display:flex;align-items:center;justify-content:space-between;gap:8px;padding:10px 0 10px}
/* The list scrolls under this header: it repeats the sheet's own background, edge to edge, so that no box shows behind the title. */
.mm-root .list-head::before{content:"";position:absolute;z-index:-1;left:50%;top:-8px;bottom:-10px;width:100vw;margin-left:-50vw;background:radial-gradient(120% 70vh at 50% 0,#17213c 0,#0a1020 62%);-webkit-mask-image:linear-gradient(#000 80%,transparent);mask-image:linear-gradient(#000 80%,transparent);pointer-events:none}
.mm-root .list-head h2{margin:0;font-size:22px;font-weight:600}
.mm-root .list-head small{display:block;font-size:12.5px;font-weight:400;color:var(--quiet);margin-top:2px}
.mm-root #list h3{display:flex;align-items:center;gap:8px;margin:22px 0 6px;font-size:11px;letter-spacing:.16em;color:var(--accent-strong);text-transform:uppercase}
.mm-root #list h3::after{content:"";flex:1;height:1px;background:linear-gradient(90deg,var(--edge),transparent)}
.mm-root #list ul{list-style:none;margin:0;padding:0}
.mm-root #list li button{display:flex;align-items:center;gap:12px;width:100%;min-height:54px;text-align:left;padding:6px 6px;border-radius:14px}
.mm-root #list li button:hover,.mm-root #list li button:focus-visible{background:rgba(157,180,245,.09)}
.mm-root .li-name{font-size:15px;flex:1;min-width:0}
.mm-root .li-meta{font-size:12.5px;color:var(--quiet);text-align:right;white-space:nowrap}
.mm-root .lg{margin:26px 0 0;padding:14px 16px;font-size:12.5px;color:var(--muted);border:1px solid var(--edge);border-radius:18px;background:rgba(16,24,42,.5)}
.mm-root .lg p{margin:8px 0 0;line-height:1.45}
.mm-root .lg .row{display:flex;align-items:center;gap:10px;margin-top:8px}
.mm-root .ln{display:inline-block;width:34px;height:0;border-top:1.5px solid #c8d4f2}
.mm-root .ln.unsure{border-top:2px dotted #c8d4f2;opacity:.8}
.mm-root .ln.rep{opacity:.5}
.mm-root .ln.ended{border-top-color:#6f86b8;opacity:.5}
.mm-root .ln.plan{border-top-style:dashed;border-top-color:#f3dfae}
.mm-root .leg-stars{display:flex;gap:14px;align-items:center;margin-top:8px}
.mm-root .leg-stars i{display:block;border-radius:50%;background:radial-gradient(circle,#fff 0 18%,#b9a8ff 34%,rgba(185,168,255,.15) 62%,transparent 70%)}
@media (min-width:760px){
.mm-root #sheet{top:0;left:auto;right:0;bottom:0;width:390px;height:auto!important;border-radius:0;border-top:0;border-left:1px solid var(--edge2);transform:translateX(105%);transition:transform .42s var(--ease),visibility .42s}
.mm-root #sheet.on{transform:none}
.mm-root .grab{display:none}
.mm-root .shead{padding-top:max(22px,env(safe-area-inset-top))}
.mm-root.sheet-open #pill,.mm-root.sheet-open #tl,.mm-root.sheet-open #hint,.mm-root.sheet-open #res{left:calc((100vw - 390px)/2)}
.mm-root.sheet-mid #pill,.mm-root.sheet-full #pill{opacity:1;pointer-events:auto;transform:translateX(-50%)}
.mm-root.sheet-mid #tl,.mm-root.sheet-full #tl{opacity:0}
.mm-root.sheet-mid #tl.on,.mm-root.sheet-full #tl.on{opacity:1;pointer-events:auto}
.mm-root.sheet-open #reset{opacity:.9;right:462px;pointer-events:auto}
.mm-root #list{padding-left:max(18px,calc(50% - 380px));padding-right:max(18px,calc(50% - 380px))}
}
@media (prefers-reduced-motion:reduce){
.mm-root,.mm-root *{transition-duration:.01ms!important;transition-delay:0s!important}
}
.mm-root button{transition:transform .35s var(--ease),background .25s,color .25s,opacity .25s}
.mm-root button:active{transform:scale(.94);transition-duration:.07s,.1s,.1s,.1s}
.mm-root .pb:active{background:rgba(157,180,245,.28);color:#fff}
.mm-root .rel:active,.mm-root #res button:active,.mm-root #list li button:active{transform:scale(.985);background:rgba(157,180,245,.18)}
.mm-root #tlNow:active{background:rgba(157,180,245,.2)}
.mm-root #more:active{transform:scale(.94)}
.mm-root #more:active span{background:rgba(157,180,245,.3)}
.mm-root #tlr::-webkit-slider-thumb{transition:transform .25s var(--ease),box-shadow .25s}
.mm-root #tlr:active::-webkit-slider-thumb{transform:scale(1.3);box-shadow:0 0 22px 5px rgba(157,180,245,.7)}
.mm-root #tlLbl{display:inline-block}
.mm-root #tlLbl.tick{animation:mm-tick .28s var(--ease)}
@keyframes mm-tick{from{opacity:.45;transform:translateY(5px)}to{opacity:1;transform:none}}
@keyframes mm-rise{from{opacity:0;transform:translateY(10px)}to{opacity:1;transform:none}}
@keyframes mm-fadein{from{opacity:0}to{opacity:1}}
@keyframes mm-pillin{from{opacity:0;transform:translateX(-50%) translateY(16px)}to{opacity:1;transform:translateX(-50%)}}
.mm-root #sbody.anim h3,.mm-root #sbody.anim li,.mm-root #sbody.anim .meta2{animation:mm-rise .42s var(--ease) both;animation-delay:calc(.12s + var(--i,0)*34ms)}
.mm-root #sheet.anim .shead{animation:mm-fadein .35s var(--ease) both}
.mm-root #list.on .st:not(h3),.mm-root #list.on .lg{animation:mm-rise .45s var(--ease) both;animation-delay:calc(.08s + var(--i,0)*24ms)}
.mm-root #list.on h3.st{animation:mm-fadein .5s ease both;animation-delay:calc(.06s + var(--i,0)*24ms)}
.mm-root #res.in button,.mm-root #res.in .none{animation:mm-rise .3s var(--ease) both;animation-delay:calc(var(--i,0)*40ms)}
.mm-root #res.in{animation:mm-rise .3s var(--ease)}
.mm-root .sbox{animation:mm-fadein .3s ease .08s both}
.mm-root #pill{animation:mm-pillin .8s var(--ease) 1.5s backwards}
.mm-root #reset{position:fixed;z-index:6;top:calc(env(safe-area-inset-top) + 6px);right:66px;height:44px;padding:0 4px;background:none;opacity:0;transform:translateY(-8px);visibility:hidden;pointer-events:none;transition:opacity .4s var(--ease),transform .5s var(--ease),visibility 0s .5s}
.mm-root #reset span{display:flex;align-items:center;gap:6px;height:30px;padding:0 12px 0 9px;border-radius:15px;background:rgba(14,21,38,.5);border:1px solid var(--edge);font-size:12.5px;color:var(--muted);backdrop-filter:blur(8px);-webkit-backdrop-filter:blur(8px)}
.mm-root #reset svg.ic{width:15px;height:15px}
.mm-root #reset.on{opacity:.9;transform:none;visibility:visible;pointer-events:auto;transition:opacity .4s var(--ease),transform .5s var(--ease),visibility 0s}
.mm-root.sheet-open #reset{opacity:0;pointer-events:none}

.mm-root #probe{position:absolute;left:0;top:0;width:0;height:0;visibility:hidden;pointer-events:none;padding:env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left)}
.mm-root .mm-close{position:fixed;z-index:35;top:calc(env(safe-area-inset-top) + 6px);right:10px;width:44px;height:44px;border-radius:50%;display:grid;place-items:center;color:var(--muted);background:rgba(157,180,245,.08)}
.mm-root .mm-close:hover{color:#fff;background:rgba(157,180,245,.16)}
.mm-root.sheet-open .mm-close{opacity:0;pointer-events:none}
.mm-root .mm-truncated{position:fixed;z-index:3;top:calc(env(safe-area-inset-top) + 30px);left:18px;margin:0;font-size:12px;color:var(--muted);pointer-events:none}
.mm-root .mm-state{position:absolute;inset:0;z-index:20;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:14px;color:var(--muted);font-size:14px;text-align:center;padding:24px;background:var(--canvas)}
.mm-root .mm-state p{margin:0}
.mm-root .mm-wait{width:6px;height:6px;border-radius:50%;background:var(--warm);box-shadow:0 0 14px 4px rgba(157,180,245,.45);animation:mm-breathe 2.4s ease-in-out infinite}
@keyframes mm-breathe{50%{opacity:.25;transform:scale(.7)}}
.mm-root .mm-retry{height:40px;padding:0 18px;border-radius:20px;border:1px solid var(--edge2);color:var(--accent-strong)}
.mm-root:not([data-state="ready"]) :is(#gl,#txt,#pill,#tl,#sheet,#list,#more,#reset,#hint,#res,#whisper){display:none}
.mm-root #list li .fact.plain,.mm-root #list .fact{border-left:1px solid var(--edge);margin-left:3px;padding:9px 0 9px 14px;position:relative;list-style:none}
.mm-root #list .fact p{margin:0;font-size:15px;line-height:1.42}
.mm-root #list .fact small{display:block;margin-top:2px;font-size:12.5px;color:var(--muted)}
.mm-root #list .fact::before{content:"";position:absolute;left:-3px;top:17px;width:5px;height:5px;border-radius:50%;background:#8fa0c4;opacity:.8}
.mm-root #list ul{list-style:none;margin:0;padding:0;content-visibility:auto;contain-intrinsic-size:auto 400px}
.mm-root #list h3 b{font-weight:600;color:var(--accent);letter-spacing:.06em}
</style>
