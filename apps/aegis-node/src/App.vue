<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, onUnmounted, ref, watch } from 'vue';
import { invoke } from '@tauri-apps/api/core';
import { listen, type UnlistenFn } from '@tauri-apps/api/event';
import { dismissKeyboard, hasNavigationLayer } from '@aegis/client/services/navigation';
import ChatView from '@aegis/client/views/ChatView.vue';
import SettingsShell, { type SettingsSection } from '@aegis/client/components/SettingsShell.vue';
import SettingsTrigger from '@aegis/client/components/SettingsTrigger.vue';
import LegalNotices from '@aegis/client/components/LegalNotices.vue';
import SettingsIcon from '@aegis/client/components/SettingsIcon.vue';
import AegisMark from '@aegis/client/components/AegisMark.vue';
import PersonalitySettings from './components/PersonalitySettings.vue';
import UsageSettings from './components/UsageSettings.vue';
import InitiativeSettings from './components/InitiativeSettings.vue';
import { getReleaseIdentity } from '@aegis/client/services/releaseIdentity';
import { openClientLink } from '@aegis/client/services/clientEnvironment';
import { CURRENT_CONVERSATION_KEY } from '@aegis/client/services/conversationSession';
import { listAnswerWork } from '@aegis/client/services/backgroundResearch';
import UpdateNotice from './components/UpdateNotice.vue';
import ReminderActionSync from './components/ReminderActionSync.vue';
import { actionDiagnosticsUnavailable, mergeActionSettings, pendingActionLabel } from './services/reminderActions';
import { nodeServices, notificationServices, transportServices, type IdentityStatus, type NotificationSettings } from './services/nodes';
import NodesPanel from './components/NodesPanel.vue';
import TripPanel from './components/TripPanel.vue';
import { useTripCopy } from './composables/useTripCopy';
import { useForegroundReload } from './composables/useForegroundReload';
import DiagnosticsPanel from './components/DiagnosticsPanel.vue';
import HandsFreeSettings from './components/HandsFreeSettings.vue';
import HomeNetworkSettings from './components/HomeNetworkSettings.vue';
import WindowsPrivateJackSettings from './components/WindowsPrivateJackSettings.vue';
import DesktopVoiceStatus from './components/DesktopVoiceStatus.vue';
import { CHECK_INTERVAL, useUpdates } from './composables/useUpdates';
import { checkUpdate, androidInstallStatus } from './services/updates';
import { attemptLabel, attemptSeconds, traceLines } from './services/updateDiagnostics';
import type { RuntimeInfo } from './services/runtime';
import { readConversationChanges, type ConversationChangeSnapshot } from './services/conversationChanges';
import { remindersApi } from './services/domains';
import { spokenReasonText } from './services/spokenReasons';
import type { NativeSpokenReminder, SpokenReminder, SpokenReminderAdapter, SpokenReminderReadiness } from '@aegis/client/services/spokenReminders';
const RemindersPanel = defineAsyncComponent(() => import('./components/RemindersPanel.vue'));
const PlacesPanel = defineAsyncComponent(() => import('./components/PlacesPanel.vue'));
const props = defineProps<{ runtime: RuntimeInfo }>();
const releaseIdentity = computed(() => getReleaseIdentity(props.runtime.version));
const desktopVoicePlatform = computed(() => {
  const { platform } = props.runtime;
  return platform === 'windows' || platform === 'linux' ? platform : null;
});
// Desktop and Android both keep this switch natively, so reminders speak without the window on screen.
const nativeSpokenPlatform = computed(() => desktopVoicePlatform.value !== null || props.runtime.platform === 'android');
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
const identity = ref<IdentityStatus | null>(null); const updates = useUpdates(() => checkUpdate(props.runtime), 2000, props.runtime.platform === 'android' ? androidInstallStatus : undefined);
const traceCopied = ref(false);
async function copyTrace() { try { await navigator.clipboard.writeText(traceLines(updates.lastAttempt.value?.trace).join('\n')); traceCopied.value = true; setTimeout(() => { traceCopied.value = false; }, 3000); } catch { /* The lines stay on screen to be photographed. */ } }
const spokenReminderPreference = 'aegis.reminders.spoken';
const speakReminders = ref(!nativeSpokenPlatform.value && localStorage.getItem(spokenReminderPreference) === 'true');
const spokenPreferenceBusy = ref(nativeSpokenPlatform.value);
const spokenFullScreenMissing = ref(false);
const spokenPreferenceError = ref('');
type NativeReminderPreference = { enabled: boolean; configured: boolean; fullScreenAllowed?: boolean };
function nativeSpokenPreference(enabled?: boolean) {
  const payload = enabled === undefined ? undefined : { enabled };
  return desktopVoicePlatform.value
    ? invoke<NativeReminderPreference>('node_spoken_reminders_preference', payload)
    : remindersApi<NativeReminderPreference>('spokenPreference', payload);
}
async function loadSpokenReminderPreference() {
  if (!nativeSpokenPlatform.value) return;
  try {
    let preference = await nativeSpokenPreference();
    if (!preference.configured && localStorage.getItem(spokenReminderPreference) === 'true')
      preference = await nativeSpokenPreference(true);
    speakReminders.value = preference.enabled;
    spokenFullScreenMissing.value = preference.fullScreenAllowed === false;
    localStorage.removeItem(spokenReminderPreference);
  } catch {
    spokenPreferenceError.value = 'Não foi possível carregar a preferência dos lembretes falados.';
  } finally {
    spokenPreferenceBusy.value = false;
  }
}
onMounted(() => void loadSpokenReminderPreference());
const spokenState = ref('');
const spokenTesting = ref(false);
async function loadSpokenState() {
  try {
    const { reason } = await remindersApi<{ reason: string | null }>('spokenStatus', {});
    spokenState.value = reason ? `Último lembrete não falou. ${spokenReasonText(reason)}` : '';
  } catch {
    spokenState.value = '';
  }
}
async function testSpokenReminder() {
  spokenTesting.value = true;
  try {
    const result = desktopVoicePlatform.value
      ? await invoke<{ ok: boolean; reason: string | null }>('node_spoken_reminders_test')
      : await remindersApi<{ ok: boolean; reason: string | null }>('spokenTest');
    spokenState.value = result.ok ? 'Teste falado. A presença em casa só é conferida quando um lembrete vence.' : `Não falou. ${spokenReasonText(result.reason)}`;
  } catch {
    spokenState.value = 'Não foi possível fazer o teste.';
  } finally {
    spokenTesting.value = false;
  }
}
watch(() => section.value === 'reminders' && identity.value?.state === 'paired', open => { if (open) void loadSpokenState(); }, { immediate: true });
async function setSpeakReminders(enabled: boolean) {
  if (spokenPreferenceBusy.value) return;
  const previous = speakReminders.value;
  speakReminders.value = enabled;
  spokenPreferenceError.value = '';
  if (!nativeSpokenPlatform.value) {
    localStorage.setItem(spokenReminderPreference, String(enabled));
    if (enabled) void chat.value?.prepareReminderAudio();
    return;
  }
  spokenPreferenceBusy.value = true;
  try {
    const preference = await nativeSpokenPreference(enabled);
    speakReminders.value = preference.enabled;
    spokenFullScreenMissing.value = preference.fullScreenAllowed === false;
    if (preference.enabled && !desktopVoicePlatform.value) void chat.value?.prepareReminderAudio();
    localStorage.removeItem(spokenReminderPreference);
  } catch {
    speakReminders.value = previous;
    spokenPreferenceError.value = 'Não foi possível salvar a preferência dos lembretes falados.';
  } finally {
    spokenPreferenceBusy.value = false;
  }
}
const spokenReminderAdapter: SpokenReminderAdapter = {
  nativeDelivery: !!desktopVoicePlatform.value,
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
// The sidebar trigger opens the phone on the section menu; notices and deep links go straight to the section.
const settingsEntry = ref<'menu' | 'detail'>('detail');
function navigate(value: SettingsSection, entry: 'menu' | 'detail' = 'detail') {
  dismissKeyboard(); dirty.value = false; settingsEntry.value = entry; section.value = value;
  if (entry === 'detail') void shell.value?.showDetail();
}
const navValues = computed(() => ({
  devices: !identity.value ? undefined : identity.value.state === 'paired' ? 'Pareado' : identity.value.state === 'disabled' ? 'Desativado' : 'Não pareado',
  reminders: pendingActions.value ? pendingActionLabel(pendingActions.value) : undefined,
  updates: updates.update.value ? 'Atualização disponível' : `v${props.runtime.version}`,
}));
// The trip copy is kept fresh in the background (opening, coming back, end of a reply) so it is on the device when the connection is gone.
const trips = useTripCopy();
const pairedNodeId = computed(() => identity.value?.state === 'paired' ? identity.value.node?.id ?? null : null);
function syncTrips() { if (pairedNodeId.value) void trips.refresh(pairedNodeId.value); else if (identity.value?.state === 'unpaired' || identity.value?.state === 'revoked') trips.forget(); }
watch(() => [pairedNodeId.value, identity.value?.state], syncTrips, { immediate: true });
watch(activity, (now, before) => { if (before && !now) syncTrips(); });
useForegroundReload(syncTrips);
function close() { section.value = null; dirty.value = false; void refreshIdentity(); void refreshPendingActions(); }
function foreground() {
  if (document.visibilityState !== 'visible' || foregroundTimer !== null) return;
  foregroundTimer = setTimeout(async () => { foregroundTimer = null; if (document.visibilityState !== 'visible') return; if (props.runtime.platform === 'android') { try { if (await invoke<boolean>('node_read_visibility')) conversationRecovery(); } catch { /* Next native visibility event retries. */ } } void updates.start(); try { const current = await transportServices.status(); if (current.transportState === 'offline') await transportServices.reconnect(); } catch { /* Native lifecycle also reconciles independently. */ } if (Date.now() - lastIdentityCheck > 30000) {void refreshIdentity();void refreshPendingActions();} }, 250);
}
const desktopConversationPush = ref(false);
let desktopVoiceStreamListener: UnlistenFn | undefined;
let reminderOpportunityListener: UnlistenFn | undefined;
async function subscribeReminderOpportunities() {
  try {
    const stop = desktopVoicePlatform.value
      ? await listen<NativeSpokenReminder>('aegis-desktop-reminder-spoken', event => chat.value?.acceptNativeSpokenReminder(event.payload))
      : await listen('aegis-reminder-opportunity', () => chat.value?.reminderOpportunityReceived());
    if (disposed) stop(); else reminderOpportunityListener = stop;
  } catch { /* The native visual notification still arrives. */ }
}
onMounted(() => void subscribeReminderOpportunities());
onUnmounted(() => reminderOpportunityListener?.());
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
function nativeBack() { if (shell.value?.dismissPending()) return; if (section.value === 'reminders' && remindersPanel.value?.requestBack()) return; if (section.value === 'places' && placesPanel.value?.requestBack()) return; if (section.value && shell.value?.requestBack()) return; if (section.value) shell.value?.requestClose(); }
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
// The Android widget's microphone, when the hands-free panel cannot take the tap: start recording as the composer's own button does.
function widgetVoice() { void chat.value?.startRecording(); }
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
// Android only: tell the status notification which conversation is open and what the server lists as running.
// Nothing runs on a timer while idle or hidden: it reports on open, on return and when the conversation changes,
// and polls only while the server lists work.
let answerViewTimer: ReturnType<typeof setTimeout> | undefined;
let answerViewSent = '';
const ANSWER_VIEW_POLL_MS = 5000;
async function syncAnswerView() {
  clearTimeout(answerViewTimer);
  const visible = document.visibilityState === 'visible';
  const conversationId = visible ? localStorage.getItem(CURRENT_CONVERSATION_KEY) : null;
  const active = visible ? await listAnswerWork().then(list => list.map(work => work.id)).catch(() => null) : null;
  const key = conversationId + '|' + (active === null ? '' : active.join(','));
  if (active !== null || key !== answerViewSent) {
    answerViewSent = key;
    void invoke('node_answer_view', { conversationId, active }).catch(() => undefined);
  }
  if (visible && active?.length) answerViewTimer = setTimeout(() => void syncAnswerView(), ANSWER_VIEW_POLL_MS);
}
const answerViewEvents = ['visibilitychange', 'aegis-current-conversation', 'aegis-conversation-changed'];
onMounted(() => {
  if (props.runtime.platform !== 'android') return;
  answerViewEvents.forEach(name => (name === 'visibilitychange' ? document : window).addEventListener(name, syncAnswerView));
  void syncAnswerView();
});
onUnmounted(() => {
  clearTimeout(answerViewTimer);
  answerViewEvents.forEach(name => (name === 'visibilitychange' ? document : window).removeEventListener(name, syncAnswerView));
});
onMounted(() => { window.addEventListener('aegis-navigation-layer', syncNavigation); window.addEventListener('aegis-conversation-changed', nativeConversationChanged); window.addEventListener('aegis-android-voice-chat-stream', androidVoiceSearchProgress); window.addEventListener('aegis-app-visibility', foreground); window.addEventListener('online', conversationRecovery); void syncConversationChanges(); void subscribeDesktopConversationSync(); void subscribeDesktopVoiceStream(); void subscribeReminderOpen(); void refreshIdentity(); void refreshPendingActions(); void updates.start(); document.addEventListener('visibilitychange', foreground); window.addEventListener('aegis-reminder-actions-changed', refreshPendingActions); window.addEventListener('aegis-back', nativeBack); window.addEventListener('aegis-reminder-open', openReminder); window.addEventListener('aegis-widget-voice', widgetVoice); window.addEventListener('aegis-conversation-open', openConversation); });
onUnmounted(() => { window.removeEventListener('aegis-navigation-layer', syncNavigation); window.removeEventListener('aegis-conversation-changed', nativeConversationChanged); window.removeEventListener('aegis-android-voice-chat-stream', androidVoiceSearchProgress); window.removeEventListener('aegis-app-visibility', foreground); window.removeEventListener('online', conversationRecovery); disposed = true; clearTimeout(changeRetryTimer); stopReminderListener?.(); stopConversationListener?.(); desktopSyncListener?.(); desktopVoiceStreamListener?.(); document.removeEventListener('visibilitychange', foreground); window.removeEventListener('aegis-reminder-actions-changed', refreshPendingActions); window.removeEventListener('aegis-back', nativeBack); window.removeEventListener('aegis-reminder-open', openReminder); window.removeEventListener('aegis-widget-voice', widgetVoice); window.removeEventListener('aegis-conversation-open', openConversation); if (foregroundTimer !== null) clearTimeout(foregroundTimer); void invoke('node_settings_open', { open: false }).catch(() => undefined); });
</script>
<template>
  <ChatView ref="chat" use-primary-conversation :app-version="runtime.version" :conversation-push-active="desktopConversationPush" :native-voice-active="nativeVoiceActive" :spoken-reminders="spokenReminders" @activity-changed="activity = $event">
    <template v-if="desktopVoicePlatform" #native-voice-composer><DesktopVoiceStatus :platform="desktopVoicePlatform" @active-changed="nativeVoiceActive = $event" @conversation="followNativeVoiceConversation" /></template>
    <template #global-navigation><SettingsTrigger @click="navigate('devices', 'menu')" /></template>
    <template #notice><div v-if="pendingActions || actionStatusUnavailable" class="native-node-notice" role="status"><template v-if="actionStatusUnavailable">Consulta das ações locais temporariamente indisponível. Não foi possível confirmar as pendências.<template v-if="pendingActions"> Última leitura: {{ pendingActionLabel(pendingActions) }}.</template></template><template v-else>{{ pendingActionLabel(pendingActions) }}. Adiamentos pendentes não têm horário offline garantido.</template><button @click="navigate('reminders')">Ver lembretes</button></div><div v-if="updates.visible.value && section !== 'updates'" class="native-node-notice" role="status"><span>{{ updates.update.value?.distributionKind === 'rollback' ? 'Atualização de recuperação da Aegis' : 'Atualização da Aegis' }}{{ updates.update.value ? ` ${updates.update.value.version}` : '' }}. Acompanhe em Atualizações.</span><button @click="navigate('updates')">Ver Atualizações</button></div><div v-if="identity && identity.state !== 'paired'" class="native-node-notice">{{ identity.state === 'disabled' ? 'Este dispositivo está desativado.' : identity.state === 'revoked' ? 'A identidade deixou de ser válida. Pareie este dispositivo novamente.' : 'Pareie este dispositivo para receber lembretes nativos.' }} <button @click="navigate('devices')">Abrir dispositivos</button></div></template>
  </ChatView>
  <SettingsShell ref="shell" :section="section" :dirty="dirty" :entry="settingsEntry" :nav-values="navValues" @navigate="navigate" @close="close" @discard="dirty = false">
    <template #native-audio><HandsFreeSettings v-if="runtime.platform !== 'unsupported' && section === 'audio'" :platform="runtime.platform" /></template>
    <NodesPanel v-if="section === 'devices'" :platform="runtime.platform" @dirty="dirty = $event" />
    <PersonalitySettings v-else-if="section === 'personality'" @dirty="dirty = $event" />
    <UsageSettings v-else-if="section === 'usage'" />
    <InitiativeSettings v-else-if="section === 'initiative'" />
    <TripPanel v-else-if="section === 'trips'" :node-id="pairedNodeId" :loading="identity === null" />
    <RemindersPanel v-else-if="section === 'reminders'" ref="remindersPanel" :key="remindersNavigation" :platform="runtime.platform" :focused-reminder-id="focusedReminderId" @dirty="dirty = $event">
      <template v-if="runtime.platform !== 'unsupported'" #preferences>
        <section class="settings-group" aria-labelledby="spoken-reminders-title">
          <h3 id="spoken-reminders-title" class="settings-group-title">Lembretes falados</h3>
          <div class="settings-row">
            <span class="settings-row-icon"><SettingsIcon name="speaker" /></span>
            <div class="settings-row-text"><label class="settings-row-title" for="spoken-reminders">Anunciar lembretes neste dispositivo</label></div>
            <input id="spoken-reminders" type="checkbox" class="settings-switch" :checked="speakReminders" :disabled="spokenPreferenceBusy" @change="setSpeakReminders(($event.target as HTMLInputElement).checked)" />
          </div>
          <p v-if="spokenPreferenceError" class="settings-error" role="status">{{ spokenPreferenceError }}</p>
          <p v-if="spokenState" class="settings-status" role="status">{{ spokenState }}</p>
          <p v-if="speakReminders && spokenFullScreenMissing" class="settings-status" role="status">Para acender a tela e falar, permita notificações em tela cheia para a Aegis nas configurações do Android.</p>
          <div v-if="nativeSpokenPlatform" class="settings-row">
            <button type="button" :disabled="spokenTesting || !speakReminders" @click="testSpokenReminder">Testar agora</button>
          </div>
          <details class="settings-help">
            <summary>Saiba mais</summary>
            <p>Em casa, atividade recente ou mídia tocando no computador pode liberar a fala. No horário de silêncio do Wi-Fi, a fala exige uma saída privada.</p>
            <p v-if="desktopVoicePlatform">Os lembretes falados funcionam enquanto a Aegis estiver em execução, mesmo com a janela fechada.</p>
            <p v-if="runtime.platform === 'android'">No celular, o lembrete fala em casa mesmo com a tela apagada, se o Android deixar; senão, acende a tela. Toque silencioso, vibrar, Não incomodar, chamada ou conversa por voz aberta mantêm o celular calado.</p>
            <p>Com a Aegis em primeiro plano e o microfone autorizado, diga “ok” ou “me lembra daqui a dez minutos” depois do aviso.</p>
          </details>
        </section>
        <WindowsPrivateJackSettings v-if="runtime.platform === 'windows'" />
      </template>
    </RemindersPanel>
    <PlacesPanel v-else-if="section === 'places'" ref="placesPanel" :platform="runtime.platform" @dirty="dirty = $event">
      <template v-if="runtime.platform === 'android'" #after-list><HomeNetworkSettings /></template>
    </PlacesPanel>
    <section v-else-if="section === 'updates'">
      <h2>Atualizações</h2>
      <div class="settings-group">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="info" /></span>
          <div class="settings-row-text"><span class="settings-row-title">Versão instalada</span><span class="settings-row-subtitle">O download e a instalação precisam de sua ação.</span></div>
          <span class="settings-row-value">{{ runtime.version }}</span>
        </div>
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="refresh" /></span>
          <div class="settings-row-text">
            <button type="button" class="settings-row-title settings-row-action" :disabled="updates.busy.value" @click="updates.start(true)">{{ updates.state.value === 'checking' ? 'Verificando…' : 'Verificar atualizações' }}</button>
            <span v-if="updates.checkedAt.value" class="settings-row-subtitle">Última consulta: {{ new Date(updates.checkedAt.value).toLocaleString('pt-BR') }}<span v-if="updates.diagnostic.value"> · Código: {{ updates.diagnostic.value.code }}</span></span>
          </div>
        </div>
        <p v-if="updates.lastAttempt.value && updates.lastAttempt.value.status !== 'idle'" class="settings-status update-check-status">Última instalação: {{ new Date(updates.lastAttempt.value.startedAt).toLocaleString('pt-BR') }}, {{ attemptLabel(updates.lastAttempt.value.status) }}{{ updates.lastAttempt.value.status === 'success' && updates.lastAttempt.value.endedAt ? ` em ${attemptSeconds(updates.lastAttempt.value)} s` : '' }}{{ updates.lastAttempt.value.route === 'installer' ? ' pelo instalador do Android' : '' }}{{ updates.lastAttempt.value.code ? ` (${updates.lastAttempt.value.code})` : '' }}{{ updates.lastAttempt.value.android !== undefined && updates.lastAttempt.value.android !== -100 ? `, resposta do Android: ${updates.lastAttempt.value.android}` : '' }}{{ updates.lastAttempt.value.status !== 'success' && updates.lastAttempt.value.endedAt ? `, ${attemptSeconds(updates.lastAttempt.value)} s` : '' }}{{ updates.lastAttempt.value.returns?.length ? `, voltou ao app sem instalar após ${updates.lastAttempt.value.returns.join(', ')} s` : '' }}</p>
        <div v-if="traceLines(updates.lastAttempt.value?.trace).length" class="settings-status update-check-status">
          <ul><li v-for="(line, index) in traceLines(updates.lastAttempt.value?.trace)" :key="index">{{ line }}</li></ul>
          <button type="button" @click="copyTrace">{{ traceCopied ? 'Texto copiado' : 'Copiar texto' }}</button>
        </div>
        <p v-if="updates.checkedMessage.value" class="settings-status update-check-status" role="status"><span class="settings-dot" :class="updates.diagnostic.value ? 'settings-dot--error' : updates.update.value ? 'settings-dot--warn' : 'settings-dot--ok'"></span>{{ updates.checkedMessage.value }}</p>
      </div>
      <UpdateNotice :updates="updates" :work-active="activity" />
      <details v-if="runtime.platform !== 'linux'" class="settings-expander update-recovery">
        <summary><span class="settings-row-icon"><SettingsIcon name="shield" /></span><span class="settings-row-text"><span class="settings-row-title">Recuperar este Node</span></span></summary>
        <p class="settings-muted">Uma atualização de recuperação publicada aparece acima e pode ser instalada pelo mesmo fluxo, preservando os dados deste Node.</p>
        <div><button type="button" :disabled="updates.busy.value" @click="updates.start(true)"><SettingsIcon name="search" />Buscar atualização de recuperação</button></div>
        <p class="settings-muted">Para restaurar uma versão histórica, o proprietário precisa reconstruir e aprovar uma nova distribuição de recuperação. Não instale um pacote antigo por cima da versão atual.</p>
        <div><button type="button" @click="openRecoveryPublication"><SettingsIcon name="external" />Abrir publicação de recuperação</button></div>
        <p v-if="recoveryLinkError" class="settings-error" role="alert">{{ recoveryLinkError }}</p>
        <p class="settings-muted">Se a Aegis não iniciar, instale por cima o instalador oficial da recuperação publicada, sem desinstalar ou apagar os dados. Consulte o procedimento de recuperação na documentação de distribuição.</p>
      </details>
      <details v-if="runtime.platform === 'android'" class="settings-expander">
        <summary><span class="settings-row-icon"><SettingsIcon name="trash" /></span><span class="settings-row-text"><span class="settings-row-title">Downloads antigos do navegador</span></span></summary>
        <p class="settings-muted">APKs baixados anteriormente pelo navegador continuam na pasta Downloads. Você pode removê-los uma vez pelo gerenciador de arquivos do Android. A Aegis não procura nem apaga arquivos pessoais nessa pasta.</p>
      </details>
    </section>
    <section v-else-if="section === 'about'">
      <div class="about-brand"><div><AegisMark /></div><div><h2>Sobre a Aegis</h2><span class="settings-badge">{{ releaseIdentity.versionLabel }}</span></div></div>
      <p class="about-release-codename">{{ releaseIdentity.codename }}</p>
      <p v-if="releaseIdentity.tagline" class="about-release-tagline settings-muted">{{ releaseIdentity.tagline }}</p>
      <details class="settings-help">
        <summary>Saiba mais</summary>
        <p>Aegis é sua assistente pessoal baseada em IA, com conversa por texto e voz, memória persistente e integrações. Usa modelos acessados por API e recursos contextuais dos dispositivos pareados para ajudar nas tarefas do dia a dia.</p>
      </details>
      <div class="settings-group">
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon :name="runtime.platform === 'android' ? 'phone' : runtime.platform === 'unsupported' ? 'alert' : 'monitor'" /></span>
          <div class="settings-row-text"><span class="settings-row-title">Aplicativo</span></div>
          <span class="settings-row-value">{{ runtime.platform === 'android' ? 'Android' : runtime.platform === 'windows' ? 'Windows' : runtime.platform === 'linux' ? 'Linux' : 'Plataforma não suportada' }}</span>
        </div>
        <div class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="key" /></span>
          <div class="settings-row-text"><span class="settings-row-title">Identidade do dispositivo</span></div>
          <span class="settings-row-value"><span class="settings-dot" :class="identity?.state === 'paired' ? 'settings-dot--ok' : 'settings-dot--warn'"></span>{{ identity?.state === 'paired' ? 'Pareada' : 'Verificar em Dispositivos' }}</span>
        </div>
        <div v-if="runtime.platform === 'linux'" class="settings-row">
          <span class="settings-row-icon"><SettingsIcon name="power" /></span>
          <div class="settings-row-text"><button type="button" class="settings-row-title settings-row-action" @click="invoke('node_exit')">Encerrar a Aegis</button></div>
        </div>
      </div>
      <details class="settings-expander">
        <summary><span class="settings-row-icon"><SettingsIcon name="bug" /></span><span class="settings-row-text"><span class="settings-row-title">Diagnóstico técnico</span></span></summary>
        <ReminderActionSync :settings="actionSettings" /><DiagnosticsPanel />
      </details>
      <LegalNotices />
    </section>
  </SettingsShell>
</template>
<style scoped>
.about-brand { display: flex; gap: 16px; align-items: center; }
.about-brand > div:first-child { width: 56px; height: 56px; flex-shrink: 0; }
.about-brand > div { min-width: 0; }
.about-brand h2 { margin-bottom: 6px; }
.about-release-codename { margin-top: 14px; }
.update-check-status { font-size: .8125rem; }
</style>
