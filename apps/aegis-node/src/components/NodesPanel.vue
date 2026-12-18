<!-- SPDX-License-Identifier: AGPL-3.0-only
     Copyright (C) 2026 Pedro Hasson Castello
     See ADDITIONAL_TERMS.md for the attribution term. -->

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { nodeServices, notificationDiagnosticCodes, notificationServices, transportServices, type TransportStatus, type NodeView, type NotificationSettings } from '../services/nodes';
import { locationApi, placesApi, type LocationSettings, type Place, type NodeLocation } from '../services/domains';
import { useNodes } from '../composables/useNodes';
import { useForegroundReload } from '../composables/useForegroundReload';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import { mergeActionSettings } from '../services/reminderActions';
import type { Platform } from '../services/runtime';
const props = defineProps<{ platform: Platform }>();
const emit = defineEmits<{ dirty: [value: boolean] }>();
const { identity, nodes, pairingCode, busy, error, refresh, pair, rename, setEnabled, setPriority, remove, setReminders, createCode, isCurrent } = useNodes(nodeServices);
const name = ref(props.platform === 'android' ? 'Meu celular' : 'Meu PC');
const code = ref('');
const editedName = ref('');
const editingId = ref<string | null>(null);
const priorityId = ref<string | null>(null);
const priorityValue = ref(0);
const actionNodeId = ref<string | null>(null);
const reactivatedNodeId = ref<string | null>(null);
const confirmation = ref<{ id: string; action: 'disable' | 'remove'; name: string } | null>(null);
const notificationNodeId = ref<string | null>(null);
const notificationResult = ref('');
const notificationDiagnostic = ref('');
const notificationSending = ref(false);
const settings = ref<NotificationSettings>({ granted: false, pushConfigured: false, autostart: false });
const settingsBusy = ref(false);
const transport = ref<TransportStatus>({ transportState: 'offline', lastError: null });
const locations = ref<LocationSettings | null>(null);
const places = ref<Place[]>([]);
const profile = ref<NodeLocation | null>(null);
const profileBusy = ref(false);
const visibleNodes = computed(() => nodes.value.filter(node => !node.revokedAt));
const transportLabels: Record<string, string> = { online: 'Sessão conectada', offline: 'Sem sessão', connecting: 'Conectando', reconnecting: 'Reconectando' };
watch(() => !!editingId.value || !!profile.value || !!code.value || !!priorityId.value || (!['paired','disabled'].includes(identity.value.state) && name.value !== (props.platform === 'android' ? 'Meu celular' : 'Meu PC')), value => emit('dirty', value));
onMounted(() => window.addEventListener('aegis-reminder-actions-changed', loadSettings));
onUnmounted(() => window.removeEventListener('aegis-reminder-actions-changed', loadSettings));
async function loadSettings() { try { settings.value = mergeActionSettings(settings.value, await notificationServices.settings()); } catch { settings.value = mergeActionSettings(settings.value); } }
async function loadLocationSettings() {
  try { locations.value = await locationApi<LocationSettings>('settings'); } catch { locations.value = null; }
  try { const result = await placesApi<Place[] | { places: Place[] }>('list'); places.value = Array.isArray(result) ? result : result.places; } catch { places.value = []; }
}
async function updateTransport() { try { transport.value = await transportServices.status(); } catch { /* Keep the last known state. */ } }
async function reload() { actionNodeId.value = null; await refresh(); await Promise.all([updateTransport(), loadSettings(), loadLocationSettings()]); }
onMounted(() => { void reload(); });
const editing = computed(() => !!editingId.value || !!profile.value || !!code.value || !!priorityId.value || !!confirmation.value || !!notificationNodeId.value || !!actionNodeId.value);
useForegroundReload(() => { if (!editing.value && !busy.value && !settingsBusy.value && !profileBusy.value) void reload(); });
function reachability(node: NodeView) {
  if (!node.enabled) return 'Desativado';
  return node.availability === 'online' ? 'Sessão conectada' : node.availability === 'backgroundReachable' ? 'Rota de notificação disponível' : 'Sem rota conhecida';
}
function dotClass(node: NodeView) {
  if (!node.enabled) return 'settings-dot--off';
  return node.availability === 'online' ? 'settings-dot--ok' : node.availability === 'backgroundReachable' ? 'settings-dot--warn' : 'settings-dot--off';
}
const showThisDevice = computed(() => identity.value.state !== 'paired' || props.platform === 'windows' || (props.platform === 'android' && !settings.value.granted));
function configuredLocation(id: string) {
  const location = locations.value?.nodes.find(node => node.nodeId === id);
  if (location?.mode === 'fixed') return places.value.find(place => place.id === location.fixedPlaceId)?.name ?? 'Lugar fixo indisponível';
  return location?.mode === 'dynamic' ? 'Posição do celular, quando disponível' : 'Sem localização configurada';
}
async function submitPair() { await pair(name.value, code.value); if (!error.value) code.value = ''; }
async function saveName(id: string) { actionNodeId.value = id; await rename(id, editedName.value); if (!error.value) editingId.value = null; }
async function reactivate(node: NodeView) {
  if (busy.value) return;
  actionNodeId.value = node.id; reactivatedNodeId.value = null;
  await setEnabled(node.id, true);
  if (!error.value && node.platform === 'android') reactivatedNodeId.value = node.id;
}
async function confirmAction() {
  if (!confirmation.value) return;
  const pending = confirmation.value; actionNodeId.value = pending.id;
  if (pending.action === 'remove') await remove(pending.id); else await setEnabled(pending.id, false);
  if (!error.value) confirmation.value = null;
}
async function saveProfile() {
  if (!profile.value || profileBusy.value) return;
  profileBusy.value = true; error.value = null; actionNodeId.value = profile.value.nodeId;
  try { await locationApi('configureNode', profile.value); profile.value = null; await loadLocationSettings(); }
  catch { error.value = 'Não foi possível salvar a localização deste dispositivo.'; }
  finally { profileBusy.value = false; }
}
async function selectSource(id: string) {
  if (profileBusy.value) return;
  profileBusy.value = true; error.value = null; actionNodeId.value = id;
  try { await locationApi('selectSource', { sourceNodeId: id }); await loadLocationSettings(); }
  catch { error.value = 'Não foi possível selecionar o celular de localização.'; }
  finally { profileBusy.value = false; }
}
async function testNotification(id: string) {
  if (notificationSending.value) return;
  notificationNodeId.value = id; notificationSending.value = true; notificationResult.value = 'Enviando…'; notificationDiagnostic.value = '';
  try {
    const result = await notificationServices.test(id);
    const labels: Record<string, string> = { success: 'Notificação postada pelo dispositivo.', accepted: 'Pedido aceito pelo serviço de push. A postagem no aparelho ainda não foi confirmada.', duplicate: 'Esta entrega já foi recebida pelo dispositivo.', timeout: 'Sem confirmação no prazo. O resultado da entrega é desconhecido.', busy: 'O dispositivo ainda está processando esta entrega.', permission_denied: 'Permita notificações neste dispositivo.', unavailable: 'Não há uma rota utilizável agora.', no_eligible_node: 'Nenhum dispositivo elegível agora.', expired: 'O pedido expirou.', unsupported: 'Este dispositivo não oferece essa ação.' };
    notificationResult.value = labels[result.status] ?? 'Não foi possível entregar a notificação.';
    if (result.diagnosticCode && notificationDiagnosticCodes.has(result.diagnosticCode)) notificationDiagnostic.value = result.diagnosticCode;
  } catch { notificationResult.value = 'Não foi possível enviar. Confira a conexão e tente novamente.'; }
  finally { notificationSending.value = false; }
}
async function permission() { if (settingsBusy.value) return; settingsBusy.value = true; try { await notificationServices.permission(); await loadSettings(); } catch { error.value = 'Não foi possível solicitar a permissão.'; } finally { settingsBusy.value = false; } }
async function autostart(enabled: boolean) { if (settingsBusy.value) return; settingsBusy.value = true; try { await notificationServices.autostart(enabled); await loadSettings(); } catch { error.value = 'Não foi possível alterar o início automático.'; } finally { settingsBusy.value = false; } }
</script>
<template>
  <section aria-labelledby="devices-title">
    <div class="settings-section-header">
      <h2 id="devices-title">Seus dispositivos</h2>
      <button v-if="identity.state === 'paired'" type="button" class="settings-primary" :disabled="busy" @click="createCode"><SettingsIcon name="plus" />Adicionar dispositivo</button>
    </div>
    <details class="settings-help"><summary>Saiba mais</summary><p>Escolha onde receber lembretes e qual celular fornece sua localização e confirma o Wi-Fi de casa. Uma rota disponível não garante que o aparelho esteja acordado.</p></details>
    <p v-if="error && (!actionNodeId || !visibleNodes.some(node => node.id === actionNodeId))" class="settings-error" role="alert">{{ error }}<button v-if="!busy" type="button" class="settings-primary" @click="reload">Tentar novamente</button></p>
    <div v-if="pairingCode" class="settings-card"><h3>Código para o novo dispositivo</h3><p><code class="pairing-code">{{ pairingCode.code }}</code></p><small>Uso único. Expira às {{ new Date(pairingCode.expiresAt).toLocaleTimeString('pt-BR') }}.</small></div>
    <div v-if="showThisDevice" class="settings-group">
      <h3 class="settings-group-title">Este dispositivo</h3>
      <p v-if="identity.state === 'disabled'" class="settings-status"><span class="settings-dot settings-dot--off" aria-hidden="true"></span>Este dispositivo está desativado. Use outro dispositivo habilitado para reativá-lo.</p>
      <p v-if="identity.state === 'revoked'" class="settings-status"><span class="settings-dot settings-dot--error" aria-hidden="true"></span>A identidade desta instalação deixou de ser válida. Faça um novo pareamento.</p>
      <form v-if="!['paired', 'disabled'].includes(identity.state)" class="settings-form" @submit.prevent="submitPair">
        <p class="settings-muted">Digite o código gerado em outro dispositivo da Aegis. O chat continua disponível durante o pareamento.</p>
        <label>Nome deste dispositivo<input v-model="name" maxlength="100" required :disabled="busy" autocomplete="off" /></label>
        <label>Código de pareamento<input v-model="code" required :disabled="busy" autocomplete="off" autocapitalize="characters" :spellcheck="false" placeholder="XXXX-XXXX-XXXX-XXXX-XXXX-XXXX" /></label>
        <div><button type="submit" class="settings-primary" :disabled="busy"><SettingsIcon name="link" />{{ busy ? 'Pareando…' : 'Parear dispositivo' }}</button></div>
      </form>
      <div v-if="platform === 'windows'" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="power" /></span><div class="settings-row-text"><label class="settings-row-title" for="autostart">Iniciar Aegis com o Windows</label><span class="settings-row-subtitle">Permite receber lembretes no tray.</span></div><input id="autostart" type="checkbox" class="settings-switch" :checked="settings.autostart" :disabled="settingsBusy" @change="autostart(($event.target as HTMLInputElement).checked)" /></div>
      <div v-if="platform === 'android' && !settings.granted" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="bell" /></span><div class="settings-row-text"><span class="settings-row-title">Permita os lembretes no Android</span><span class="settings-row-subtitle">As notificações precisam de sua permissão para aparecer no sistema.</span></div><button type="button" :disabled="settingsBusy" @click="permission">Permitir notificações</button></div>
    </div>
    <p v-if="identity.state === 'paired' && !visibleNodes.length && !busy" class="settings-empty"><SettingsIcon name="devices" />Nenhum dispositivo na lista.</p>
    <h3 v-if="visibleNodes.length" class="settings-group-title device-list-title">Dispositivos</h3>
    <article v-for="node in visibleNodes" :key="node.id" class="settings-card device-card" :data-node-id="node.id">
      <details class="settings-expander" :open="isCurrent(node)">
        <summary>
          <span class="settings-row-icon"><SettingsIcon :name="node.platform === 'android' ? 'phone' : node.platform === 'linux' ? 'laptop' : 'monitor'" /></span>
          <span class="settings-row-text"><h3 class="settings-row-title">{{ node.name }}</h3><span class="settings-row-subtitle">{{ node.platform === 'android' ? 'Android' : node.platform === 'linux' ? 'Linux' : 'Windows' }}<span v-if="isCurrent(node)"> · Este dispositivo</span></span><span class="settings-badge device-badge"><span class="settings-dot" :class="dotClass(node)" aria-hidden="true"></span>{{ reachability(node) }}</span></span>
        </summary>
        <div class="device-body">
          <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="bell" /></span><div class="settings-row-text"><label class="settings-row-title" :for="`reminders-${node.id}`">Receber lembretes pessoais</label></div><input :id="`reminders-${node.id}`" type="checkbox" class="settings-switch" :checked="node.receiveReminders !== false" :disabled="busy" @change="actionNodeId = node.id; setReminders(node.id, ($event.target as HTMLInputElement).checked)" /></div>
          <details v-if="node.platform === 'android'" class="settings-help"><summary>Saiba mais</summary><small>Desativar o recebimento também pausa as regras geográficas deste celular. Ao reativar, retome essas regras explicitamente em Lembretes.</small></details>
          <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="devices" /></span><div class="settings-row-text"><span class="settings-row-title">Nome</span></div><button type="button" class="settings-icon-button" aria-label="Renomear" title="Renomear" :disabled="busy || !!editingId || !!profile || !!priorityId" @click="editingId = node.id; editedName = node.name"><SettingsIcon name="pencil" /></button></div>
          <form v-if="editingId === node.id" class="settings-form" @submit.prevent="saveName(node.id)"><label>Novo nome<input v-model="editedName" maxlength="100" required :disabled="busy" /></label><div class="settings-actions"><button type="submit" :disabled="busy">Salvar nome</button><button type="button" :disabled="busy" @click="editingId = null">Cancelar</button></div></form>
          <div class="settings-row"><span class="settings-row-icon"><SettingsIcon name="map-pin" /></span><div class="settings-row-text"><span class="settings-row-title">Localização</span><span class="settings-row-subtitle">{{ configuredLocation(node.id) }}</span><span v-if="locations?.latest?.nodeId === node.id && locations?.nodes.find(item => item.nodeId === node.id)?.mode === 'dynamic'" class="settings-row-subtitle">Última posição: {{ places.find(place => place.id === locations?.latest?.placeId)?.name ?? 'Lugar não identificado' }} · {{ locations?.latest?.capturedAt ? new Date(locations.latest.capturedAt).toLocaleString('pt-BR') : 'instante indisponível' }}</span></div><button type="button" class="settings-icon-button" aria-label="Localização" title="Localização" :disabled="profileBusy || !!editingId || !!profile || !!priorityId" @click="profile = { ...(locations?.nodes.find(item => item.nodeId === node.id) ?? { nodeId: node.id, mode: 'none', fixedPlaceId: null }) }"><SettingsIcon name="pencil" /></button></div>
          <form v-if="profile?.nodeId === node.id" class="settings-form" @submit.prevent="saveProfile"><label>Localização<select v-model="profile.mode"><option value="none">Sem localização</option><option value="fixed">Fixo em um lugar</option><option v-if="node.platform === 'android'" value="dynamic">Dinâmica pelo celular</option></select></label><label v-if="profile.mode === 'fixed'">Lugar<select v-model="profile.fixedPlaceId" required><option :value="null" disabled>Escolha um lugar</option><option v-for="place in places" :key="place.id" :value="place.id">{{ place.name }}</option></select></label><div class="settings-actions"><button type="submit" :disabled="profileBusy">Salvar localização</button><button type="button" @click="profile = null">Cancelar</button></div></form>
          <div v-if="locations?.sourceNodeId === node.id" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="phone" /></span><div class="settings-row-text"><span class="settings-row-title">Meu celular</span><span class="settings-row-subtitle">Meu celular para localização e Wi-Fi de casa</span></div></div>
          <div v-else-if="node.platform === 'android'" class="settings-row"><span class="settings-row-icon"><SettingsIcon name="phone" /></span><div class="settings-row-text"><span class="settings-row-title">Meu celular</span></div><button type="button" :disabled="profileBusy || !node.enabled" @click="selectSource(node.id)">Usar como meu celular</button></div>
          <div class="settings-actions"><button v-if="node.enabled" type="button" :disabled="busy" @click="reactivatedNodeId = null; confirmation = { id: node.id, name: node.name, action: 'disable' }"><SettingsIcon name="power" />Desativar</button><button v-else type="button" :disabled="busy" @click="reactivate(node)"><SettingsIcon name="power" />Reativar</button><button type="button" class="settings-danger" :disabled="busy" @click="confirmation = { id: node.id, name: node.name, action: 'remove' }"><SettingsIcon name="trash" />Remover dispositivo</button></div>
          <p v-if="reactivatedNodeId === node.id && node.enabled" class="settings-status" role="status">Dispositivo reativado. Abra a Aegis nele para reconectar. Retome as regras geográficas em Lembretes.</p>
          <p v-if="error && actionNodeId === node.id" class="settings-error" role="alert">{{ error }}</p>
          <details class="settings-expander"><summary><span class="settings-row-icon"><SettingsIcon name="activity" /></span><span class="settings-row-text"><span class="settings-row-title">Detalhes técnicos e diagnóstico</span></span></summary><dl><div><dt>ID</dt><dd><code>{{ node.id }}</code></dd></div><div><dt>App / protocolo</dt><dd>{{ node.appVersion }} / {{ node.protocolVersion }}</dd></div><div><dt>Prioridade de destino único</dt><dd>{{ node.targetPriority ?? 0 }}</dd></div><div><dt>Última observação do canal</dt><dd>{{ node.lastSeenAt ? new Date(node.lastSeenAt).toLocaleString('pt-BR') : 'Sem informação' }}</dd></div></dl><small>Capacidades implementadas: {{ node.capabilities?.map(item => `${item.name}@${item.version}`).join(', ') || 'Nenhuma informada' }}</small><p v-if="isCurrent(node)">{{ transportLabels[transport.transportState] }}<small v-if="transport.lastDiagnostic">{{ transport.lastDiagnostic.phase }} / {{ transport.lastDiagnostic.reason }}</small></p>
            <form v-if="priorityId === node.id" class="settings-form" @submit.prevent="actionNodeId = node.id; setPriority(node.id, priorityValue); priorityId = null"><label>Prioridade<input v-model.number="priorityValue" type="number" min="-1000" max="1000" required /></label><div class="settings-actions"><button :disabled="busy">Salvar prioridade</button><button type="button" @click="priorityId = null">Cancelar</button></div></form>
            <div class="settings-actions"><button :disabled="busy || !!editingId || !!profile || !!priorityId" @click="priorityId = node.id; priorityValue = node.targetPriority ?? 0">Alterar prioridade</button><button v-if="node.enabled && node.capabilities?.some(item => item.name === 'notification.show')" :disabled="busy || notificationSending" @click="testNotification(node.id)">{{ notificationSending && notificationNodeId === node.id ? 'Enviando…' : 'Testar notificação' }}</button></div><p v-if="notificationNodeId === node.id && notificationResult" role="status">{{ notificationResult }}<small v-if="notificationDiagnostic">Código: {{ notificationDiagnostic }}</small></p>
          </details>
          <div v-if="confirmation?.id === node.id" class="settings-error" role="alertdialog" aria-label="Confirmar alteração do dispositivo"><p>{{ confirmation.action === 'remove' ? 'Remover' : 'Desativar' }} {{ confirmation.name }}?</p><p>{{ confirmation.action === 'remove' ? 'A identidade será invalidada e será necessário parear novamente. O histórico dos lembretes será preservado. Regras locais de um aparelho offline só podem ser retiradas após sincronização ou expiração.' : 'O dispositivo deixará de receber novas entregas. Você poderá reativá-lo depois.' }}</p><p v-if="confirmation.action === 'disable' && node.platform === 'android'">As regras geográficas deste celular também serão pausadas; retome explicitamente em Lembretes após reativar.</p><small>Se este for o último dispositivo ativo, a recuperação exige acesso administrativo ao servidor.</small><div class="settings-actions"><button class="settings-danger" :disabled="busy" @click="confirmAction">Confirmar</button><button :disabled="busy" @click="confirmation = null">Cancelar</button></div></div>
        </div>
      </details>
    </article>
  </section>
</template>
<style scoped>
.pairing-code { user-select: all; letter-spacing: .04em; font-size: 1.05rem; }
.settings-dialog .device-list-title { margin: 24px 4px 0; }
.settings-card.device-card { padding: 0; overflow: hidden; }
.device-card > details.settings-expander { margin: 0; border: 0; border-radius: 0; background: transparent; }
.device-card > details.settings-expander > .device-body { margin: 0; }
.device-card > details.settings-expander[open] > summary { margin-bottom: 0; }
.device-card summary .settings-row-text { align-items: flex-start; }
.device-badge { margin-top: 4px; }
.device-badge .settings-dot { margin-inline-end: .45em; }
.device-body > .settings-row { border-top: 1px solid var(--line); }
.device-body > :is(form, .settings-actions, p, .settings-help, .settings-error) { margin: 0; padding: 12px 16px; border-top: 1px solid var(--line); }
.device-body > .settings-help { padding-block: 0; }
.device-body > .settings-error { margin: 12px 16px; padding: 12px 14px; border: 1px solid color-mix(in srgb, var(--warn) 40%, transparent); }
.device-body > .settings-expander { margin: 0; border-width: 1px 0 0; border-radius: 0; background: transparent; }
.device-body > .settings-expander > :not(summary) { margin-inline: 16px; }
</style>
