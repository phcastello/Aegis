<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { invoke } from '@tauri-apps/api/core';
import { computed, onBeforeUnmount, onMounted, ref, useId } from 'vue';
import { nodeServices } from '../services/nodes';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { useForegroundReload } from '../composables/useForegroundReload';

interface Sample {
  nodeId: string;
  eventId: string;
  activatedAt: string;
  disposition: string;
  commandDisposition: string | null;
  hasPostAudio: boolean;
  humanLabel: string | null;
  commandLabel: string | null;
}
interface NodeStorage { nodeId: string; bytes: number; samples: number; quotaBlocked: boolean }
interface Page {
  samples: Sample[];
  total: number;
  nextOffset: number | null;
  bytes: number;
  maximumBytes: number;
  quotaBlocked: boolean;
  nodes: NodeStorage[];
}

const filters = [
  { value: '', label: 'Todas' },
  { value: 'unreviewed', label: 'Sem rótulos' },
  { value: 'ignored', label: 'Ignoradas pela Aegis' },
  { value: 'election_lost', label: 'Atendidas em outro dispositivo' },
  { value: 'verifier_rejected', label: 'Rejeitadas pelo detector' },
  { value: 'false_positive', label: 'Marcadas como falso positivo' },
  { value: 'correct', label: 'Marcadas como corretas' },
  { value: 'not_directed', label: 'Marcadas como fala alheia' }
];
const dispositionLabels: Record<string, string> = {
  activated: 'Ativada', election_lost: 'Outro dispositivo venceu', verifier_rejected: 'Detector rejeitou',
  unavailable: 'Não atendida', candidate: 'Candidata', accepted: 'Pedido aceito', ignored: 'Fala ignorada',
  no_speech: 'Sem fala', cancelled: 'Interação cancelada', unknown: 'Comando sem classificação'
};
const page = ref<Page | null>(null);
const filter = ref('');
const nodeId = ref('');
const offset = ref(0);
const busy = ref(false);
const error = ref('');
const notice = ref('');
const selected = ref<Sample | null>(null);
const humanLabel = ref('');
const commandLabel = ref('');
const confirmDelete = ref(false);
const nodeNames = ref<Record<string, string>>({});
const audio = ref<{ url: string; label: string } | null>(null);
const nodeFilterId = useId();
const labelFilterId = useId();
const humanLabelId = useId();
const commandLabelId = useId();
const unchanged = computed(() => Boolean(selected.value &&
  (selected.value.humanLabel ?? '') === humanLabel.value && (selected.value.commandLabel ?? '') === commandLabel.value));
let alive = true;

function size(bytes: number) {
  if (bytes === 0) return '0 MiB';
  if (bytes < 1024 * 1024) return (bytes / 1024).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + ' KiB';
  return (bytes / 1024 / 1024).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + ' MiB';
}
function name(id: string) { return nodeNames.value[id] || 'Dispositivo ' + id.slice(0, 8); }
function when(activatedAt: string) { return new Date(activatedAt).toLocaleString('pt-BR'); }
function closeAudio() {
  if (audio.value) URL.revokeObjectURL(audio.value.url);
  audio.value = null;
}
function choose(sample: Sample | null) {
  closeAudio();
  selected.value = sample;
  humanLabel.value = sample?.humanLabel ?? '';
  commandLabel.value = sample?.commandLabel ?? '';
  confirmDelete.value = false;
}
async function load(at: number) {
  const next = await invoke<Page>('node_wake_dataset', {
    request: { operation: 'list', nodeId: nodeId.value || null, filter: filter.value || null, offset: at }
  });
  if (!next.samples.length && at > 0 && next.total > 0) {
    await load(0);
    return;
  }
  page.value = next;
  offset.value = at;
  const current = selected.value;
  choose(current ? next.samples.find(item => item.nodeId === current.nodeId && item.eventId === current.eventId) ?? null : null);
}
async function perform(action: () => Promise<void>, keepMessages = false) {
  if (busy.value) return;
  busy.value = true;
  if (!keepMessages) { error.value = ''; notice.value = ''; }
  try { await action(); }
  catch (reason) { error.value = typeof reason === 'string' ? reason : 'Não foi possível consultar as amostras.'; }
  finally { busy.value = false; }
}
function refresh(at = 0) { return perform(() => load(at)); }
function play(command: boolean) {
  const sample = selected.value;
  if (!sample) return;
  return perform(async () => {
    closeAudio();
    const { wav } = await invoke<{ wav: string }>('node_wake_dataset', {
      request: { operation: 'audio', nodeId: sample.nodeId, eventId: sample.eventId, command }
    });
    if (!alive) return;
    const raw = atob(wav);
    const data = Uint8Array.from(raw, character => character.charCodeAt(0));
    audio.value = {
      url: URL.createObjectURL(new Blob([data], { type: 'audio/wav' })),
      label: command ? 'Áudio do comando' : 'Áudio da ativação'
    };
  });
}
function save() {
  const sample = selected.value;
  if (!sample) return;
  return perform(async () => {
    const updated = await invoke<Sample>('node_wake_dataset', {
      request: { operation: 'label', nodeId: sample.nodeId, eventId: sample.eventId,
        humanLabel: humanLabel.value || null, commandLabel: commandLabel.value || null }
    });
    choose(updated);
    notice.value = 'Rótulos salvos no servidor.';
    await load(offset.value);
  });
}
function remove() {
  const sample = selected.value;
  if (!sample || !confirmDelete.value) return;
  return perform(async () => {
    await invoke('node_wake_dataset', { request: { operation: 'delete', nodeId: sample.nodeId, eventId: sample.eventId } });
    choose(null);
    notice.value = 'Amostra excluída do servidor.';
    await load(offset.value);
  });
}
// Reloads the page the owner is on, keeping any message on screen.
useForegroundReload(() => { if (!busy.value && !selected.value) void perform(() => load(offset.value), true); });
onMounted(() => {
  void refresh();
  void nodeServices.list().then(nodes => {
    nodeNames.value = Object.fromEntries(nodes.map(node => [node.id, node.name]));
  }).catch(() => { /* The corpus can still be reviewed with device IDs. */ });
});
onBeforeUnmount(() => { alive = false; closeAudio(); });
</script>

<template>
  <section class="wake-review" aria-label="Acervo de amostras no servidor">
    <div v-if="page" class="settings-group">
      <h4 class="settings-group-title">Servidor</h4>
      <div class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="database" /></span>
        <div class="settings-row-text">
          <p class="settings-row-title"><strong>{{ size(page.bytes) }}</strong> de {{ size(page.maximumBytes) }} usados no servidor</p>
          <progress v-if="page.maximumBytes > 0" aria-label="Espaço ocupado no servidor"
            :max="page.maximumBytes" :value="page.bytes"></progress>
        </div>
      </div>
      <p v-if="page.quotaBlocked || page.bytes >= page.maximumBytes" role="status" class="settings-error">
        A cota do servidor bloqueou novos envios. Os dispositivos tentarão enviar as amostras quando houver espaço.
      </p>
      <ul v-if="page.nodes.length" class="wake-review-nodes">
        <li v-for="node in page.nodes" :key="node.nodeId">
          {{ name(node.nodeId) }} · {{ node.samples }} {{ node.samples === 1 ? 'amostra' : 'amostras' }} · {{ size(node.bytes) }}
          <span v-if="node.quotaBlocked"> · envio barrado pela cota</span>
        </li>
      </ul>
    </div>
    <div class="wake-review-filters">
      <div class="wake-review-choice">
        <label :for="nodeFilterId">Dispositivo</label>
        <select :id="nodeFilterId" v-model="nodeId" :disabled="busy" @change="refresh()">
          <option value="">Todos</option>
          <option v-for="node in page?.nodes ?? []" :key="node.nodeId" :value="node.nodeId">{{ name(node.nodeId) }}</option>
        </select>
      </div>
      <div class="wake-review-choice">
        <label :for="labelFilterId">Ativações</label>
        <select :id="labelFilterId" v-model="filter" :disabled="busy" @change="refresh()">
          <option v-for="item in filters" :key="item.value" :value="item.value">{{ item.label }}</option>
        </select>
      </div>
    </div>
    <p v-if="busy" role="status" class="settings-muted">Consultando o acervo…</p>
    <p v-else-if="notice" role="status" class="settings-muted">{{ notice }}</p>
    <p v-if="error" role="alert" class="settings-error">{{ error }}<button v-if="!busy" type="button" class="settings-primary" @click="refresh(offset)">Tentar novamente</button></p>
    <p v-if="page && !page.samples.length && !busy" class="settings-empty"><SettingsIcon name="search" />Nenhuma amostra para este filtro.</p>
    <div v-if="page?.samples.length" class="settings-group">
      <h4 class="settings-group-title">Amostras</h4>
      <ul class="wake-review-list">
        <li v-for="sample in page.samples" :key="sample.nodeId + sample.eventId">
          <button type="button" :aria-pressed="selected?.nodeId === sample.nodeId && selected.eventId === sample.eventId"
            :disabled="busy" @click="choose(sample)">
            <span class="settings-dot" :class="sample.humanLabel || sample.commandLabel ? 'settings-dot--ok' : 'settings-dot--off'" aria-hidden="true"></span>
            <span class="wake-review-sample">
              <span>{{ name(sample.nodeId) }} · {{ when(sample.activatedAt) }}</span>
              <small>{{ dispositionLabels[sample.disposition] || sample.disposition }}
                <template v-if="sample.commandDisposition"> · {{ dispositionLabels[sample.commandDisposition] || sample.commandDisposition }}</template>
                · {{ sample.humanLabel || sample.commandLabel ? 'Revisada' : 'Sem rótulo' }}
              </small>
            </span>
          </button>
        </li>
      </ul>
    </div>
    <div v-if="page && (offset || page.nextOffset !== null)" class="wake-review-pages" role="group" aria-label="Paginação das amostras">
      <button type="button" class="settings-quiet" :disabled="busy || offset === 0" @click="refresh(Math.max(0, offset - 24))"><SettingsIcon name="arrow-left" />Anteriores</button>
      <span class="settings-muted">{{ offset + 1 }}–{{ offset + page.samples.length }} de {{ page.total }}</span>
      <button type="button" class="settings-quiet" :disabled="busy || page.nextOffset === null" @click="refresh(page?.nextOffset ?? 0)">Próximas<SettingsIcon name="chevron-right" /></button>
    </div>
    <article v-if="selected" class="settings-group wake-review-selected">
      <h4 class="settings-group-title">Amostra de {{ when(selected.activatedAt) }}</h4>
      <div class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="play" /></span>
        <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="busy" @click="play(false)">Carregar ativação</button></div>
      </div>
      <div v-if="selected.hasPostAudio" class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="headphones" /></span>
        <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" :disabled="busy" @click="play(true)">Carregar áudio posterior</button></div>
      </div>
      <div v-if="audio" class="wake-review-audio">
        <audio :key="audio.url" :src="audio.url" :aria-label="audio.label" controls />
        <button type="button" class="settings-icon-button" title="Fechar áudio" @click="closeAudio"><SettingsIcon name="x" /><span class="sr-only">Fechar áudio</span></button>
      </div>
      <div class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="mic" /></span>
        <label class="settings-row-title" :for="humanLabelId">A palavra “Aegis” foi dita?</label>
        <select :id="humanLabelId" v-model="humanLabel" :disabled="busy">
          <option value="">Sem rótulo</option><option value="correct">Sim</option>
          <option value="false_positive">Não</option><option value="uncertain">Incerto</option>
        </select>
      </div>
      <div class="settings-row">
        <span class="settings-row-icon"><SettingsIcon name="speaker" /></span>
        <label class="settings-row-title" :for="commandLabelId">A fala era dirigida à Aegis?</label>
        <select :id="commandLabelId" v-model="commandLabel" :disabled="busy">
          <option value="">Sem rótulo</option><option value="directed">Sim</option>
          <option value="not_directed">Não</option><option value="uncertain">Incerto</option>
        </select>
      </div>
      <div class="wake-review-save"><button type="button" class="settings-primary" :disabled="busy || unchanged" @click="save"><SettingsIcon name="check" />Salvar rótulos</button></div>
      <div v-if="!confirmDelete" class="settings-row">
        <span class="settings-row-icon wake-review-danger-icon"><SettingsIcon name="trash" /></span>
        <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action wake-review-danger" :disabled="busy" @click="confirmDelete = true">Excluir desta coleção…</button></div>
      </div>
      <div v-else class="wake-review-confirm">
        <p>Excluir o áudio e os rótulos desta amostra do servidor?</p>
        <div class="settings-actions">
          <button type="button" class="settings-danger" :disabled="busy" @click="remove">Confirmar exclusão</button>
          <button type="button" :disabled="busy" @click="confirmDelete = false">Manter amostra</button>
        </div>
      </div>
    </article>
  </section>
</template>

<style scoped>
.wake-review { min-width: 0; }
.wake-review > * + * { margin-top: 16px; }
.wake-review p { margin: 0; }
.wake-review-usage progress, .wake-review progress { width: 100%; }
.wake-review-nodes { margin: 0; list-style: none; color: var(--muted); font-size: .8125rem; line-height: 1.6; }
.settings-group > .wake-review-nodes { padding: 10px 16px; }
.wake-review-filters { display: flex; align-items: flex-end; gap: 8px; }
.wake-review-choice { display: grid; flex: 1 1 0; gap: 4px; min-width: 0; color: var(--muted); font-size: .8125rem; }
.wake-review-filters select { max-width: 100%; }
.wake-review-filters .settings-icon-button { margin-bottom: 2px; }
.settings-group > .wake-review-list { margin: 0; padding: 0; list-style: none; }
.wake-review-list li + li { border-top: 1px solid var(--line); }
.wake-review-list button { display: flex; align-items: center; justify-content: flex-start; gap: 4px; width: 100%; min-height: 56px; padding: 8px 16px; border: 0; border-radius: 0; background: transparent; text-align: start; }
.wake-review-list button:hover:not(:disabled) { background: color-mix(in srgb, var(--text) 4%, transparent); }
.wake-review-list button[aria-pressed="true"] { box-shadow: inset 3px 0 0 var(--accent); background: var(--surface-raised); }
.wake-review-sample { display: grid; gap: 2px; min-width: 0; }
.wake-review-sample small { color: var(--muted); }
.wake-review-pages { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.wake-review-audio { display: flex; align-items: center; gap: 8px; }
.wake-review-audio audio { flex: 1 1 0; min-width: 0; max-width: 100%; }
.wake-review-save { display: flex; justify-content: flex-end; }
.wake-review-danger { color: var(--warn); }
.wake-review-confirm .settings-actions { margin-top: 10px; }
.settings-row-action:disabled { opacity: .5; cursor: not-allowed; }
</style>
