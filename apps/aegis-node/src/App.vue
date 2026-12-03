<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, onUnmounted, ref, watch } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import { listen, type UnlistenFn } from '@tauri-apps/api/event';
import { dismissKeyboard, hasNavigationLayer } from '@aegis/client/services/navigation';
import ChatView from '@aegis/client/views/ChatView.vue';
import SettingsShell, { type SettingsSection } from '@aegis/client/components/SettingsShell.vue';
import SettingsTrigger from '@aegis/client/components/SettingsTrigger.vue';
import AegisMark from '@aegis/client/components/AegisMark.vue';
import PersonalitySettings from './components/PersonalitySettings.vue';
import { getReleaseIdentity } from '@aegis/client/services/releaseIdentity';
import { openClientLink } from '@aegis/client/services/clientEnvironment';
import UpdateNotice from './components/UpdateNotice.vue';
import ReminderActionSync from './components/ReminderActionSync.vue';
import { actionDiagnosticsUnavailable, mergeActionSettings, pendingActionLabel } from './services/reminderActions';
import { nodeServices, notificationServices, transportServices, type IdentityStatus, type NotificationSettings } from './services/nodes';
import NodesPanel from './components/NodesPanel.vue';
import DiagnosticsPanel from './components/DiagnosticsPanel.vue';
import HandsFreeSettings from './components/HandsFreeSettings.vue';
import HomeNetworkSettings from './components/HomeNetworkSettings.vue';
import WindowsPrivateJackSettings from './components/WindowsPrivateJackSettings.vue';
import DesktopVoiceStatus from './components/DesktopVoiceStatus.vue';
import { CHECK_INTERVAL, useUpdates } from './composables/useUpdates';
import { checkUpdate } from './services/updates';
import type { RuntimeInfo } from './services/runtime';
import { readConversationChanges, type ConversationChangeSnapshot } from './services/conversationChanges';
import { remindersApi } from './services/domains';
import type { NativeSpokenReminder, SpokenReminder, SpokenReminderAdapter, SpokenReminderReadiness } from '@aegis/client/services/spokenReminders';
const RemindersPanel = defineAsyncComponent(() => import('./components/RemindersPanel.vue'));
const PlacesPanel = defineAsyncComponent(() => import('./components/PlacesPanel.vue'));
const props = defineProps<{ runtime: RuntimeInfo }>();
const releaseIdentity = computed(() => getReleaseIdentity(props.runtime.version));
const desktopVoicePlatform = computed(() => {
  const { platform } = props.runtime;
  return platform === 'windows' || platform === 'linux' ? platform : null;
});
const section = ref<SettingsSection | null>(null); const dirty = ref(false); const activity = ref(false);
const chat = ref<InstanceType<typeof ChatView> | null>(null);
const nativeVoiceActive = ref(false);
function followNativeVoiceConversation(id: string | null) {
  // Select the conversation within the existing app, never raise its window or
  // discard an independently open settings editor.
  if (!disposed) chat.value?.navigateNativeVoiceConversation(id);
}
const shell = ref<InstanceType<typeof SettingsShell> | null>(null); const focusedReminderId = ref<string | null>(null);
const remindersPanel = ref<InstanceType<typeof RemindersPanel> | null>(null); const placesPanel = ref<InstanceType<typeof PlacesPanel> | null>(null);
const actionSettings = ref<NotificationSettings | null>(null);
const pendingActions = computed(() => actionSettings.value?.pendingActions ?? 0);
const actionStatusUnavailable = computed(() => actionDiagnosticsUnavailable(actionSettings.value));
const identity = ref<IdentityStatus | null>(null); const updates = useUpdates(() => checkUpdate(props.runtime));
const spokenReminderPreference = 'aegis.reminders.spoken';
const speakReminders = ref(false);
const spokenPreferenceBusy = ref(props.runtime.platform !== 'unsupported');
const spokenPreferenceError = ref('');
type NativeReminderPreference = { enabled: boolean; configured: boolean };
async function loadSpokenReminderPreference() {
  if (props.runtime.platform === 'unsupported') return;
  try {
    let preference = await invoke<NativeReminderPreference>('node_spoken_reminders_preference');
    if (!preference.configured && localStorage.getItem(spokenReminderPreference) === 'true')
      preference = await invoke<NativeReminderPreference>('node_spoken_reminders_preference', { enabled: true });
    speakReminders.value = preference.enabled;
    localStorage.removeItem(spokenReminderPreference);
  } catch {
    spokenPreferenceError.value = 'Não foi possível carregar a preferência dos lembretes falados.';
  } finally {
    spokenPreferenceBusy.value = false;
  }
}
onMounted(() => void loadSpokenReminderPreference());
async function setSpeakReminders(enabled: boolean) {
  if (spokenPreferenceBusy.value) return;
  const previous = speakReminders.value;
  speakReminders.value = enabled;
  spokenPreferenceError.value = '';
  if (enabled && props.runtime.platform === 'android') void chat.value?.prepareReminderAudio();
  spokenPreferenceBusy.value = true;
  try {
    const preference = await invoke<NativeReminderPreference>('node_spoken_reminders_preference', { enabled });
    speakReminders.value = preference.enabled;
    localStorage.removeItem(spokenReminderPreference);
  } catch {
    speakReminders.value = previous;
    spokenPreferenceError.value = 'Não foi possível salvar a preferência dos lembretes falados.';
  } finally {
    spokenPreferenceBusy.value = false;
  }
}
const spokenReminderAdapter: SpokenReminderAdapter = {
  nativeDelivery: true,
  opportunity: () => remindersApi('spokenOpportunity'),
  readiness: privateOnly => invoke<SpokenReminderReadiness | null>('node_reminder_readiness', { privateOnly }),
  claim: readiness => remindersApi<SpokenReminder | null>('claimSpoken', readiness ?? { useReportedActivity: true }),
  apply: (reminder, action, actionId) => remindersApi('action', {
    ...action, actionId, expectedRevision: reminder.revision, generation: reminder.generation,
  }, reminder.reminderId),
};
const spokenReminders = computed(() => speakReminders.value && section.value === null &&
  identity.value?.state === 'paired' && props.runtime.platform !== 'unsupported' ? spokenReminderAdapter : undefined);
const recoveryLinkError = ref<string | null>(null);
async function openRecoveryPublication() {
  recoveryLinkError.value = null;
  try { await openClientLink('https://github.com/phcastello/Aegis/actions/workflows/aegis-native-preview.yml'); }
  catch { recoveryLinkError.value = 'Não foi possível abrir a página de publicação. Tente novamente.'; }
}
let stopReminderListener: UnlistenFn | null = null; let disposed = false;
let lastIdentityCheck = 0; let foregroundTimer: ReturnType<typeof setTimeout> | null = null;
async function refreshIdentity() { try { identity.value = await nodeServices.status(); lastIdentityCheck = Date.now(); } catch { identity.value = { state: 'pairingError', node: null, error: 'Armazenamento seguro indisponível. Abra Dispositivos para verificar.' }; } }
async function refreshPendingActions() { try { actionSettings.value = mergeActionSettings(actionSettings.value, await notificationServices.settings()); } catch { actionSettings.value = mergeActionSettings(actionSettings.value); } }
function navigate(value: SettingsSection) { dismissKeyboard(); dirty.value = false; section.value = value; }
function close() { section.value = null; dirty.value = false; void refreshIdentity(); void refreshPendingActions(); }
function foreground() {
  if (document.visibilityState !== 'visible' || foregroundTimer !== null) return;
  foregroundTimer = setTimeout(async () => { foregroundTimer = null; if (document.visibilityState !== 'visible') return; if (props.runtime.platform === 'android') { try { if (await invoke<boolean>('node_read_visibility')) conversationRecovery(); } catch { /* Next native visibility event retries. */ } } void updates.start(); try { const current = await transportServices.status(); if (current.transportState === 'offline') await transportServices.reconnect(); } catch { /* Native lifecycle also reconciles independently. */ } if (Date.now() - lastIdentityCheck > 30000) {void refreshIdentity();void refreshPendingActions();} }, 250);
}
const desktopConversationPush = ref(false);
let desktopVoiceStreamListener: UnlistenFn | undefined;
let reminderOpportunityListener: UnlistenFn | undefined;
async function subscribeReminderOpportunities() {
  if (!desktopVoicePlatform.value) return;
  try {
    const stop = await listen<NativeSpokenReminder>('aegis-desktop-reminder-spoken', event => chat.value?.acceptNativeSpokenReminder(event.payload));
    if (disposed) stop(); else reminderOpportunityListener = stop;
  } catch { /* The native visual notification still arrives. */ }
}
function androidReminderSpoken(event: Event) {
  if (!disposed && props.runtime.platform === 'android' && event instanceof CustomEvent)
    chat.value?.acceptNativeSpokenReminder(event.detail);
}
onMounted(() => {
  window.addEventListener('aegis-android-reminder-spoken', androidReminderSpoken);
  void subscribeReminderOpportunities();
});
onUnmounted(() => {
  window.removeEventListener('aegis-android-reminder-spoken', androidReminderSpoken);
  reminderOpportunityListener?.();
});
async function subscribeDesktopVoiceStream() {
  const platform = desktopVoicePlatform.value;
  if (!platform) return;
  try {
    const stop = await listen<unknown>(`aegis-${platform}-voice-chat-stream`, event => {
      if (!disposed) chat.value?.acceptNativeVoiceStream(event.payload);
    });
    if (disposed) stop(); else desktopVoiceStreamListener = stop;
  } catch { /* Older native clients still reconcile persisted conversation snapshots. */ }
}
let desktopSyncListener: UnlistenFn | undefined;
let desktopSyncRevision = 0;
async function subscribeDesktopConversationSync() {
  if (props.runtime.platform !== 'windows' && props.runtime.platform !== 'linux') return;
  try {
    const stop = await listen<unknown>('aegis-conversation-sync', event => {
      if (disposed || !event.payload || typeof event.payload !== 'object') return;
      const payload = event.payload as Record<string, unknown>;
      if (payload.kind === 'status' && typeof payload.active === 'boolean') {
        desktopSyncRevision++;
        desktopConversationPush.value = payload.active;
      } else if (payload.kind === 'changed') {
        if (payload.conversationId === null) void chat.value?.reconcileConversations(true);
        else if (typeof payload.conversationId === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(payload.conversationId))
          chat.value?.conversationChanged(payload.conversationId, false);
      }
    });
    if (disposed) { stop(); return; }
    desktopSyncListener = stop;
    // Subscribe first: a transition during this read takes precedence over the snapshot.
    const revision = desktopSyncRevision;
    const current = await transportServices.status();
    if (!disposed && revision === desktopSyncRevision)
      desktopConversationPush.value = current.transportState === 'online' && current.conversationChanges === true;
  } catch { /* Legacy runtimes or APIs continue bounded foreground reconciliation. */ }
}
let changeSnapshotBusy = false; let changeSnapshotRequested = false;
let changeRetryTimer: ReturnType<typeof setTimeout> | undefined; let changeRetry = 0;
let changeGeneration: string | null = null;
const changeRevisions = new Map<string, number>();
async function syncConversationChanges(retrying = false): Promise<void> {
  if (props.runtime.platform !== 'android' || disposed) return;
  if (!retrying) { changeRetry = 0; clearTimeout(changeRetryTimer); }
  changeSnapshotRequested = true;
  if (changeSnapshotBusy) return;
  changeSnapshotBusy = true;
  try {
    while (changeSnapshotRequested && !disposed) {
      changeSnapshotRequested = false;
      const snapshot: ConversationChangeSnapshot = await readConversationChanges();
      if (disposed) return;
      if (snapshot.generation !== changeGeneration) { if (changeGeneration !== null) { chat.value?.resetConversationChanges(); void chat.value?.reconcileConversations(); } changeGeneration = snapshot.generation; changeRevisions.clear(); }
      for (const row of snapshot.changes) {
        if (row.revision <= (changeRevisions.get(row.conversationId) ?? 0)) continue;
        chat.value?.conversationChanged(row.conversationId);
        changeRevisions.set(row.conversationId, row.revision);
      }
    }
  } catch { if (!disposed && changeRetry++ < 3) changeRetryTimer = setTimeout(() => { void syncConversationChanges(true); }, 1000); }
  finally { changeSnapshotBusy = false; }
}
function nativeConversationChanged(): void { void syncConversationChanges(); }
function androidVoiceSearchProgress(event: Event): void {
  if (!disposed && props.runtime.platform === 'android' && event instanceof CustomEvent)
    chat.value?.acceptNativeVoiceStream(event.detail);
}
function conversationRecovery(): void {
  if (props.runtime.platform !== 'android' || document.visibilityState !== 'visible') return;
  void syncConversationChanges();
  void chat.value?.reconcileConversations();
}
function nativeBack() { if (shell.value?.dismissPending()) return; if (section.value === 'reminders' && remindersPanel.value?.requestBack()) return; if (section.value === 'places' && placesPanel.value?.requestBack()) return; if (section.value) shell.value?.requestClose(); }
function consumeNativeDestination() { void invoke('node_consume_reminder_open').catch(() => undefined); }
function revealSharedDraft() {
  if (section.value && shell.value) void shell.value.requestNavigation(close);
}
onMounted(() => window.addEventListener('aegis-show-shared-draft', revealSharedDraft));
onUnmounted(() => window.removeEventListener('aegis-show-shared-draft', revealSharedDraft));
const remindersNavigation = ref(0);
const pendingDestinations = new Set<string>();
let lastDestination: { key: string; at: number } | null = null;
type ConversationDestination = { conversationId?: unknown; messageId?: unknown };
function isDestinationId(value: unknown): value is string {
  return typeof value === 'string' && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value);
}
async function showDestination(kind: 'conversation' | 'reminder', id: unknown, target?: unknown) {
  if (!isDestinationId(id)) return;
  const messageId = kind === 'conversation' && isDestinationId(target) ? target.toLowerCase() : undefined;
  const key = `${kind}:${id.toLowerCase()}:${messageId ?? ''}`;
  if (pendingDestinations.has(key) || lastDestination?.key === key && Date.now() - lastDestination.at < 1000) return;
  consumeNativeDestination();
  pendingDestinations.add(key);
  const hadUnsavedChanges = dirty.value;
  const open = () => {
    if (disposed) return;
    if (kind === 'conversation') { close(); chat.value?.openConversation(id.toLowerCase(), messageId); }
    else {
      // Discarding within the same section must also dispose of its editor.
      if (section.value === 'reminders' && hadUnsavedChanges) remindersNavigation.value++;
      focusedReminderId.value = id; navigate('reminders');
    }
  };
  try {
    if (section.value && shell.value) await shell.value.requestNavigation(open);
    else open();
  } finally {
    pendingDestinations.delete(key);
    lastDestination = { key, at: Date.now() };
  }
}
function showReminder(id: unknown) { void showDestination('reminder', id); }
function showConversation(target?: ConversationDestination) { void showDestination('conversation', target?.conversationId, target?.messageId); }
function openConversation(event: Event) { showConversation((event as CustomEvent<ConversationDestination>).detail); }
function openReminder(event: Event) { showReminder((event as CustomEvent<{reminderId?:unknown}>).detail?.reminderId); }
let stopConversationListener: (() => void) | undefined;
async function subscribeReminderOpen() {
  try {
    const stop = await listen<ConversationDestination>('aegis-conversation-open', event => showConversation(event.payload));
    if (disposed) stop(); else stopConversationListener = stop;
  } catch { /* Android DOM bridge remains available. */ }
  try {
    const stop = await listen<{ reminderId: string }>('aegis-reminder-open', event => showReminder(event.payload.reminderId));
    if (disposed) stop(); else stopReminderListener = stop;
  } catch { /* Android DOM bridge remains available. */ }
  try {
    const pending = await invoke<ConversationDestination & { reminderId?: string | null }>('node_consume_reminder_open');
    if (!disposed && pending) { showReminder(pending.reminderId); showConversation(pending); }
  } catch { /* Older runtimes have no stored deep link. */ }
}
function syncNavigation() { void invoke('node_settings_open', { open: section.value !== null || hasNavigationLayer() }).catch(() => undefined); }
watch(section, value => { syncNavigation(); if (value === 'updates') void updates.start(); });
let fedoraUpdateInterval: ReturnType<typeof setInterval> | undefined;
onMounted(() => {
  if (props.runtime.platform === 'linux') {
    fedoraUpdateInterval = setInterval(() => void updates.start(), CHECK_INTERVAL);
  }
});
onUnmounted(() => clearInterval(fedoraUpdateInterval));
onMounted(() => { window.addEventListener('aegis-navigation-layer', syncNavigation); window.addEventListener('aegis-conversation-changed', nativeConversationChanged); window.addEventListener('aegis-android-voice-chat-stream', androidVoiceSearchProgress); window.addEventListener('aegis-app-visibility', foreground); window.addEventListener('online', conversationRecovery); void syncConversationChanges(); void subscribeDesktopConversationSync(); void subscribeDesktopVoiceStream(); void subscribeReminderOpen(); void refreshIdentity(); void refreshPendingActions(); void updates.start(); document.addEventListener('visibilitychange', foreground); window.addEventListener('aegis-reminder-actions-changed', refreshPendingActions); window.addEventListener('aegis-back', nativeBack); window.addEventListener('aegis-reminder-open', openReminder); window.addEventListener('aegis-conversation-open', openConversation); });
onUnmounted(() => { window.removeEventListener('aegis-navigation-layer', syncNavigation); window.removeEventListener('aegis-conversation-changed', nativeConversationChanged); window.removeEventListener('aegis-android-voice-chat-stream', androidVoiceSearchProgress); window.removeEventListener('aegis-app-visibility', foreground); window.removeEventListener('online', conversationRecovery); disposed = true; clearTimeout(changeRetryTimer); stopReminderListener?.(); stopConversationListener?.(); desktopSyncListener?.(); desktopVoiceStreamListener?.(); document.removeEventListener('visibilitychange', foreground); window.removeEventListener('aegis-reminder-actions-changed', refreshPendingActions); window.removeEventListener('aegis-back', nativeBack); window.removeEventListener('aegis-reminder-open', openReminder); window.removeEventListener('aegis-conversation-open', openConversation); if (foregroundTimer !== null) clearTimeout(foregroundTimer); void invoke('node_settings_open', { open: false }).catch(() => undefined); });
</script>
<template>
  <ChatView ref="chat" use-primary-conversation :app-version="runtime.version" :conversation-push-active="desktopConversationPush" :native-voice-active="nativeVoiceActive" :spoken-reminders="spokenReminders" @activity-changed="activity = $event">
    <template v-if="desktopVoicePlatform" #native-voice-composer><DesktopVoiceStatus :platform="desktopVoicePlatform" @active-changed="nativeVoiceActive = $event" @conversation="followNativeVoiceConversation" /></template>
    <template #global-navigation><SettingsTrigger @click="navigate('devices')" /></template>
    <template #notice><div v-if="pendingActions || actionStatusUnavailable" class="native-node-notice" role="status"><template v-if="actionStatusUnavailable">Consulta das ações locais temporariamente indisponível. Não foi possível confirmar as pendências.<template v-if="pendingActions"> Última leitura: {{ pendingActionLabel(pendingActions) }}.</template></template><template v-else>{{ pendingActionLabel(pendingActions) }}. Adiamentos pendentes não têm horário offline garantido.</template><button @click="navigate('reminders')">Ver lembretes</button></div><div v-if="updates.visible.value && section !== 'updates'" class="native-node-notice" role="status"><span>{{ updates.update.value?.distributionKind === 'rollback' ? 'Atualização de recuperação da Aegis' : 'Atualização da Aegis' }}{{ updates.update.value ? ` ${updates.update.value.version}` : '' }}. Acompanhe em Atualizações.</span><button @click="navigate('updates')">Ver Atualizações</button></div><div v-if="identity && identity.state !== 'paired'" class="native-node-notice">{{ identity.state === 'disabled' ? 'Este dispositivo está desativado.' : identity.state === 'revoked' ? 'A identidade deixou de ser válida. Pareie este dispositivo novamente.' : 'Pareie este dispositivo para receber lembretes nativos.' }} <button @click="navigate('devices')">Abrir dispositivos</button></div></template>
  </ChatView>
  <SettingsShell ref="shell" :section="section" :dirty="dirty" @navigate="navigate" @close="close" @discard="dirty = false">
    <template #native-audio>
      <template v-if="runtime.platform !== 'unsupported' && section === 'audio'">
        <section class="hands-free-settings" aria-labelledby="spoken-reminders-title">
          <h3 id="spoken-reminders-title">Lembretes falados</h3>
          <label class="audio-preference"><input type="checkbox" :checked="speakReminders" :disabled="spokenPreferenceBusy" @change="setSpeakReminders(($event.target as HTMLInputElement).checked)" /> Anunciar lembretes neste dispositivo</label>
          <p class="settings-muted">Em casa, a Aegis tenta identificar qual aparelho você está usando. Se a escolha ficar incerta, o aviso aparece na notificação.</p>
          <p v-if="desktopVoicePlatform" class="settings-muted">O computador precisa de um fone para falar. A Aegis considera o uso do teclado, do mouse e a reprodução de mídia, mesmo com a janela fechada.</p>
          <p v-else class="settings-muted">Fora do horário de silêncio, o celular pode falar enquanto você usa outro aplicativo em casa. A tela precisa estar ligada e desbloqueada.</p>
          <p class="settings-muted">Com a Aegis em primeiro plano e o microfone autorizado, diga “ok” ou “me lembra daqui a dez minutos” depois do aviso.</p>
          <p v-if="spokenPreferenceError" class="settings-error" role="status">{{ spokenPreferenceError }}</p>
          <HomeNetworkSettings v-if="runtime.platform === 'android'" />
          <WindowsPrivateJackSettings v-if="runtime.platform === 'windows'" />
        </section>
        <HandsFreeSettings :platform="runtime.platform" />
      </template>
    </template>
    <NodesPanel v-if="section === 'devices'" :platform="runtime.platform" @dirty="dirty = $event" />
    <PersonalitySettings v-else-if="section === 'personality'" @dirty="dirty = $event" />
    <RemindersPanel v-else-if="section === 'reminders'" ref="remindersPanel" :key="remindersNavigation" :platform="runtime.platform" :focused-reminder-id="focusedReminderId" @dirty="dirty = $event" />
    <PlacesPanel v-else-if="section === 'places'" ref="placesPanel" :platform="runtime.platform" @dirty="dirty = $event" />
    <section v-else-if="section === 'updates'">
      <h2>Atualizações</h2>
      <p class="settings-muted">Versão instalada: {{ runtime.version }}. O download e a instalação precisam de sua ação.</p>
      <UpdateNotice :updates="updates" :work-active="activity" />
      <div class="settings-actions">
        <button :disabled="updates.busy.value" @click="updates.start(true)">{{ updates.state.value === 'checking' ? 'Verificando…' : 'Verificar atualizações' }}</button>
      </div>
      <p v-if="updates.checkedMessage.value" role="status">{{ updates.checkedMessage.value }}</p>
      <p v-if="updates.checkedAt.value" class="settings-muted">Última consulta: {{ new Date(updates.checkedAt.value).toLocaleString('pt-BR') }}<span v-if="updates.diagnostic.value"> · Código: {{ updates.diagnostic.value.code }}</span></p>
      <details v-if="runtime.platform !== 'linux'" class="update-recovery">
        <summary>Recuperar este Node</summary>
        <p>Uma atualização de recuperação publicada aparece acima e pode ser instalada pelo mesmo fluxo, preservando os dados deste Node.</p>
        <button :disabled="updates.busy.value" @click="updates.start(true)">Buscar atualização de recuperação</button>
        <p>Para restaurar uma versão histórica, o proprietário precisa reconstruir e aprovar uma nova distribuição de recuperação. Não instale um pacote antigo por cima da versão atual.</p>
        <button @click="openRecoveryPublication">Abrir publicação de recuperação</button>
        <p v-if="recoveryLinkError" role="alert">{{ recoveryLinkError }}</p>
        <p class="settings-muted">Se a Aegis não iniciar, instale por cima o instalador oficial da recuperação publicada, sem desinstalar ou apagar os dados. Consulte o procedimento de recuperação na documentação de distribuição.</p>
      </details>
      <details v-if="runtime.platform === 'android'">
        <summary>Downloads antigos do navegador</summary>
        <p>APKs baixados anteriormente pelo navegador continuam na pasta Downloads. Você pode removê-los uma vez pelo gerenciador de arquivos do Android. A Aegis não procura nem apaga arquivos pessoais nessa pasta.</p>
      </details>
    </section>
    <section v-else-if="section === 'about'">
      <div class="about-brand"><div><AegisMark /></div><div><h2>Sobre a Aegis</h2><span class="settings-badge">{{ releaseIdentity.versionLabel }}</span></div></div>
      <p class="about-release-codename">{{ releaseIdentity.codename }}</p>
      <p v-if="releaseIdentity.tagline" class="about-release-tagline settings-muted">{{ releaseIdentity.tagline }}</p>
      <p class="settings-muted">Aegis é sua assistente pessoal baseada em IA, com conversa por texto e voz, memória persistente e integrações. Usa modelos acessados por API e recursos contextuais dos dispositivos pareados para ajudar nas tarefas do dia a dia.</p>
      <dl><div><dt>Aplicativo</dt><dd>{{ runtime.platform === 'android' ? 'Android' : runtime.platform === 'windows' ? 'Windows' : runtime.platform === 'linux' ? 'Linux' : 'Plataforma não suportada' }}</dd></div><div><dt>Identidade do dispositivo</dt><dd>{{ identity?.state === 'paired' ? 'Pareada' : 'Verificar em Dispositivos' }}</dd></div></dl>
      <div v-if="runtime.platform === 'linux'" class="settings-actions"><button type="button" @click="invoke('node_exit')">Encerrar a Aegis</button></div>
      <details><summary>Diagnóstico técnico</summary><ReminderActionSync :settings="actionSettings" /><DiagnosticsPanel /></details>
    </section>
  </SettingsShell>
</template>
<style scoped>.about-brand { display: flex; gap: 16px; align-items: center; }.about-brand > div:first-child { width: 52px; height: 52px; flex-shrink: 0; }.about-brand > div { min-width: 0; }.about-brand h2 { margin-bottom: 8px; }</style>
