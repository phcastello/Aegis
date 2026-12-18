<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { computed, defineAsyncComponent, nextTick, onMounted, ref, watch } from 'vue';
import { placesApi, locationApi, dateLabel, type Place, type Circle, type MapConfig, type SearchResult, type LocationPermissions, type LocationObservation } from '../services/domains';
import { suggestedMonitoringPadding, previewMonitoringEnvelope, placeAreaLabel, proximityNeedsApproval, inheritedPlaceCircles } from '../services/monitoringEnvelope';
import { placeTreeRows } from '../services/placeTree';
import type { Platform } from '../services/runtime';
import { useLocationPermissionRefresh } from '../composables/useLocationPermissionRefresh';
import { useForegroundReload } from '../composables/useForegroundReload';
const PlaceMap = defineAsyncComponent(() => import('./PlaceMap.vue'));
const props = defineProps<{ platform: Platform }>();
const emit = defineEmits<{ dirty: [value: boolean] }>();
const places = ref<Place[]>([]); const busy = ref(false); const error = ref<string | null>(null); const notice = ref<string | null>(null); const loaded = ref(false);
const editing = ref(false); const target = ref<Place | null>(null); const name = ref(''); const type = ref<Place['type']>('property'); const parentId = ref<string | null>(null); const aliases = ref(''); const circles = ref<Circle[]>([]);
const mapConfig = ref<MapConfig>({ tileUrl: null, attribution: '', geocodingConfigured: false }); const query = ref(''); const searchResults = ref<SearchResult[]>([]); const searchBusy = ref(false); const searchMessage = ref<string | null>(null); const searchError = ref(false);
const mapCenter = ref<{ latitude: number; longitude: number } | null>(null); const areaConfirmed = ref(false); const deleteTarget = ref<Place | null>(null); const permissions = ref<LocationPermissions | null>(null);
const currentPosition = ref<LocationObservation | null>(null); const locationBusy = ref(false); const locationMessage = ref<string | null>(null); const locationError = ref(false);
const panel = ref<HTMLElement | null>(null); const editor = ref<HTMLFormElement | null>(null); const nameInput = ref<HTMLInputElement | null>(null); const discard = ref(false);
const baseline = ref(''); const resultPlaceId = ref<string | null>(null); let originPlaceId: string | null = null;
const mapDraftDirty = ref(false);
const proximityEnabled = ref(false); const proximityPadding = ref(150); const proximityConfirmed = ref(false);
const inheritedCircles = computed(() => circles.value.length ? [] : inheritedPlaceCircles(places.value, parentId.value));
const realCircles = computed(() => circles.value.length ? circles.value : inheritedCircles.value);
const monitoringCircles = computed(() => previewMonitoringEnvelope(realCircles.value, proximityEnabled.value, proximityPadding.value));
const proximityChanged = computed(() => proximityEnabled.value !== (target.value?.monitoringEnvelope?.enabled ?? false) ||
  (proximityEnabled.value && proximityPadding.value !== (target.value?.monitoringEnvelope?.paddingMeters ?? suggestedMonitoringPadding(target.value?.circles ?? []))));
watch(realCircles, () => { proximityConfirmed.value = false; }, { deep: true, flush: 'sync' });
watch([proximityEnabled, proximityPadding], () => { proximityConfirmed.value = false; }, { flush: 'sync' });
useLocationPermissionRefresh(props.platform, permissions);
const typeLabels: Record<Place['type'], string> = { property: 'Propriedade', room: 'Cômodo', outdoor: 'Área externa', other: 'Outro lugar' };
const typeIcons = { property: 'home', room: 'door', outdoor: 'tree', other: 'map-pin' } as const;
function snapshot() { return JSON.stringify({ name: name.value.trim(), type: type.value, parentId: parentId.value, aliases: [...new Set(aliases.value.split(',').map(alias => alias.trim()).filter(Boolean))], circles: circles.value, proximityEnabled: proximityEnabled.value, proximityPadding: proximityPadding.value }); }
const dirty = computed(() => editing.value && (mapDraftDirty.value || snapshot() !== baseline.value));
watch(dirty, value => emit('dirty', value));
watch(circles, () => { areaConfirmed.value = false; proximityConfirmed.value = false; }, { deep: true, flush: 'sync' });
const orderedPlaces = computed(() => placeTreeRows(places.value));
const parentOptions = computed(() => {
  const excluded = new Set<string>(target.value ? [target.value.id] : []); let changed = true;
  while (changed) { changed = false; places.value.forEach(place => { if (place.parentId && excluded.has(place.parentId) && !excluded.has(place.id)) { excluded.add(place.id); changed = true; } }); }
  return orderedPlaces.value.filter(item => !excluded.has(item.place.id));
});
async function load() { const result = await placesApi<Place[] | { places: Place[] }>('list'); places.value = Array.isArray(result) ? result : result.places; loaded.value = true; }
async function showError(message: string) { error.value = message; await nextTick(); if (editing.value) editor.value?.querySelector('[data-place-error]')?.scrollIntoView({ block: 'nearest' }); }
async function operation(action: () => Promise<unknown>) { if (busy.value) return; busy.value = true; error.value = null; notice.value = null; try { await action(); } catch { await showError('Não foi possível concluir. Confira a conexão e tente novamente. Se o lugar mudou em outro dispositivo, reabra sua versão atual antes de salvar. Suas mudanças continuam neste formulário.'); } finally { busy.value = false; } }
useForegroundReload(() => { if (!editing.value && !busy.value) void operation(load); });
onMounted(() => { void operation(async () => { await load(); try { mapConfig.value = await placesApi<MapConfig>('config'); } catch { /* Saved places remain available without maps. */ } if (props.platform === 'android') { try { permissions.value = await locationApi<LocationPermissions>('permissions'); } catch { /* Optional native location. */ } } }); });
async function open(place?: Place) {
  originPlaceId = place?.id ?? null; target.value = place ?? null; name.value = place?.name ?? ''; type.value = place?.type ?? 'property'; parentId.value = place?.parentId ?? null; aliases.value = place?.aliases.join(', ') ?? ''; circles.value = place ? place.circles.map(circle => ({ ...circle })) : [];
  proximityEnabled.value = place?.monitoringEnvelope?.enabled ?? false;
  proximityPadding.value = place?.monitoringEnvelope?.paddingMeters ?? suggestedMonitoringPadding(realCircles.value);
  proximityConfirmed.value = !!place?.monitoringEnvelope?.approvedAt && !place?.monitoringEnvelope?.approvalRequired;
  mapCenter.value = null; currentPosition.value = null; areaConfirmed.value = !!place?.circles.length; query.value = ''; searchResults.value = []; searchMessage.value = null; locationMessage.value = null; error.value = null; notice.value = null; resultPlaceId.value = null; discard.value = false; deleteTarget.value = null;
  mapDraftDirty.value = false; baseline.value = snapshot(); editing.value = true;
  await nextTick(); editor.value?.scrollIntoView({ block: 'start' }); nameInput.value?.focus({ preventScroll: true });
}
async function returnToList(id = originPlaceId) {
  editing.value = false; discard.value = false; deleteTarget.value = null; await nextTick();
  const button = id ? Array.from(panel.value?.querySelectorAll<HTMLButtonElement>('[data-edit-place]') ?? []).find(item => item.dataset.editPlace === id) : panel.value?.querySelector<HTMLButtonElement>('[data-new-place]');
  button?.scrollIntoView({ block: 'nearest' });
  if (notice.value && resultPlaceId.value === id) button?.closest('article')?.querySelector('[role="status"]')?.scrollIntoView({ block: 'nearest' });
  button?.focus({ preventScroll: true });
}
async function cancel() {
  if (busy.value) return;
  if (!dirty.value) { await returnToList(); return; }
  discard.value = true; await nextTick(); editor.value?.querySelector<HTMLButtonElement>('[data-place-discard] button')?.focus({ preventScroll: true });
}
function requestBack() { if (!editing.value) return false; if (busy.value) return true; if (discard.value) discard.value = false; else void cancel(); return true; }
defineExpose({ requestBack });
async function save() {
  if (!name.value.trim()) return;
  if (circles.value.length && !areaConfirmed.value) { await showError('Confirme a área escolhida no mapa antes de salvar.'); return; }
  if (proximityChanged.value && !proximityConfirmed.value) { await showError('Confirme a alteração da detecção de proximidade antes de salvar.'); return; }
  if (proximityEnabled.value && (!Number.isFinite(proximityPadding.value) || proximityPadding.value < 50 || proximityPadding.value > 1000)) { await showError('Use uma extensão de proximidade entre 50 m e 1 km.'); return; }
  let savedSuccessfully = false;
  await operation(async () => {
    const { proximityEnabled: _enabled, proximityPadding: _padding, ...realPlace } = JSON.parse(snapshot());
    const approveEnvelope = proximityChanged.value || (proximityEnabled.value && proximityConfirmed.value &&
      (target.value?.monitoringEnvelope?.approvalRequired || JSON.stringify(circles.value) !== JSON.stringify(target.value?.circles) || parentId.value !== target.value?.parentId));
    const payload = { ...realPlace, ...(target.value ? { expectedRevision: target.value.revision } : {}),
      ...(approveEnvelope ? { monitoringEnvelope: { enabled: proximityEnabled.value, paddingMeters: proximityPadding.value, confirmed: proximityConfirmed.value, expectedRevision: target.value?.monitoringEnvelope?.revision ?? 0 } } : {}) };
    const saved = await placesApi<Place>(target.value ? 'update' : 'create', payload, target.value?.id);
    resultPlaceId.value = saved?.id ?? target.value?.id ?? null; baseline.value = snapshot();
    savedSuccessfully = true;
    try { await load(); notice.value = 'Lugar salvo.'; }
    catch {
      // The write was accepted. Keep its returned place and close the editor so a
      // failed list refresh cannot turn a retry into a duplicate create.
      if (saved?.id) {
        const accepted = { ...target.value, ...payload, ...saved } as Place;
        places.value = [...places.value.filter(place => place.id !== saved.id), accepted];
      }
      notice.value = 'Lugar salvo; não foi possível atualizar a lista. Atualize quando a conexão voltar.';
    }
  });
  if (savedSuccessfully) await returnToList(resultPlaceId.value);
}
async function search() {
  if (searchBusy.value || !query.value.trim()) return; searchBusy.value = true; searchMessage.value = null; locationMessage.value = null; searchResults.value = []; searchError.value = false;
  try { const result = await placesApi<{ configured: boolean; results: SearchResult[] }>('search', { query: query.value.trim() }); searchResults.value = result.results;
    if (!result.configured) { searchError.value = true; searchMessage.value = 'Busca de endereços não configurada no servidor.'; }
    else searchMessage.value = result.results.length ? 'Escolha um endereço para vê-lo no mapa. A área permanece igual.' : 'Nenhum resultado. Tente um endereço mais completo.';
  } catch { searchError.value = true; searchMessage.value = 'A busca não está disponível agora. Tente novamente.'; }
  finally { searchBusy.value = false; }
}
function choosePoint(point: SearchResult) { mapCenter.value = { latitude: point.latitude, longitude: point.longitude }; searchResults.value = []; searchError.value = false; searchMessage.value = 'Endereço mostrado no mapa; a área foi preservada.'; }
async function current() {
  if (locationBusy.value) return; locationBusy.value = true; locationMessage.value = null; searchMessage.value = null; searchResults.value = []; locationError.value = false;
  try {
    const response = await locationApi<LocationObservation | { observation: LocationObservation } | { latest: LocationObservation | null; status?: string }>('current');
    const point = 'observation' in response ? response.observation : 'latest' in response ? response.latest : response;
    if (!point || !Number.isFinite(point.latitude) || !Number.isFinite(point.longitude)) { currentPosition.value = null; locationError.value = true; locationMessage.value = 'Localização indisponível. Confira os serviços e as permissões do celular e tente novamente.'; return; }
    currentPosition.value = { ...point }; mapCenter.value = { latitude: point.latitude, longitude: point.longitude };
    const ageSeconds = point.ageSeconds ?? Math.max(0, (Date.now() - new Date(point.capturedAt).getTime()) / 1000);
    const previous = !Number.isFinite(ageSeconds) || ageSeconds > 120 || ('status' in response && ['pending', 'source_unreachable'].includes(response.status ?? ''));
    locationError.value = previous;
    locationMessage.value = previous ? `Última posição disponível${Number.isFinite(ageSeconds) ? `, de ${Math.ceil(ageSeconds / 60)} min atrás` : ''}. Sem leitura nova; a área foi preservada.` : 'Posição em verde; a área foi preservada.';
  } catch { currentPosition.value = null; locationError.value = true; locationMessage.value = 'Localização indisponível. Confira os serviços e as permissões do celular e tente novamente.'; }
  finally { locationBusy.value = false; }
}
async function permission() { await operation(async () => { await locationApi('requestPermission', { background: false, precise: true }); permissions.value = await locationApi<LocationPermissions>('permissions'); }); }
async function remove() { if (!deleteTarget.value) return; const item = deleteTarget.value; let removed = false; await operation(async () => { await placesApi('remove', { expectedRevision: item.revision }, item.id); removed = true; deleteTarget.value = null; resultPlaceId.value = null; await load(); notice.value = 'Lugar removido.'; }); if (removed) await returnToList(null); }
</script>
<template>
  <section ref="panel" aria-labelledby="places-title">
    <div class="settings-section-header place-header"><h2 id="places-title">Lugares</h2>
      <template v-if="!editing">
        <button data-new-place class="settings-primary" :disabled="busy" @click="open()"><SettingsIcon name="plus" />Novo lugar</button>
      </template>
    </div>
    <template v-if="!editing">
      <p v-if="error" class="settings-error" role="alert">{{ error }}<button v-if="!busy" type="button" class="settings-primary" @click="operation(load)">Tentar novamente</button></p><p v-if="notice && !resultPlaceId" class="settings-status" role="status">{{ notice }}</p>
    </template>
    <form v-if="editing" ref="editor" :inert="busy" class="place-editor" @submit.prevent="save">
      <h3 class="place-editor-title">{{ target ? target.name : 'Novo lugar' }}</h3>
      <div class="settings-group place-group" role="group" aria-labelledby="place-identity-title"><h3 id="place-identity-title" class="settings-group-title">Identificação</h3>
        <label class="place-field"><span>Nome</span><input ref="nameInput" v-model="name" maxlength="100" required autocomplete="off" placeholder="Ex.: Casa" /></label>
        <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="home" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-type">Tipo</label></div><select id="place-type" v-model="type"><option v-for="(label,key) in typeLabels" :key="key" :value="key">{{ label }}</option></select></div>
        <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="tree" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-parent">Faz parte de</label></div><select id="place-parent" v-model="parentId"><option :value="null">Lugar independente</option><option v-for="item in parentOptions" :key="item.place.id" :value="item.place.id">{{ '— '.repeat(item.depth) }}{{ item.place.name }}</option></select></div>
        <label class="place-field"><span>Apelidos, separados por vírgula</span><input v-model="aliases" placeholder="Ex.: minha casa, residência" /></label>
      </div>
      <div v-if="type !== 'room' || circles.length" class="settings-group place-group place-location" role="group" aria-labelledby="place-area-title"><h3 id="place-area-title" class="settings-group-title">Área no mapa</h3>
        <div class="place-map-tools">
          <div class="place-search">
            <label class="place-search-field"><span class="sr-only">Buscar endereço</span><input v-model="query" :disabled="!mapConfig.geocodingConfigured || searchBusy" placeholder="Rua, número e cidade" @keydown.enter.prevent="search" /></label>
            <button type="button" class="settings-icon-button place-search-go" title="Buscar endereço" :disabled="!mapConfig.geocodingConfigured || searchBusy || !query.trim()" @click="search"><SettingsIcon name="search" /><span class="sr-only">{{ searchBusy ? 'Buscando…' : 'Buscar endereço' }}</span></button>
          </div>
          <div class="settings-toolbar"><button v-if="platform === 'android' && !permissions?.foreground" type="button" :disabled="busy" @click="permission"><SettingsIcon name="shield" />Permitir localização</button><button type="button" :disabled="locationBusy || (platform === 'android' && !permissions?.foreground)" @click="current"><SettingsIcon name="crosshair" />{{ locationBusy ? 'Localizando…' : 'Minha localização' }}</button></div>
          <small v-if="!mapConfig.geocodingConfigured">Busca indisponível. Você pode ajustar a área pelo mapa.</small>
          <p v-if="searchMessage" :class="searchError ? 'settings-error' : 'settings-status'" :role="searchError ? 'alert' : 'status'">{{ searchMessage }}</p>
          <ul v-if="searchResults.length" class="place-search-results" aria-label="Sugestões de endereço"><li v-for="(result,index) in searchResults" :key="index"><button type="button" @click="choosePoint(result)"><SettingsIcon name="map-pin" /><span><strong>{{ result.name }}</strong><small>Ver no mapa · mantém a área atual</small></span></button></li></ul>
          <p v-if="locationMessage" :class="locationError ? 'settings-error' : 'settings-status'" :role="locationError ? 'alert' : 'status'">{{ locationMessage }}</p>
          <small v-if="currentPosition">Precisão estimada: {{ Math.round(currentPosition.accuracyMeters) }} m · {{ dateLabel(currentPosition.capturedAt) }}</small>
        </div>
        <PlaceMap v-model="circles" :config="mapConfig" :center="mapCenter" :current-position="currentPosition" :monitoring-circles="monitoringCircles" :inherited-circles="inheritedCircles" @draft-dirty="mapDraftDirty = $event" />
        <small v-if="inheritedCircles.length">Área real herdada do lugar pai. Edite o pai para modificar seus círculos.</small>
        <div v-if="circles.length" class="settings-row area-confirm"><span class="settings-row-icon"><SettingsIcon name="check" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-area-confirmed">Conferi a área que representa este lugar.</label></div><input id="place-area-confirmed" v-model="areaConfirmed" type="checkbox" class="settings-switch" /></div>
      </div>
      <div v-if="type !== 'room' && realCircles.length" class="settings-group place-group" role="group" aria-labelledby="place-proximity-title">
        <h3 id="place-proximity-title" class="settings-group-title">Detecção de proximidade</h3>
        <div class="settings-row area-confirm"><span class="settings-row-icon"><SettingsIcon name="activity" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-proximity">Usar uma região de proximidade</label><span class="settings-row-subtitle">Esta área inicia a detecção. O lembrete usa a área real.</span></div><input id="place-proximity" v-model="proximityEnabled" type="checkbox" class="settings-switch" /></div>
        <div v-if="proximityEnabled" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="circle" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-padding">Extensão além de cada círculo real, em metros</label><span class="settings-row-subtitle">Área real: {{ placeAreaLabel(realCircles) }} · Proximidade: {{ placeAreaLabel(monitoringCircles) }}</span></div><input id="place-padding" v-model.number="proximityPadding" class="place-number" type="number" min="50" max="1000" required /></div>
        <div v-if="proximityEnabled || proximityChanged" class="settings-row area-confirm"><span class="settings-row-icon"><SettingsIcon name="check" /></span><div class="settings-row-text"><label class="settings-row-title" for="place-proximity-confirmed">Confiro e aprovo {{ proximityEnabled ? 'esta região de proximidade' : 'desativar a região de proximidade' }}.</label></div><input id="place-proximity-confirmed" v-model="proximityConfirmed" type="checkbox" class="settings-switch" /></div>
        <small v-if="proximityEnabled && !proximityConfirmed"><span class="settings-dot settings-dot--warn" />Após uma mudança da área real, a proximidade aguarda sua aprovação. As geofences reais continuam válidas.</small>
      </div>
      <div v-if="type === 'room' && !circles.length" class="settings-group"><div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="door" /></span><div class="settings-row-text"><span class="settings-row-title">Este cômodo usa a área do lugar pai. GPS não identifica cômodos.</span></div></div></div>
      <details class="settings-help"><summary>Saiba mais sobre lugares e precisão</summary><p>A posição do celular, marcada em verde, é uma observação separada: buscar um endereço ou usar “Minha localização” apenas move o mapa.</p><p>A precisão é uma estimativa. Economia de bateria pode limitar e atrasar observações. O histórico, os eventos nativos e leituras temporárias auxiliam a decisão, sem garantir a detecção de uma residência pequena.</p><p>Os círculos salvos definem o lugar e continuam registrados no Android. A região operacional tem identidade e aprovação independentes: ela auxilia a aproximação, sem representar uma chegada ou saída da área real.</p><p v-if="mapConfig.geocodingConfigured">Ao tocar em Buscar endereço, o texto digitado é enviado a {{ mapConfig.geocoderProvider === 'photon' ? 'Photon/Komoot, com dados do OpenStreetMap' : mapConfig.geocoderProvider || 'seu provedor de busca configurado' }}.</p></details>
      <div v-if="target" class="settings-group place-group">
        <div v-if="deleteTarget" class="place-delete-confirm" role="alertdialog" aria-label="Excluir lugar"><p>Excluir {{ target.name }}?</p><small>Lugares usados por regras ou com filhos precisam ser reorganizados antes da exclusão.</small><div class="settings-actions"><button type="button" class="settings-danger" :disabled="busy" @click="remove">Excluir lugar</button><button type="button" :disabled="busy" @click="deleteTarget = null">Cancelar</button></div></div>
        <div v-else class="settings-row"><button type="button" class="settings-danger" :disabled="busy" @click="deleteTarget = target">Excluir lugar</button></div>
      </div>
      <p v-if="error" data-place-error class="settings-error" role="alert">{{ error }}</p>
      <div class="settings-sticky-actions">
        <div v-if="discard" class="place-discard" role="alertdialog" aria-label="Descartar alterações?" data-place-discard @keydown.esc.stop.prevent="discard = false"><span>Descartar alterações?</span><button type="button" @click="discard = false">Continuar editando</button><button type="button" class="settings-danger" @click="returnToList()">Descartar</button></div>
        <template v-else><button type="button" :disabled="busy" @click="cancel"><SettingsIcon name="x" />Cancelar</button><button class="settings-primary" :disabled="busy" type="submit"><SettingsIcon name="check" />{{ busy ? 'Salvando…' : 'Salvar lugar' }}</button></template>
      </div>
    </form>
    <p v-if="!loaded && busy" role="status">Carregando lugares…</p>
    <div v-if="loaded && !places.length && !editing" class="settings-empty"><SettingsIcon name="map-pin" />Nenhum lugar cadastrado.</div>
    <div v-if="!editing && orderedPlaces.length" class="settings-group place-list">
      <article v-for="(item, index) in orderedPlaces" :key="item.place.id" class="settings-row place-row" :class="{'place-row--child': item.depth > 0, 'place-row--first': item.depth > 0 && orderedPlaces[index - 1]?.place.id === item.place.parentId}">
        <span v-for="(guide, index) in item.guides" :key="index" class="place-tree-cell" :class="{'place-tree-cell--line': guide}" aria-hidden="true"></span>
        <span v-if="item.depth > 0" class="place-tree-cell place-tree-cell--elbow" :class="{'place-tree-cell--through': !item.last, 'place-tree-cell--last': item.last}" aria-hidden="true"></span>
        <span class="settings-row-icon"><SettingsIcon :name="typeIcons[item.place.type]" /></span>
        <div class="settings-row-text"><button type="button" class="settings-row-action" :data-edit-place="item.place.id" :aria-label="`${item.place.name}, ${typeLabels[item.place.type]}${proximityNeedsApproval(item.place) ? ', aprovação pendente' : ''}`" :disabled="busy" @click="open(item.place)"><span class="settings-row-title place-row-name">{{ item.place.name }}</span><span class="settings-row-subtitle">{{ typeLabels[item.place.type] }}<span v-if="proximityNeedsApproval(item.place)" class="place-row-pending"> · aprovação pendente</span></span></button></div>
        <SettingsIcon name="chevron-right" class="place-row-chevron" aria-hidden="true" />
        <p v-if="notice && resultPlaceId === item.place.id" class="settings-status place-row-note" role="status">{{ notice }}</p>
      </article>
    </div>
    <slot v-if="!editing" name="after-list" />
  </section>
</template>
<style scoped>
.place-header { flex-wrap: wrap; }
.place-editor { display: block; min-width: 0; }
.place-editor-title { margin: 16px 0 0; font-size: 1.125rem; }
.place-group { min-width: 0; }
.place-field { display: grid; gap: 6px; color: var(--muted); font-size: .8125rem; }
.place-field input { min-width: 0; max-width: 100%; }
.place-group .settings-row > select { flex: 1 1 9rem; min-width: 0; max-width: 100%; }
.place-group .settings-row > .place-number { width: 6.5rem; max-width: 100%; }
.place-group small { display: block; }
.place-map-tools { display: grid; gap: 10px; min-width: 0; }
.place-map-tools p { margin: 0; }
.place-map-tools .settings-toolbar { margin-top: 0; }
.place-search { display: flex; align-items: center; gap: 8px; min-width: 0; }
.place-search-field { display: block; flex: 1 1 0; min-width: 0; }
.place-search .settings-icon-button.place-search-go { width: 44px; height: 44px; border-radius: var(--radius-sm); color: var(--accent-ink); background: var(--accent); }
.place-search .settings-icon-button.place-search-go:disabled { opacity: .45; }
.place-search .settings-icon-button.place-search-go:hover:not(:disabled) { color: var(--accent-ink); background: var(--accent-strong); }
/* Tree connector: one icon column per level (36 px icon + --tree-gap). The line leaves the parent icon bottom centre (x 18 px of its cell) and bends into the child icon at its vertical centre; vertical offsets are % of the row, so they follow the font. */
.place-list { --tree-gap: 12px; --tree-line: color-mix(in srgb, rgb(157 177 230) 30%, var(--surface-soft)); }
@media (max-width: 620px) { .place-list { --tree-gap: 8px; } }
.place-tree-cell { position: relative; flex: none; align-self: stretch; width: 36px; margin-block: -10px; }
/* Every segment is a border on a box with the same left edge, in one opaque colour, so segments that meet or overlap read as a single line. */
.place-tree-cell::before, .place-tree-cell::after { position: absolute; left: calc(50% - 1px); box-sizing: border-box; border: 0 solid var(--tree-line); }
.place-tree-cell--line::before { content: ""; top: -1px; bottom: -1px; border-left-width: 1.5px; }
.place-tree-cell--elbow::before { content: ""; top: -1px; bottom: calc(50% - 1px); width: calc(19px + var(--tree-gap)); border-width: 0 0 1.5px 1.5px; border-bottom-left-radius: 12px; }
.place-row--first > .place-tree-cell--elbow::before { top: calc(18px - 50%); }
.place-tree-cell--through::after { content: ""; top: calc(50% - 12px); bottom: -1px; border-left-width: 1.5px; }
.place-list > .place-row--child { flex-wrap: nowrap; border-top-color: transparent; }
.place-row { column-gap: var(--tree-gap); }
.place-row .settings-row-text { min-width: 0; }
.place-row .settings-row-title, .place-row .settings-row-subtitle { display: block; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
.place-row-pending { color: var(--warn); }
.place-row-chevron { flex: none; width: 20px; height: 20px; color: var(--muted); }
.place-delete-confirm { padding: 12px 16px; }
.place-discard { display: flex; flex: 1 1 100%; flex-wrap: wrap; align-items: center; justify-content: flex-end; gap: 8px; }
.place-discard > span { flex: 1 1 100%; color: var(--text); font-weight: 500; }
.place-row-note { flex: 1 1 100%; margin: 0; }
.place-row-note .settings-actions { margin-top: 8px; }
.place-search-results { list-style: none; margin: 0; padding: 0; border: 1px solid var(--line); border-radius: var(--radius-sm); overflow: hidden; }
.place-search-results li + li { border-top: 1px solid var(--line); }
.place-search-results button { justify-content: flex-start; width: 100%; padding-block: 10px; border: 0; border-radius: 0; text-align: left; overflow-wrap: anywhere; background: var(--surface-raised); }
.place-search-results button > span { display: grid; gap: 2px; min-width: 0; }
</style>
