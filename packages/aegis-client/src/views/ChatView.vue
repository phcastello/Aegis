<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

<script setup lang="ts">
import { computed, defineAsyncComponent, nextTick, onBeforeUnmount, onMounted, reactive, ref, shallowReactive, watch } from 'vue';
import { observeGoogleConnection } from '../services/googleConnection';
import AegisMark from '../components/AegisMark.vue';
import RuriMascot from '../components/RuriMascot.vue';
import ChatMessage from '../components/ChatMessage.vue';
import VideoAttachmentDialog from '../components/VideoAttachmentDialog.vue';
import AttachmentPreview from '../components/AttachmentPreview.vue';
import ChatAttachmentPicker from '../components/ChatAttachmentPicker.vue';
import BackgroundResearchStatus from '../components/BackgroundResearchStatus.vue';
import WebResearchActivity from '../components/WebResearchActivity.vue';
import { mergeResearchSites, topResearchSites } from '../services/researchSites';
import { cancelResearchJob, isResearchPending, listResearchJobs, type ResearchJob } from '../services/backgroundResearch';
import ConversationSidebar from '../components/ConversationSidebar.vue';
import ConversationInfo from '../components/ConversationInfo.vue';
import ChatModelPicker from '../components/ChatModelPicker.vue';
import ConversationMenu from '../components/ConversationMenu.vue';
import RecordingComposer from '../components/RecordingComposer.vue';
import RenameConversationDialog from '../components/RenameConversationDialog.vue';
import { clientEnvironment } from '../services/clientEnvironment';
import { creditNoticeText } from '../services/chatModelSettings';
import { composerProfile, enterSends, type ComposerProfile } from '../services/composerEnter';
import { draftSaver, loadDraft } from '../services/draftStore';
import { attachmentSize, chatAttachmentUrl, checkAttachmentLimits, draftLink, isImageType, measureImage, oversizedImage, pickedFile, releaseAttachment, sentPreviewUrl, sharedAttachmentFile, uploadAttachment, type DraftAttachment } from '../services/chatAttachments';
import { resolveVideoCitation, type VideoCitation } from '../services/chatVideo';
import { initialConversationId } from '../services/conversationSession';
import { ConversationSyncQueue, mergeConversationMessages } from '../services/conversationSync';
import { NativeVoiceSegments, parseNativeVoiceStreamEvent, StreamTextReveal, STREAM_FRAME_MS, type NativeVoiceToolStatus } from '../services/streamTextPresentation';
import { dismissKeyboard, hasNavigationLayer, navigationLayer } from '../services/navigation';
import { isMessageEndVisible } from '../services/proactiveVisibility';
import { spokenReminderAction, type NativeSpokenReminder, type SpokenReminder, type SpokenReminderAction, type SpokenReminderAdapter, type SpokenReminderReadiness } from '../services/spokenReminders';
import FeedbackDialog from '../components/FeedbackDialog.vue';
import {
  AegisApiError,
  deleteConversation,
  cancelTurn,
  completeTurnWithoutSpeech,
  getConversation,
  getPrimaryConversation,
  getProactiveActivity, getProactiveMessages, markProactiveRead,
  getChatModelSettings,
  getConversations,
  getEmailStatus,
  getHealth,
  getMemoryActivity,
  renameConversation,
  sendMessageStream,
  submitMessageFeedback
} from '../services/aegisApi';
import { useAegisVoice } from '../composables/useAegisVoice';
import { useAegisTranscription, type TranscriptionIntent } from '../composables/useAegisTranscription';
import { useSidebarGesture } from '../composables/useSidebarGesture';
import { waitForEmailConnection } from '../services/emailConnectionPolling';
import { pollMemoryActivity } from '../services/memoryActivityPolling';
import { emailConnectionSuccessMessage } from '../services/emailConnectionFeedback';
import type {
  Conversation,
  ConversationSummary,
  FeedbackRating,
  LocalChatMessage,
  SubmitMessageFeedbackRequest
} from '../types/chat';

const props = defineProps<{ appVersion?: string; conversationPushActive?: boolean; nativeVoiceActive?: boolean; usePrimaryConversation?: boolean; spokenReminders?: SpokenReminderAdapter }>();
const emit = defineEmits<{ activityChanged: [active: boolean] }>();

const STORAGE_KEY = 'aegis.currentConversationId';
// The app shell (phone status notification) learns which conversation is open from this event, not from polling.
function rememberConversation(id: string | null): void {
  if (id) localStorage.setItem(STORAGE_KEY, id); else localStorage.removeItem(STORAGE_KEY);
  window.dispatchEvent(new Event('aegis-current-conversation'));
}

// These contexts belong to this chat view. A running turn keeps its own context
// even when the reader selects another conversation (including an unsaved one).
type ConversationContext = {
  id: string | null;
  messages: LocalChatMessage[];
  draft: string;
  replyToMessageId: string | null;
  files: DraftAttachment[];
  title: string | null;
  createdAt: string | null;
  error: string | null;
  loaded: boolean;
  remoteUpdatedAt: string | null;
  remoteMessageCount: number | null;
  revision: number;
  following: boolean;
  scrollTop: number | null;
  toolMessage: string | null;
  toolState: 'started' | 'completed' | 'failed' | null;
  // Turns the server still runs for this conversation after this client left their stream.
  runningTurnIds: string[];
  researchActive: boolean;
  researchSites: Map<string, number>;
  retry: { turnId: string; content: string; files: DraftAttachment[]; conversationId: string | null; replyToMessageId: string | null; replaceMessageId: string | null } | null;
  // What waits while the edit uses the bar: the draft (stash), its files and reply target, plus what a stopped or failed send gave back.
  // It returns to the bar on cancel or send.
  editing: { messageId: string; stash: string; files: DraftAttachment[]; replyToMessageId: string | null } | null;
};
function createConversationContext(id: string | null = null, draft = loadDraft(id)): ConversationContext {
  return reactive({ id, messages: [], draft, replyToMessageId: null, files: [], title: null, createdAt: null, error: null,
    loaded: false, remoteUpdatedAt: null, remoteMessageCount: null, revision: 0, following: true, scrollTop: null, retry: null, editing: null, toolMessage: null, toolState: null, runningTurnIds: [],
    researchActive: false, researchSites: new Map<string, number>() });
}
const contexts = new Map<string, ConversationContext>();
const deletedConversations = new Set<string>();
let newConversation = createConversationContext();
const initialId = initialConversationId(localStorage, clientEnvironment().processSessionId);
const selected = ref(initialId ? createConversationContext(initialId) : newConversation);
const unsentConversations = ref<ConversationContext[]>([]);
const hasDraft = (owner: ConversationContext): boolean => Boolean(owner.draft.trim() || owner.files.length);
function setNoticeReference(owner: ConversationContext, messageId: string | null): void {
  if (hasDraft(owner) || transcription.isBusy.value) return;
  const notice = owner.messages.find(message => message.serverId === messageId && message.conversationId === owner.id);
  owner.replyToMessageId = notice?.isProactive && notice.role === 'assistant' ? messageId : null;
}
const unsentConversation = computed(() => unsentConversations.value.find(owner => owner !== selected.value && hasDraft(owner)) ?? null);
if (initialId) contexts.set(initialId, selected.value);
const messages = computed(() => selected.value.messages);
const videoTarget = ref<{ citation: VideoCitation; fileName: string } | null>(null);
const resolveVideo = (citation: VideoCitation) => resolveVideoCitation(messages.value, citation);
function openVideo(citation: VideoCitation): void {
  const file = resolveVideo(citation);
  if (file) videoTarget.value = { citation, fileName: file.fileName };
}
watch(selected, (_current, previous) => {
  videoTarget.value = null;
  if (!hasDraft(previous)) previous.replyToMessageId = null;
});
const conversationId = computed(() => selected.value.id);
const primaryConversationId = ref<string | null>(null);
const isPrimaryConversation = computed(() => primaryConversationId.value !== null && primaryConversationId.value === conversationId.value);
const noticeMessageDates = computed(() => {
  if (!isPrimaryConversation.value) return [];
  const dayFormat = new Intl.DateTimeFormat('pt-BR', { day: 'numeric', month: 'long', year: 'numeric' });
  const timeFormat = new Intl.DateTimeFormat('pt-BR', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
  let previousDay: string | null = null;
  // Keep the existing timeline order and the message elements used as scroll and notification anchors.
  return messages.value.map(message => {
    const instant = new Date(message.createdAt);
    if (!Number.isFinite(instant.getTime())) return null;
    const localDay = [instant.getFullYear(), instant.getMonth() + 1, instant.getDate()]
      .map((part, index) => String(part).padStart(index === 0 ? 4 : 2, '0')).join('-');
    const day = localDay !== previousDay ? { dateTime: localDay, label: dayFormat.format(instant) } : null;
    previousDay = localDay;
    return { day, time: { dateTime: instant.toISOString(), label: timeFormat.format(instant) } };
  });
});
const draft = computed({
  get: () => sentEdit.value?.draft ?? selected.value.draft,
  set: value => {
    const owner = selected.value;
    const hadDraft = hasDraft(owner);
    owner.draft = value;
    if (hadDraft && !hasDraft(owner)) owner.replyToMessageId = null;
  }
});
// During an edit the bar holds the edited message, so the draft to keep is the one set aside.
const drafts = draftSaver();
watch(() => [selected.value.id, selected.value.editing?.stash ?? selected.value.draft] as const, ([id, text]) => drafts.change(id, text));
const isLoading = computed(() => selectedHasActiveTurn.value);
const isRestoring = ref(false);
const errorMessage = computed({ get: () => selected.value.error, set: value => { selected.value.error = value; } });
const toolStatusMessage = computed(() => selected.value.toolMessage);
const toolStatusState = computed(() => selected.value.toolState);
const toolStatusTimers = new Map<ConversationContext, number>();
const selectedResearchSites = computed(() => selected.value.researchActive ? topResearchSites(selected.value.researchSites) : null);
const cancellingResearch = shallowReactive(new Set<string>());
const researchByConversation = shallowReactive(new Map<string, ResearchJob[]>());
const pendingResearchReads = new Map<string, { controller: AbortController; refreshRequested: boolean }>();
const selectedJobByMessage = computed(() => {
  const jobs = conversationId.value ? researchByConversation.get(conversationId.value) ?? [] : [];
  return new Map(jobs.filter(job => !job.resultMessageId || !messages.value.some(message =>
    (message.serverId ?? message.id) === job.resultMessageId)).map(job => [job.userMessageId, job]));
});
let researchTimer: ReturnType<typeof setTimeout> | undefined;
const emailConnectionState = ref<'idle' | 'pending' | 'connected' | 'failed'>('idle');
const emailConnectionMessage = ref<string | null>(null);
let emailConnectionAbortController: AbortController | null = null;
let stopObservingGoogle: (() => void) | null = null;
const messagesContainer = ref<HTMLElement | null>(null);
const messagesContent = ref<HTMLElement | null>(null);
const composerInput = ref<HTMLTextAreaElement | null>(null);
const isComposerScrollable = ref(false);
const isComposerStacked = ref(!window.matchMedia('(pointer: coarse)').matches);
const feedbackTarget = ref<{ message: LocalChatMessage; rating: FeedbackRating } | null>(null);
const feedbackStatusByMessageId = ref<Record<string, string>>({});
const feedbackErrorMessage = ref<string | null>(null);
const isSavingFeedback = ref(false);
const sidebarDrawerQuery = window.matchMedia('(max-width: 900px)');
const isSidebarOpen = ref(!sidebarDrawerQuery.matches);
const sidebarGestureSurface = ref<HTMLElement | null>(null);
const sidebarGesture = useSidebarGesture(sidebarGestureSurface, isSidebarOpen, sidebarDrawerQuery);
const activeConversationTitle = computed({ get: () => selected.value.title, set: value => { selected.value.title = value; } });
const activeConversationCreatedAt = computed({ get: () => selected.value.createdAt, set: value => { selected.value.createdAt = value; } });
const conversations = ref<ConversationSummary[]>([]);
const primaryConversationUnread = computed(() => conversations.value.find(row => row.id === primaryConversationId.value)?.hasUnreadProactive ?? false);
const nextHistoryCursor = ref<string | null>(null);
const hasMoreHistory = ref(false);
const isLoadingHistory = ref(false);
const historyErrorMessage = ref<string | null>(null);
const deleteTarget = ref<ConversationSummary | null>(null);
const isDeletingConversation = ref(false);
const infoTarget = ref<ConversationSummary | null>(null);
const renameTarget = ref<ConversationSummary | null>(null);
const renameError = ref<string | null>(null);
const isRenaming = ref(false);
let releaseSidebarLayer: (() => void) | undefined;
let releaseDeleteLayer: (() => void) | undefined;
const currentConversationSummary = computed<ConversationSummary>(() => conversations.value.find(c => c.id === conversationId.value) ?? {
  id: conversationId.value ?? '', title: activeConversationTitle.value, createdAt: activeConversationCreatedAt.value ?? '', updatedAt: '', messageCount: messages.value.length, lastMessagePreview: null
});
watch(isSidebarOpen, open => {
  releaseSidebarLayer?.(); releaseSidebarLayer = undefined;
  if (open) { dismissKeyboard(); if (sidebarDrawerQuery.matches) releaseSidebarLayer = navigationLayer(() => setSidebarOpen(false)); }
});
watch(deleteTarget, target => { releaseDeleteLayer?.(); releaseDeleteLayer = target ? navigationLayer(cancelDeleteConversation) : undefined; });
const healthState = ref<'checking' | 'online' | 'offline'>('checking');
let healthController: AbortController | null = null;
let lastHealthCheck = 0;
const MAX_CONCURRENT_TURNS = 3;
type ActiveTurn = {
  id: string; owner: ConversationContext; user: LocalChatMessage; assistant: LocalChatMessage;
  controller: AbortController; accepted: boolean; uploading: boolean; status: 'thinking' | 'responding';
  // Of an edit or resend: the message it replaces and what was on screen before it.
  replaced: { id: string; before: LocalChatMessage[] } | null;
};
const activeTurns = shallowReactive(new Map<string, ActiveTurn>());
const selectedTurn = computed(() => [...activeTurns.values()].find(turn => turn.owner === selected.value));
const selectedBackgroundRunning = computed(() => !selectedTurn.value && selected.value.runningTurnIds.length > 0);
const selectedHasActiveTurn = computed(() => !!selectedTurn.value || selectedBackgroundRunning.value);
// An edit already sent, waiting for the running answer to stop. The bar shows it locked; what arrives meanwhile goes to the owner, for the next message.
const stoppingForEdit = shallowReactive(new Map<ConversationContext, { draft: string; files: DraftAttachment[]; replyToMessageId: string | null }>());
const sentEdit = computed(() => stoppingForEdit.get(selected.value) ?? null);
const composerFiles = computed(() => sentEdit.value?.files ?? selected.value.files);
let editSentAt = 0;
const EDIT_STOP_TIMEOUT_MS = 8000;
const hasActiveTurn = computed(() => activeTurns.size > 0);
const turnStatus = computed(() => selectedTurn.value?.status ?? 'idle');
const generatingConversationIds = computed(() => [...activeTurns.values()].flatMap(turn => turn.owner.id ? [turn.owner.id] : []));
let activeSpeechPlaybackId: string | null = null;
let activeSpeechOwner: ConversationContext | null = null;
const activeSpeechMessageId = ref<string | null>(null);
const voice = useAegisVoice();
const transcription = useAegisTranscription(insertTranscriptIntoDraft);
// Never hide the controls of a recording the user explicitly began.
const nativeComposerActive = computed(() => Boolean(props.nativeVoiceActive && !transcription.isBusy.value));
let capture: { owner: ConversationContext; text: string; start: number; end: number; replyToMessageId: string | null; spokenReminder?: boolean } | null = null;
let spokenReply: { notice: SpokenReminder; adapter: SpokenReminderAdapter; until: number; retry?: { content: string; id: string } } | null = null;
let spokenRetry: ReturnType<typeof setTimeout> | undefined;
let spokenOpportunityUntil = 0;
let spokenOpportunityRevision = 0;
let spokenActivity: { sample: SpokenReminderReadiness | null; sampledAt: number; reported: boolean } | null = null;
let spokenPollBusy = false;
let spokenPlaybackMessageId: string | null = null;
let pendingNativeSpokenReminder: NativeSpokenReminder | null = null;
let nativeSpokenReminderLoading = false;
const SPOKEN_REPLY_WINDOW_MS = 45_000;
const savingSpokenAction = ref(false);
const spokenActionFeedback = ref<{ conversationId: string; text: string } | null>(null);
let streamScrollFrame: number | null = null;
let layoutObserver: ResizeObserver | null = null;
let conversationLoad = 0;
let measuredScrollOwner: ConversationContext | null = null;
let lastScrollTop = 0;
let lastScrollHeight = 0;
let lastViewportHeight = 0;
let touchY: number | null = null;
let manualScroll = false;
let manualDirection = 0;
let manualScrollUntil = 0;
let programmaticScrollTop: number | null = null;
const historyRefreshTimers = new Map<string, number>();
let historyReloadRequested = false;
let disposed = false;
let memoryActivityAbort: AbortController | null = null;
let memoryActivityGeneration = 0;
let viewportCleanup: (() => void) | null = null;

let proactiveTimer: ReturnType<typeof setTimeout> | undefined;
let proactiveObserver: IntersectionObserver | undefined;
let proactiveBusy = false;
let proactiveAbort = new AbortController();
let lastActivity = '';
const readSequences = new Map<string, number>();
const latestProactiveSequences = new Map<string, number>();
let readBusy = false;
let proactiveReadFrame: number | undefined;
function observeProactiveMessages(): void {
  proactiveObserver?.disconnect();
  messagesContainer.value?.querySelectorAll<HTMLElement>('[data-proactive-sequence]').forEach(el => proactiveObserver?.observe(el));
}
function canReadProactive(id: string): boolean {
  return id === conversationId.value && !proactiveAbort.signal.aborted && document.visibilityState === 'visible' &&
    !document.querySelector('dialog[open]') && !hasNavigationLayer() &&
    !(isSidebarOpen.value && sidebarDrawerQuery.matches) && !isRestoring.value;
}
function visibleProactiveSequence(id: string): number {
  const container = messagesContainer.value;
  if (!container) return 0;
  const current = new Set(messages.value.filter(m => m.conversationId === id && m.isProactive).map(m => m.proactiveSequence));
  let sequence = 0;
  for (const el of Array.from(container.querySelectorAll<HTMLElement>('[data-proactive-sequence]'))) {
    const candidate = Number(el.dataset.proactiveSequence);
    if (el.dataset.proactiveConversation === id && current.has(candidate) && isMessageEndVisible(el, container)) sequence = Math.max(sequence, candidate);
  }
  return sequence;
}
async function markVisibleProactive(): Promise<void> {
  const id = conversationId.value;
  if (!id || readBusy || !canReadProactive(id)) return;
  const sequence = visibleProactiveSequence(id);
  if (sequence <= (readSequences.get(id) ?? 0)) return;
  readBusy = true;
  let acknowledged = false;
  try {
    const foreground = clientEnvironment().isForeground;
    if (!(foreground ? await foreground() : document.hasFocus())) return;
    // A native check crosses an async boundary: selection, overlays and layout
    // may have changed while waiting for the Activity reply.
    if (!canReadProactive(id) || visibleProactiveSequence(id) < sequence) return;
    await markProactiveRead(id, sequence);
    const read = Math.max(sequence, readSequences.get(id) ?? 0);
    readSequences.set(id, read);
    acknowledged = true;
    const summary = conversations.value.find(c => c.id === id);
    const newest = Math.max(0, ...messages.value.filter(m => m.conversationId === id).map(m => m.proactiveSequence ?? 0));
    if (summary) summary.hasUnreadProactive = Math.max(newest, latestProactiveSequences.get(id) ?? 0) > read;
  } catch { /* A later visibility/poll event retries; the persistent marker remains unread. */ }
  finally {
    readBusy = false;
    if (acknowledged) proactiveVisibilityChanged();
  }
}
async function syncProactiveMessages(): Promise<void> {
  if (proactiveBusy || proactiveAbort.signal.aborted || document.visibilityState !== 'visible') return;
  proactiveBusy = true;
  try {
    const activity = await getProactiveActivity(proactiveAbort.signal);
    if (proactiveAbort.signal.aborted) return;
    const signature = JSON.stringify([...activity].sort((a,b) => a.conversationId.localeCompare(b.conversationId)));
    if (signature !== lastActivity) { if (activity.length) await refreshConversationHead(); lastActivity = signature; }
    for (const row of activity) {
      latestProactiveSequences.set(row.conversationId, Math.max(latestProactiveSequences.get(row.conversationId) ?? 0, row.lastProactiveSequence));
      const read = Math.max(readSequences.get(row.conversationId) ?? 0, row.readProactiveSequence);
      readSequences.set(row.conversationId, read);
      const summary = conversations.value.find(c => c.id === row.conversationId);
      if (summary) summary.hasUnreadProactive = (latestProactiveSequences.get(row.conversationId) ?? 0) > read;
      if (row.conversationId !== conversationId.value || isRestoring.value || selectedHasActiveTurn.value) continue;
      const after = Math.max(0, ...messages.value.map(m => m.proactiveSequence ?? 0));
      if (row.lastProactiveSequence <= after) continue;
      const incoming = await getProactiveMessages(row.conversationId, after, proactiveAbort.signal);
      if (proactiveAbort.signal.aborted || row.conversationId !== conversationId.value || isRestoring.value || selectedHasActiveTurn.value) continue;
      const ids = new Set(messages.value.map(m => m.serverId ?? m.id));
      selected.value.revision++;
      messages.value.push(...incoming.filter(m => !ids.has(m.id)).map(m => ({ ...m, serverId: m.id })));
      messages.value.sort((a,b) => new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime() || a.id.localeCompare(b.id));
      // Preserve the reader's scroll; incoming messages are marked only at actual visibility.
    }
    await nextTick(); observeProactiveMessages(); await markVisibleProactive();
  } catch { /* Network recovery uses the same bounded poll and foreground hooks. */ }
  finally { proactiveBusy = false; }
}
function scheduleProactiveSync(): void {
  clearTimeout(proactiveTimer);
  if (proactiveAbort.signal.aborted || document.visibilityState !== 'visible') return;
  proactiveTimer = setTimeout(async () => { await syncProactiveMessages(); scheduleProactiveSync(); }, 30000);
}
function proactiveVisibilityChanged(): void {
  if (proactiveReadFrame !== undefined) return;
  proactiveReadFrame = requestAnimationFrame(() => { proactiveReadFrame = undefined; void markVisibleProactive(); });
}
function proactiveForeground(): void { void syncProactiveMessages(); void markVisibleProactive(); scheduleProactiveSync(); }
watch(() => [conversationId.value, messages.value.length, isSidebarOpen.value, isRestoring.value], async () => { await nextTick(); observeProactiveMessages(); proactiveVisibilityChanged(); });

const deletingSelectedConversation = computed(() => isDeletingConversation.value && deleteTarget.value?.id === conversationId.value);
const canSend = computed(() => hasDraft(selected.value) && (!selectedHasActiveTurn.value || !!selected.value.editing) && !sentEdit.value && !isRestoring.value && !deletingSelectedConversation.value && !transcription.isBusy.value && !savingSpokenAction.value && emailConnectionState.value !== 'pending');
// While an answer runs, the round button sends a pending edit (which stops the answer) and otherwise stops.
const stopMode = computed(() => selectedHasActiveTurn.value && !(selected.value.editing && hasDraft(selected.value)));
const showErrorMessage = computed(() => !!errorMessage.value && ![
  emailConnectionState.value === 'failed' ? emailConnectionMessage.value : null,
  transcription.errorMessage.value,
  !voice.voiceAvailable.value ? voice.voiceMessage.value : null,
  toolStatusState.value === 'failed' ? toolStatusMessage.value : null
].includes(errorMessage.value));
watch(() => hasActiveTurn.value || transcription.isBusy.value || voice.isBusy.value, active => emit('activityChanged', active));
const canStartRecording = computed(() =>
  !selectedHasActiveTurn.value &&
  !sentEdit.value &&
  !isRestoring.value &&
  !deletingSelectedConversation.value &&
  !savingSpokenAction.value &&
  transcription.available.value &&
  (transcription.state.value === 'idle' || transcription.state.value === 'error'));
const conversationLabel = computed(() => {
  const title = activeConversationTitle.value?.trim() || 'Nova conversa';
  return title.length > 48 ? `${title.slice(0, 48).trimEnd()}...` : title;
});
const conversationCreatedLabel = computed(() => {
  if (!conversationId.value || !activeConversationCreatedAt.value) return null;
  const createdAt = new Date(activeConversationCreatedAt.value);
  if (Number.isNaN(createdAt.getTime())) return null;
  return `Criada em ${new Intl.DateTimeFormat('pt-BR', { day: 'numeric', month: 'long', year: 'numeric' }).format(createdAt)}`;
});
const COMPOSER_MAX_HEIGHT = 168;

function clearToolStatus(owner = selected.value): void {
  const timer = toolStatusTimers.get(owner);
  if (timer !== undefined) window.clearTimeout(timer);
  toolStatusTimers.delete(owner);
  owner.toolState = null;
  owner.toolMessage = null;
  owner.researchActive = false;
  owner.researchSites = new Map();
}

function showToolStatus(
  message: string, state: 'started' | 'completed' | 'failed', owner = selected.value, isResearch = false
): void {
  const sites = owner.researchSites;
  clearToolStatus(owner);
  owner.toolState = state;
  owner.toolMessage = message;
  owner.researchActive = isResearch;
  owner.researchSites = sites;
  if (state !== 'started') {
    toolStatusTimers.set(owner, window.setTimeout(() => {
      const observed = owner.researchSites;
      clearToolStatus(owner);
      owner.researchSites = observed;
    }, state === 'completed' ? 1500 : 2400));
  }
}

function rememberResearchJobs(id: string, snapshots: readonly ResearchJob[]): void {
  if (disposed || deletedConversations.has(id)) return;
  const previous = researchByConversation.get(id) ?? [];
  if (!previous.length && !snapshots.length) return;
  const jobs = new Map(previous.map(job => [job.id, job]));
  const owner = contexts.get(id);
  const hasMessage = (messageId: string): boolean => owner?.messages.some(message =>
    (message.serverId ?? message.id) === messageId) ?? false;
  let reconcile = false;
  for (const snapshot of snapshots) {
    if (!snapshot || snapshot.conversationId !== id) continue;
    const prior = jobs.get(snapshot.id);
    if (prior && (Date.parse(prior.updatedAt) > Date.parse(snapshot.updatedAt) ||
      !isResearchPending(prior) && isResearchPending(snapshot))) continue;
    jobs.set(snapshot.id, snapshot);
    // A locally accepted typed message gets its canonical user ID from the saved conversation.
    if (owner && ((!prior && !hasMessage(snapshot.userMessageId)) ||
      (snapshot.state === 'completed' && prior?.state !== 'completed' &&
        snapshot.resultMessageId && !hasMessage(snapshot.resultMessageId)))) reconcile = true;
  }
  const ordered = [...jobs.values()].sort((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt));
  researchByConversation.set(id, ordered.slice(0, 20));
  if (reconcile) conversationChanged(id, false);
  scheduleResearchRefresh();
}

async function refreshResearchJobs(id: string, ensureFresh = false): Promise<void> {
  if (disposed || deletedConversations.has(id) || document.visibilityState !== 'visible' || !navigator.onLine) return;
  const pending = pendingResearchReads.get(id);
  if (pending) {
    // A GET issued before the completed turn may not include its newly delegated job.
    if (ensureFresh) pending.refreshRequested = true;
    return;
  }
  const controller = new AbortController();
  const read = { controller, refreshRequested: false };
  pendingResearchReads.set(id, read);
  try {
    const jobs = await listResearchJobs(id, controller.signal);
    if (!controller.signal.aborted && Array.isArray(jobs)) rememberResearchJobs(id, jobs);
  } catch { /* Keep the most recent status on disconnect and retry while jobs are active. */ }
  finally {
    pendingResearchReads.delete(id);
    if (read.refreshRequested && !controller.signal.aborted) void refreshResearchJobs(id);
    scheduleResearchRefresh();
  }
}

function scheduleResearchRefresh(): void {
  clearTimeout(researchTimer);
  if (disposed || document.visibilityState !== 'visible' || !navigator.onLine) return;
  const running = [...researchByConversation].filter(([, jobs]) => jobs.some(isResearchPending));
  if (!running.length) return;
  researchTimer = setTimeout(async () => {
    await Promise.allSettled(running.map(([id]) => refreshResearchJobs(id)));
    scheduleResearchRefresh();
  }, 2300);
}

function researchForeground(): void {
  if (conversationId.value) void refreshResearchJobs(conversationId.value);
  scheduleResearchRefresh();
}

watch(conversationId, researchForeground);

async function stopBackgroundResearch(job: ResearchJob): Promise<void> {
  if (cancellingResearch.has(job.id)) return;
  cancellingResearch.add(job.id);
  try {
    rememberResearchJobs(job.conversationId, [await cancelResearchJob(job.id)]);
  } catch {
    const owner = contexts.get(job.conversationId);
    if (owner) owner.error = 'Não foi possível cancelar a pesquisa. Tente novamente.';
  } finally {
    cancellingResearch.delete(job.id);
  }
}

function scrollToLatest(protectUserScroll = false): void {
  const owner = selected.value;
  void nextTick(() => {
    const container = messagesContainer.value;
    if (!container || selected.value !== owner || !owner.following) return;
    // A scrollbar/assistive upward movement can precede the scroll event while
    // the continuously revealing text changes height. Do not overwrite it in
    // this animation frame. A growing tail cannot itself move scrollTop up.
    if (protectUserScroll && measuredScrollOwner === owner && container.clientHeight === lastViewportHeight && container.scrollHeight >= lastScrollHeight &&
        container.scrollTop < lastScrollTop - 48) {
      owner.following = false;
      owner.scrollTop = container.scrollTop;
      programmaticScrollTop = null;
      return;
    }
    // Scroll only this region. scrollIntoView also moved the host/viewport and
    // restarted smooth scrolling on every chunk and loading-state transition.
    container.scrollTop = container.scrollHeight;
    programmaticScrollTop = container.scrollTop;
    measuredScrollOwner = owner;
    lastScrollTop = container.scrollTop;
    lastScrollHeight = container.scrollHeight;
    lastViewportHeight = container.clientHeight;
    owner.scrollTop = container.scrollTop;
  });
}

function scrollToLatestDuringStream(): void {
  if (!selected.value.following) return;
  if (streamScrollFrame !== null) {
    return;
  }

  streamScrollFrame = requestAnimationFrame(() => {
    streamScrollFrame = null;
    scrollToLatest(true);
  });
}

function suspendFollowing(): void {
  selected.value.following = false;
  noteScrollIntent(-1);
  programmaticScrollTop = null;
}
function noteScrollIntent(direction: number): void {
  manualScroll = true;
  manualDirection = direction;
  manualScrollUntil = performance.now() + 1500;
}
function handleMessagesWheel(event: WheelEvent): void {
  if (event.deltaY < 0) suspendFollowing();
  else if (event.deltaY > 0) noteScrollIntent(1);
}
function handleMessagesTouchStart(event: TouchEvent): void {
  touchY = event.touches[0]?.clientY ?? null;
  noteScrollIntent(0);
}
function handleMessagesTouchMove(event: TouchEvent): void {
  const y = event.touches[0]?.clientY ?? null;
  if (y !== null && touchY !== null && y > touchY) suspendFollowing();
  else if (y !== null && touchY !== null && y < touchY) noteScrollIntent(1);
  touchY = y;
}
function handleMessagesKey(event: KeyboardEvent): void {
  if (event.target instanceof Element && event.target.closest('textarea, input, button, [contenteditable]')) return;
  if (['ArrowUp', 'PageUp', 'Home'].includes(event.key) || (event.key === ' ' && event.shiftKey)) suspendFollowing();
  else if (['ArrowDown', 'PageDown', 'End', ' '].includes(event.key)) noteScrollIntent(1);
}
function handleMessagesScroll(): void {
  const container = messagesContainer.value;
  if (!container) return;
  const top = container.scrollTop;
  // The end is the one last painted: text can grow between the reader's scroll and this event.
  const paintedHeight = measuredScrollOwner === selected.value ? Math.min(container.scrollHeight, lastScrollHeight) : container.scrollHeight;
  const nearEnd = paintedHeight - top - container.clientHeight <= 48;
  const ownScroll = programmaticScrollTop !== null && Math.abs(top - programmaticScrollTop) <= 1;
  const recentInput = manualScroll && performance.now() <= manualScrollUntil;
  // Scrollbar dragging and assistive navigation can scroll without DOM input
  // events. Stable geometry distinguishes them from reflow/keyboard resizing.
  const stableGeometry = measuredScrollOwner === selected.value && container.scrollHeight === lastScrollHeight && container.clientHeight === lastViewportHeight;
  const movingUp = top < lastScrollTop - 1;
  // A growing tail moves scrollTop neither way, so a jump during growth is the user's, up or back to the end.
  const jumpDuringGrowth = measuredScrollOwner === selected.value && Math.abs(top - lastScrollTop) > 48 && container.clientHeight === lastViewportHeight && container.scrollHeight >= lastScrollHeight;
  const userScroll = recentInput || stableGeometry || jumpDuringGrowth;
  if (!ownScroll && userScroll && movingUp) selected.value.following = false;
  if (nearEnd && !ownScroll && userScroll && !movingUp && (recentInput ? manualDirection >= 0 : top > lastScrollTop + 1)) selected.value.following = true;
  measuredScrollOwner = selected.value;
  lastScrollTop = top;
  lastScrollHeight = container.scrollHeight;
  lastViewportHeight = container.clientHeight;
  selected.value.scrollTop = top;
  programmaticScrollTop = null;
}

function restoreReadingPosition(owner: ConversationContext): void {
  manualScroll = false;
  void nextTick(() => {
    const container = messagesContainer.value;
    if (!container || selected.value !== owner) return;
    if (owner.following || owner.scrollTop === null) scrollToLatest();
    else {
      container.scrollTop = owner.scrollTop;
      measuredScrollOwner = owner;
      lastScrollTop = container.scrollTop;
      lastScrollHeight = container.scrollHeight;
      lastViewportHeight = container.clientHeight;
      programmaticScrollTop = container.scrollTop;
    }
  });
}

function focusNotificationMessage(messageId: string): boolean {
  const container = messagesContainer.value;
  const target = container?.querySelector<HTMLElement>(`[data-chat-message-id="${CSS.escape(messageId)}"]`);
  if (!container || !target) return false;
  const owner = selected.value;
  owner.following = false;
  manualScroll = false;
  container.scrollTop += target.getBoundingClientRect().top - container.getBoundingClientRect().top - 12;
  owner.scrollTop = container.scrollTop;
  programmaticScrollTop = container.scrollTop;
  measuredScrollOwner = owner;
  lastScrollTop = container.scrollTop;
  lastScrollHeight = container.scrollHeight;
  lastViewportHeight = container.clientHeight;
  target.focus({ preventScroll: true });
  setNoticeReference(owner, messageId);
  return true;
}

function handleMessagesLayout(): void {
  if (selected.value.following) { scrollToLatestDuringStream(); return; }
  const container = messagesContainer.value;
  if (!container) return;
  measuredScrollOwner = selected.value;
  lastScrollHeight = container.scrollHeight;
  lastViewportHeight = container.clientHeight;
  lastScrollTop = container.scrollTop;
}

// One row at rest. While writing, choosing a model or holding a draft, the text goes on top and the buttons below it.
// A computer has no on-screen keyboard to wait for, so it always shows the two rows.
const composerTouch = window.matchMedia('(pointer: coarse)').matches;
const isWriting = ref(false);
const isPickingModel = ref(false);
let composerMotion: Animation[] = [];
// A textarea cuts a long placeholder without an ellipsis, so the longest one that fits is used (narrow screens, large system text).
const COMPOSER_HINTS = ['Escreva para a Aegis', 'Falar com a Aegis', 'Mensagem', ''];
const composerHint = ref(COMPOSER_HINTS[0]);

function fitComposerHint(input: HTMLTextAreaElement): void {
  const pen = document.createElement('canvas').getContext('2d');
  if (!pen || !input.clientWidth) return;
  const style = getComputedStyle(input);
  pen.font = `${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
  const room = input.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight) - 1;
  composerHint.value = COMPOSER_HINTS.find(hint => pen.measureText(hint).width <= room) ?? '';
}

function resizeComposer(): void {
  nextTick(() => {
    const input = composerInput.value;
    const field = input?.parentElement;
    if (!input || !field) {
      return;
    }

    // Measured before anything changes, so an animation in progress continues from where it is.
    const before = field.getBoundingClientRect();
    const textBefore = input.getBoundingClientRect();
    const wasStacked = field.classList.contains('composer-field--stacked');
    composerMotion.forEach(motion => motion.cancel());
    composerMotion = [];

    const stacked = !composerTouch || isWriting.value || isPickingModel.value || !!draft.value;
    field.classList.toggle('composer-field--stacked', stacked);
    isComposerStacked.value = stacked;
    fitComposerHint(input);
    input.style.height = 'auto';
    isComposerScrollable.value = input.scrollHeight > COMPOSER_MAX_HEIGHT;
    input.style.height = `${Math.min(input.scrollHeight, COMPOSER_MAX_HEIGHT)}px`;

    const after = field.getBoundingClientRect();
    if (!before.height || Math.abs(before.height - after.height) < 1 || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    // The bottom edge stays still and the buttons with it: only the top edge moves, and the text goes along.
    const timing = { duration: 180, easing: 'cubic-bezier(0.2, 0, 0, 1)' };
    composerMotion.push(field.animate([{ height: `${before.height}px` }, { height: `${after.height}px` }], timing));
    if (wasStacked === stacked) return;
    const text = input.getBoundingClientRect();
    composerMotion.push(input.animate([
      { transform: `translate(${textBefore.left - text.left}px, ${(textBefore.top - before.bottom) - (text.top - after.bottom)}px)` },
      { transform: 'none' },
    ], timing));
    const picker = field.querySelector('.chat-model-picker');
    if (stacked && picker) composerMotion.push(picker.animate([{ opacity: 0 }, { opacity: 1 }], timing));
  });
}

function setPickingModel(active: boolean): void {
  isPickingModel.value = active;
  if (!active) isWriting.value = document.activeElement === composerInput.value;
  resizeComposer();
}

// Moving to another button of the bar keeps the rows until its click is done; the button must not leave from under the finger.
function leaveComposer(event: FocusEvent): void {
  if ((event.currentTarget as HTMLElement).contains(event.relatedTarget as Node | null)) return;
  isWriting.value = false;
  resizeComposer();
}

function settleComposer(): void {
  if (!composerTouch) return;
  void nextTick(() => {
    const writing = document.activeElement === composerInput.value;
    if (writing === isWriting.value) return;
    isWriting.value = writing;
    resizeComposer();
  });
}

function focusComposer(explicit = false): void {
  if (nativeComposerActive.value || isRestoring.value || (!explicit && (window.matchMedia('(pointer: coarse)').matches || clientEnvironment().processSessionId))) return;

  const owner = selected.value;
  // On touch, keep the immediate focus in the user activation when the existing
  // textarea is available; nextTick also covers the recording UI disappearing.
  if (explicit) composerInput.value?.focus({ preventScroll: true });
  void nextTick(() => {
    if (selected.value !== owner || (isSidebarOpen.value && sidebarDrawerQuery.matches)) return;
    composerInput.value?.focus({ preventScroll: true });
    if (explicit) composerInput.value?.setSelectionRange(draft.value.length, draft.value.length);
  });
}

function cancelRecording(): void {
  capture = null;
  transcription.discard();
  resizeComposer();
}

function insertTranscriptIntoDraft(transcript: string, intent: TranscriptionIntent): void {
  const text = transcript.trim();
  const session = capture;
  capture = null;
  if (!text || !session || selected.value !== session.owner || draft.value !== session.text) return;

  const current = session.text;
  const { start, end } = session;
  const before = current.slice(0, start);
  const after = current.slice(end);
  const leftSeparator = before && !/\s$/u.test(before) ? ' ' : '';
  const rightSeparator = after && !/^\s/u.test(after) ? ' ' : '';
  const insertion = `${leftSeparator}${text}${rightSeparator}`;
  draft.value = `${before}${insertion}${after}`;
  session.owner.replyToMessageId = session.replyToMessageId;

  if (intent === 'send' && (!session.spokenReminder || currentSpokenAction(session.owner))) {
    // The same submit path owns acceptance, idempotency and recoverable drafts.
    void handleSubmit();
    return;
  }

  void nextTick(() => {
    if (selected.value !== session.owner) return;
    const nextCursor = before.length + insertion.length;
    if (!hasNavigationLayer() && !document.querySelector('dialog[open]') && !(isSidebarOpen.value && sidebarDrawerQuery.matches)) {
      composerInput.value?.focus({ preventScroll: true });
    }
    composerInput.value?.setSelectionRange(nextCursor, nextCursor);
    resizeComposer();
  });
}

function syncViewportHeight(): void {
  const viewport = window.visualViewport;
  const height = viewport?.height ?? window.innerHeight;

  document.documentElement.style.setProperty('--app-viewport-height', `${height}px`);

  // Android's back gesture hides the keyboard and leaves the text focused. Without a keyboard the bar rests.
  if (tallest.width && tallest.width !== window.innerWidth) resizeComposer();
  if (tallest.width !== window.innerWidth) tallest = { width: window.innerWidth, height };
  if (!composerTouch) return;
  tallest.height = Math.max(tallest.height, height);
  const shown = tallest.height - height > 120;
  if (keyboardShown && !shown && document.activeElement === composerInput.value) composerInput.value?.blur();
  keyboardShown = shown;
}
let tallest = { width: 0, height: 0 };
let keyboardShown = false;

async function confirmEmailConnection(): Promise<void> {
  emailConnectionAbortController?.abort();
  const controller = new AbortController();
  emailConnectionAbortController = controller;
  emailConnectionState.value = 'pending';
  emailConnectionMessage.value = 'Conectando conta Google…';
  let connectedEmail: string | null = null;

  const result = await waitForEmailConnection(
    async (signal) => {
      const status = await getEmailStatus(signal);
      connectedEmail = status.emailAddress;
      return status.isConnected === true;
    },
    controller.signal
  );
  if (controller.signal.aborted) return;

  emailConnectionAbortController = null;
  emailConnectionState.value = result === 'connected' ? 'connected' : 'failed';
  emailConnectionMessage.value = result === 'connected'
    ? emailConnectionSuccessMessage(connectedEmail)
    : 'Não foi possível confirmar a conexão com a conta Google. Tente conectar novamente.';
}

function createLocalMessageId(): string {
  try {
    const randomUUID = globalThis.crypto?.randomUUID?.bind(globalThis.crypto);
    if (randomUUID) {
      return `local-${randomUUID()}`;
    }
  } catch {
    // The fallback below is enough for a temporary UI key.
  }

  return `local-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
}

function stageFiles(owner: ConversationContext, chosen: DraftAttachment[]): void {
  if (!chosen.length) return;
  // A picture the model cannot take stays out; the others chosen with it go in.
  const refused = chosen.map(oversizedImage).filter(Boolean).join(' ');
  const files = chosen.filter(file => !oversizedImage(file) || (releaseAttachment(file, true), false));
  try {
    checkAttachmentLimits([...owner.files, ...files]);
    owner.files.push(...files);
    for (const file of files) if (file.kind === 'file') measureImage(file, () => refuseOversized(owner, file));
    owner.error = refused || null;
  } catch (error) {
    files.forEach(file => releaseAttachment(file, true));
    owner.error = error instanceof Error ? error.message : 'Não foi possível anexar os arquivos.';
  }
}

// A file picked in the page is measured only after it is staged.
function refuseOversized(owner: ConversationContext, file: DraftAttachment): void {
  const refused = oversizedImage(file);
  if (!refused || !owner.files.some(item => item.localId === file.localId)) return;
  owner.files = owner.files.filter(item => item.localId !== file.localId);
  releaseAttachment(file, true);
  owner.error = refused;
}

function pasteFiles(event: ClipboardEvent): void {
  const clipboard = event.clipboardData;
  const files = Array.from(clipboard?.files ?? [], pickedFile);
  const link = files.length === 0 ? draftLink(clipboard?.getData('text/plain') ?? '') : null;
  if (!files.length && !link) return;
  event.preventDefault();
  stageFiles(selected.value, link ? [link] : files);
}

function dragFiles(event: DragEvent): void {
  if (!event.dataTransfer?.types.includes('Files')) return;
  event.preventDefault();
  if (event.type === 'drop') stageFiles(selected.value, Array.from(event.dataTransfer.files, pickedFile));
}

let receivingShare = false;
let shareRequested = false;
async function receiveSharedFiles(): Promise<void> {
  const take = clientEnvironment().takeSharedAttachments;
  if (!take || disposed) return;
  shareRequested = true;
  if (receivingShare || isRestoring.value) return;
  receivingShare = true;
  try {
    while (shareRequested && !disposed) {
      shareRequested = false;
      try {
        const result = await take();
        if (!result) return;
        // Chosen after the wait: the conversation may have been replaced while the files were read.
        const owner = selected.value;
        if (disposed) { result.files.forEach(file => releaseAttachment(sharedAttachmentFile(file))); return; }
        const attachments: DraftAttachment[] = result.files.map(sharedAttachmentFile);
        const sharedText: string[] = [];
        for (const text of result.texts ?? []) {
          const draftLines: string[] = [];
          for (const line of text.split(/\r?\n/)) {
            const link = draftLink(line);
            if (link) attachments.push(link);
            else draftLines.push(line);
          }
          const remaining = draftLines.join('\n').trim();
          if (remaining) sharedText.push(remaining);
        }
        stageFiles(owner, attachments);
        if (sharedText.length) owner.draft = [owner.draft, ...sharedText].filter(Boolean).join('\n');
        if (result.error) owner.error = result.error;
        if (selected.value === owner && (attachments.length || sharedText.length || result.error)) {
          closeSidebarDrawer();
          resizeComposer();
          window.dispatchEvent(new Event('aegis-show-shared-draft'));
        }
      } catch { if (!disposed) selected.value.error = 'Não foi possível ler o compartilhamento. Tente compartilhar novamente.'; }
    }
  } finally { receivingShare = false; }
}

// The Android photo picker returns the chosen files through the same intake as shared files; cancelling adds nothing.
async function pickGalleryMedia(): Promise<void> {
  const owner = selected.value;
  const pick = clientEnvironment().pickSharedMedia;
  if (!pick) return;
  try { await pick(); } catch { owner.error = 'Não foi possível abrir a galeria.'; return; }
  void receiveSharedFiles();
}

// The camera call ends when the camera returns, like the gallery's: the page then takes the photo itself.
// If the event or the promise is lost (page paused or reloaded), becoming visible or loading asks again.
let cameraOpened = false;
async function takeNativePhoto(): Promise<void> {
  const owner = selected.value;
  const take = clientEnvironment().takePhoto;
  if (!take) return;
  cameraOpened = true;
  try { await take(); } catch { cameraOpened = false; owner.error = 'Não foi possível abrir a câmera.'; return; }
  cameraOpened = false;
  void receiveSharedFiles();
}
function receiveAfterCamera(): void {
  if (cameraOpened && document.visibilityState === 'visible') { cameraOpened = false; void receiveSharedFiles(); }
}

function createLocalUserMessage(content: string, files: DraftAttachment[], conversation: string | null): LocalChatMessage {
  // Transport stores chunked files first and links after them. Match that history order
  // when reconciling the provisional message, even if the draft interleaved both kinds.
  const attachments = [...files.filter(file => file.kind === 'file'), ...files.filter(file => file.kind === 'link')];
  return reactive({
    id: createLocalMessageId(),
    conversationId: conversation ?? 'pending',
    role: 'user',
    content,
    attachments: attachments.map(file => {
      const picked = file.kind === 'file' && isImageType(file.type) ? file : undefined;
      // shortcut: the blob URL lives until reload; revoke it when the turn completes if sent images pile up.
      const localPreviewUrl = picked ? sentPreviewUrl(picked) : undefined;
      return { id: createLocalMessageId(), fileName: file.name, contentType: file.type, sizeBytes: file.size,
        linkUrl: file.kind === 'link' ? file.url : undefined, isImage: !!picked, localPreviewUrl,
        width: picked?.width ?? null, height: picked?.height ?? null };
    }),
    createdAt: new Date().toISOString(),
    model: null,
    pending: true
  });
}

function createLocalAssistantMessage(conversation: string | null): LocalChatMessage {
  return reactive({
    id: createLocalMessageId(),
    conversationId: conversation ?? 'pending',
    role: 'assistant',
    content: '',
    createdAt: new Date().toISOString(),
    model: null,
    pending: true,
    streaming: true
  });
}

// Network reception and visible text are deliberately independent. One bounded
// timer per actively revealing message coalesces bursts into real text prefixes.
type TextPresentation = {
  owner: ConversationContext; message: LocalChatMessage; reveal: StreamTextReveal;
  timer?: ReturnType<typeof setTimeout>; complete: boolean; floor: string; onSettled?: () => void;
};
const textPresentations = new Map<LocalChatMessage, TextPresentation>();
const reducedStreamMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
function createPresentation(owner: ConversationContext, message: LocalChatMessage, floor = '', onSettled?: () => void): TextPresentation {
  const presentation: TextPresentation = { owner, message, reveal: new StreamTextReveal(), complete: false, floor, onSettled };
  textPresentations.set(message, presentation);
  return presentation;
}
function renderPresentation(p: TextPresentation, text: string): void {
  // A snapshot that reached the screen before the local stream must never rewind.
  if (p.floor && p.floor.startsWith(text) && text.length < p.floor.length) return;
  p.floor = '';
  if (p.message.content !== text) {
    p.message.content = text;
    if (selected.value === p.owner) scrollToLatestDuringStream();
  }
}
function settlePresentation(p: TextPresentation, flush = false): void {
  if (textPresentations.get(p.message) !== p) return;
  clearTimeout(p.timer); p.timer = undefined;
  if (flush) renderPresentation(p, p.reveal.finish());
  p.message.streaming = false;
  textPresentations.delete(p.message);
  if (!disposed) p.onSettled?.();
}
function pumpPresentation(p: TextPresentation): void {
  p.timer = undefined;
  if (disposed || textPresentations.get(p.message) !== p) return;
  if (!p.owner.messages.includes(p.message)) { settlePresentation(p); return; }
  const immediate = reducedStreamMotion.matches || document.visibilityState !== 'visible' || selected.value !== p.owner;
  renderPresentation(p, immediate ? p.reveal.finish() : p.reveal.step(performance.now()));
  if (p.reveal.pending) p.timer = setTimeout(() => pumpPresentation(p), STREAM_FRAME_MS);
  else if (p.complete) settlePresentation(p);
}
function appendPresentation(p: TextPresentation, text: string): void {
  p.reveal.append(text, performance.now());
  if (p.timer !== undefined) return;
  if (reducedStreamMotion.matches || document.visibilityState !== 'visible' || selected.value !== p.owner) pumpPresentation(p);
  else p.timer = setTimeout(() => pumpPresentation(p), STREAM_FRAME_MS);
}
function completePresentation(p: TextPresentation): void {
  p.complete = true;
  if (!p.reveal.pending) settlePresentation(p);
  else if (p.timer === undefined) pumpPresentation(p);
}
function flushPresentationOnHidden(): void {
  if (document.visibilityState === 'visible') return;
  nativeResearch.value = null;
  for (const p of textPresentations.values()) { clearTimeout(p.timer); pumpPresentation(p); }
}

// Native Windows hands-free sends only committed segments of an accepted turn.
// Existing server snapshots still own history/metadata; the streaming marker
// prevents a full snapshot from jumping ahead of this message's presentation.
type NativeVoiceTurn = {
  protocol: NativeVoiceSegments; owner: ConversationContext; presentation?: TextPresentation; generationDone: boolean;
  researchSites: Map<string, number>;
};
const nativeVoiceTurns = new Map<string, NativeVoiceTurn>();
const nativeResearch = ref<{ turnId: string; conversationId: string; status: NativeVoiceToolStatus; sites: ReturnType<typeof topResearchSites> } | null>(null);
const selectedNativeResearch = computed(() => nativeResearch.value?.conversationId === selected.value.id ? nativeResearch.value : null);
let nativeResearchTimer: ReturnType<typeof setTimeout> | undefined;
const closedNativeVoiceTurns = new Set<string>();
function rememberClosedNativeTurn(id: string): void {
  closedNativeVoiceTurns.add(id);
  if (closedNativeVoiceTurns.size > 64) closedNativeVoiceTurns.delete(closedNativeVoiceTurns.values().next().value!);
}
function finishNativeVoiceTurn(turnId: string, interrupted = false, reconcile = true): void {
  const turn = nativeVoiceTurns.get(turnId);
  if (nativeResearch.value?.turnId === turnId) {
    clearTimeout(nativeResearchTimer);
    if (!interrupted && turn?.generationDone && nativeResearch.value.status.category === 'web_search' && nativeResearch.value.sites.length &&
      nativeResearch.value.status.state !== 'failed') {
      nativeResearch.value = { ...nativeResearch.value, status: { category: 'web_search', state: 'completed', message: 'Pesquisa concluída.' } };
      nativeResearchTimer = setTimeout(() => {
        if (nativeResearch.value?.turnId === turnId) nativeResearch.value = null;
      }, 1500);
    } else nativeResearch.value = null;
  }
  if (!turn) { rememberClosedNativeTurn(turnId); return; }
  nativeVoiceTurns.delete(turnId); rememberClosedNativeTurn(turnId);
  if (turn.presentation) {
    if (!turn.generationDone || interrupted) {
      // Commit boundaries, not the displayed prefix, are authoritative at interruption.
      settlePresentation(turn.presentation, true);
      if (!turn.generationDone && interrupted) turn.presentation.message.interrupted = true;
    } else completePresentation(turn.presentation);
  }
  if (reconcile) conversationChanged(turn.protocol.conversationId, false, turn.generationDone);
}
function acceptNativeVoiceStream(payload: unknown): void {
  const event = parseNativeVoiceStreamEvent(payload);
  if (!event || disposed) return;
  const conversation = event.conversationId;
  if (conversation && deletedConversations.has(conversation)) return;
  if (closedNativeVoiceTurns.has(event.turnId)) {
    if (conversation && (event.type === 'done' || event.type === 'error' || event.type === 'interrupted')) conversationChanged(conversation, false);
    return;
  }
  let turn = nativeVoiceTurns.get(event.turnId);
  if (!turn && conversation && (event.type === 'conversation' || event.type === 'final_segment' && event.sequence === 0)) {
    // One node has at most one live microphone interaction. Complete old display
    // tails without allowing a late event to attach to the new turn.
    for (const id of [...nativeVoiceTurns.keys()]) finishNativeVoiceTurn(id, true);
    const owner = contexts.get(conversation) ?? createConversationContext(conversation);
    if (!contexts.has(conversation)) contexts.set(conversation, owner);
    turn = { owner, protocol: new NativeVoiceSegments(event.turnId, conversation), generationDone: false, researchSites: new Map() };
    nativeVoiceTurns.set(event.turnId, turn);
    if (event.type === 'conversation' && conversation !== conversationId.value)
      navigateNativeVoiceConversation(conversation);
    conversationChanged(conversation, false);
  }
  if (!turn) {
    if (event.type === 'tool_status' || event.type === 'web_research_sources') return; // Progress cannot establish a turn.
    if (conversation) conversationChanged(conversation, false);
    if (event.type !== 'conversation' && event.type !== 'final_segment') rememberClosedNativeTurn(event.turnId);
    return;
  }
  if (!turn.protocol.matches(event)) return;
  if (event.type === 'conversation') return;
  if (event.type === 'web_research_sources') {
    turn.researchSites = mergeResearchSites(turn.researchSites, event.sources ?? []);
    if (nativeResearch.value?.turnId === event.turnId)
      nativeResearch.value = { ...nativeResearch.value, sites: topResearchSites(turn.researchSites) };
    return;
  }
  if (event.type === 'tool_status') {
    if (event.toolStatus && conversation) {
      nativeResearch.value = { turnId: event.turnId, conversationId: conversation, status: event.toolStatus, sites: topResearchSites(turn.researchSites) };
      if (selected.value === turn.owner) scrollToLatestDuringStream();
    }
    return;
  }
  if (event.type === 'final_segment') {
    const text = turn.protocol.append(event);
    if (text === null || !event.assistantMessageId) { finishNativeVoiceTurn(event.turnId, true); return; }
    if (!text) return; // A byte-identical duplicate event is idempotent.
    if (!turn.presentation) {
      const existing = turn.owner.messages.find(message => (message.serverId ?? message.id) === event.assistantMessageId);
      if (existing && existing.role !== 'assistant') { finishNativeVoiceTurn(event.turnId, true); return; }
      const message: LocalChatMessage = existing ?? reactive({ id: event.assistantMessageId, serverId: event.assistantMessageId,
        conversationId: turn.protocol.conversationId, role: 'assistant', content: '', createdAt: new Date().toISOString(), pending: false, streaming: true });
      message.streaming = true;
      if (!existing) turn.owner.messages.push(message);
      const id = turn.protocol.conversationId;
      turn.presentation = createPresentation(turn.owner, message, existing?.content ?? '', () => {
        // Once the local animation no longer protects content, refresh metadata
        // from the authoritative saved row (no additional polling).
        if (contexts.has(id) && !deletedConversations.has(id)) conversationChanged(id, false);
      });
    }
    appendPresentation(turn.presentation, text);
  } else if (event.type === 'done') {
    turn.generationDone = true;
    finishNativeVoiceTurn(event.turnId);
  } else finishNativeVoiceTurn(event.turnId, event.type !== 'ignored');
}
function clearNativeVoiceStreams(reconcile = false): void {
  for (const id of [...nativeVoiceTurns.keys()]) finishNativeVoiceTurn(id, true, reconcile);
}


function cancelMemoryActivityPolling(): void {
  memoryActivityGeneration++;
  memoryActivityAbort?.abort();
  memoryActivityAbort = null;
}

function startMemoryActivityPolling(message: LocalChatMessage): void {
  cancelMemoryActivityPolling();
  if (!message.memoryActivity?.pending || !message.serverId) return;
  const generation = memoryActivityGeneration;
  const messageId = message.serverId;
  const initialConversationId = message.conversationId;
  const controller = new AbortController();
  memoryActivityAbort = controller;
  const active = (): boolean => generation === memoryActivityGeneration &&
    conversationId.value === initialConversationId &&
    messages.value.includes(message) && message.serverId === messageId &&
    !controller.signal.aborted;
  void pollMemoryActivity(
    (signal) => getMemoryActivity(messageId, signal),
    (snapshot) => { message.memoryActivity = snapshot; },
    controller.signal,
    active
  );
}

function resumeMemoryActivityPolling(): void {
  const latest = [...messages.value].reverse().find((message) => message.role === 'assistant');
  if (latest) startMemoryActivityPolling(latest);
}

let primaryAbort: AbortController | null = null;
let primaryLookup: Promise<string | null> | null = null;
function resolvePrimaryConversation(): Promise<string | null> {
  if (disposed || primaryConversationId.value || !props.usePrimaryConversation)
    return Promise.resolve(primaryConversationId.value);
  if (primaryLookup) return primaryLookup;
  const controller = primaryAbort = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 5000);
  primaryLookup = getPrimaryConversation(controller.signal)
    .then(id => { if (!disposed && id) primaryConversationId.value = id; return id; })
    .catch(() => null)
    .finally(() => { clearTimeout(timeout); primaryLookup = null; primaryAbort = null; });
  return primaryLookup;
}

async function restoreConversation(): Promise<void> {
  if (conversationId.value) {
    void resolvePrimaryConversation();
    await openConversation(conversationId.value, true);
    return;
  }
  if (!props.usePrimaryConversation) return;
  const owner = selected.value;
  const revision = conversationLoad;
  isRestoring.value = true;
  try {
    const id = await resolvePrimaryConversation();
    if (id && !disposed && revision === conversationLoad && !explicitDestination && !hasDraft(owner))
      await openConversation(id, true);
  } finally {
    if (!disposed && revision === conversationLoad) isRestoring.value = false;
  }
}

function recoverPrimaryConversation(removedId: string): void {
  if (primaryConversationId.value !== removedId) return;
  primaryConversationId.value = null;
  void resolvePrimaryConversation();
}

let summaryRevision = 0;
const summaryRevisions = new Map<string, number>();
function mergeConversationSummary(summary: ConversationSummary): void {
  if (deletedConversations.has(summary.id)) return;
  summaryRevisions.set(summary.id, ++summaryRevision);
  const context = contexts.get(summary.id);
  if (context) { context.title = summary.title ?? 'Nova conversa'; context.createdAt = summary.createdAt; }
  if (summary.id === conversationId.value) activeConversationCreatedAt.value = summary.createdAt;
  const withoutCurrent = conversations.value.filter((conversation) => conversation.id !== summary.id);
  conversations.value = [summary, ...withoutCurrent].sort((first, second) => {
    const dateDifference = new Date(second.updatedAt).getTime() - new Date(first.updatedAt).getTime();
    return dateDifference || second.id.localeCompare(first.id);
  });
}

function applyRemoteConversationDeletion(id: string): void {
  researchByConversation.delete(id);
  pendingResearchReads.get(id)?.controller.abort();
  for (const [turnId, turn] of nativeVoiceTurns) if (turn.protocol.conversationId === id) finishNativeVoiceTurn(turnId, true, false);
  deletedConversations.add(id);
  summaryRevisions.set(id, ++summaryRevision);
  const owner = contexts.get(id);
  contexts.delete(id);
  drafts.forget(id);
  conversations.value = conversations.value.filter(row => row.id !== id);
  let recovery: ConversationContext | undefined;
  // The edit being sent, the bar and the draft set aside: none of the text or files is lost.
  const parts = owner ? [stoppingForEdit.get(owner), owner, owner.editing && { draft: owner.editing.stash, files: owner.editing.files }].filter(part => !!part) : [];
  const text = parts.map(part => part.draft).filter(Boolean).join('\n');
  const files = parts.flatMap(part => part.files);
  if (text.trim() || files.length) {
    recovery = createConversationContext(null, '');
    recovery.draft = text;
    recovery.files = files;
    unsentConversations.value = [...unsentConversations.value.filter(context => context !== owner), recovery];
  }
  if (conversationId.value === id) {
    startNewConversation(false);
    if (recovery) {
      selected.value = recovery;
      resizeComposer();
      restoreReadingPosition(recovery);
    }
  }
  if (infoTarget.value?.id === id) infoTarget.value = null;
  if (renameTarget.value?.id === id) renameTarget.value = null;
  if (deleteTarget.value?.id === id) deleteTarget.value = null;
  recoverPrimaryConversation(id);
}

// Invalidation never navigates to an unrelated chat or replaces a live turn.
const conversationSync = new ConversationSyncQueue<{ snapshot: Conversation | null; revision: number; summaryRevision: number }>(async id => {
  const revision = contexts.get(id)?.revision ?? 0;
  const summaryRevision = summaryRevisions.get(id) ?? 0;
  try {
    return { snapshot: await getConversation(id), revision, summaryRevision };
  } catch (error) {
    if (error instanceof AegisApiError && error.status === 404) return { snapshot: null, revision, summaryRevision };
    throw error;
  }
}, (id, { snapshot, revision, summaryRevision }) => {
  if (disposed || deletedConversations.has(id)) return true;
  const owner = contexts.get(id);
  if ((owner && owner.revision !== revision) || (summaryRevisions.get(id) ?? 0) !== summaryRevision) return false;
  if (!snapshot) { applyRemoteConversationDeletion(id); return true; }
  mergeConversationSummary({ ...conversations.value.find(row => row.id === id), id,
    title: snapshot.title, titleSource: snapshot.titleSource, createdAt: snapshot.createdAt,
    updatedAt: snapshot.updatedAt, messageCount: snapshot.messages.length,
    lastMessagePreview: snapshot.messages.at(-1)?.content ?? null });
  if (owner) {
    owner.revision++;
    owner.messages = mergeConversationMessages(owner.messages, snapshot.messages);
    owner.remoteUpdatedAt = snapshot.updatedAt;
    owner.remoteMessageCount = snapshot.messages.length;
    setBackgroundRunning(owner, snapshot.runningTurnIds ?? []);
    owner.loaded = true;
    if (owner === selected.value) { resumeMemoryActivityPolling(); void nextTick(observeProactiveMessages); }
  }
  return true;
}, id => disposed || [...activeTurns.values()].some(turn => turn.owner.id === id), schedulePushRecovery);
let conversationSyncTimer: ReturnType<typeof setTimeout> | undefined;
const conversationRetryTimers = new Map<string, ReturnType<typeof setTimeout>>();
// Re-reads a conversation while the server still runs one of its answers; the answer then appears in the sync.
const backgroundPolls = new Map<string, ReturnType<typeof setTimeout>>();
const BACKGROUND_POLL_MS = 2500;
function setBackgroundRunning(owner: ConversationContext, ids: string[]): void {
  owner.runningTurnIds = ids;
  if (ids.length && owner.id && !backgroundPolls.has(owner.id)) {
    const id = owner.id;
    backgroundPolls.set(id, setTimeout(() => { backgroundPolls.delete(id); conversationChanged(id, false); }, BACKGROUND_POLL_MS));
  }
}
function flushConversationChanges(): void { void conversationSync.flush(); }
function resetConversationChanges(): void {
  clearNativeVoiceStreams();
  conversationSync.reset(); clearTimeout(conversationSyncTimer); clearTimeout(pushRecoveryTimer); pushRecoveryTimer = undefined;
  for (const timer of conversationRetryTimers.values()) clearTimeout(timer);
  conversationRetryTimers.clear();
  for (const timer of backgroundPolls.values()) clearTimeout(timer);
  backgroundPolls.clear();
}
const creditNotice = ref('');
let creditNoticeRead = 0;
// Read on opening, on return to the app and after each answer. A failed read keeps the line as it was.
async function refreshCreditNotice(): Promise<void> {
  const read = ++creditNoticeRead;
  try {
    const text = creditNoticeText(await getChatModelSettings());
    if (read === creditNoticeRead) creditNotice.value = text;
  } catch { /* The next answer reads it again. */ }
}

function conversationChanged(id: string, awaitTitle = true, refreshAfterTurn = false): void {
  if (deletedConversations.has(id)) return;
  if (refreshAfterTurn || conversationId.value === id || researchByConversation.has(id)) void refreshResearchJobs(id, refreshAfterTurn);
  if (refreshAfterTurn) void refreshCreditNotice();
  conversationSync.invalidate(id);
  clearTimeout(conversationSyncTimer);
  conversationSyncTimer = setTimeout(flushConversationChanges, 120);
  // Legacy/native local invalidations need bounded title reconciliation; a server
  // push announces the title commit separately, so retry only failed reads.
  const previous = conversationRetryTimers.get(id);
  if (previous !== undefined) clearTimeout(previous);
  conversationRetryTimers.delete(id);
  if (!awaitTitle) return;
  const retry = (attempt: number): void => {
    conversationRetryTimers.set(id, setTimeout(async () => {
      conversationRetryTimers.delete(id);
      if (disposed || deletedConversations.has(id)) return;
      conversationSync.invalidate(id); await conversationSync.flush();
      const summary = conversations.value.find(row => row.id === id);
      if (attempt < 3 && (conversationSync.pending(id) || !summary || summary.titleSource === 'default' || !summary.title || summary.title === 'Nova conversa')) retry(attempt + 1);
    }, attempt === 0 ? 1800 : 3400));
  };
  retry(0);
}
async function reconcileConversations(allKnown = false): Promise<void> {
  if (disposed || document.visibilityState !== 'visible') return;
  if (allKnown) for (const [id, owner] of contexts) {
    if (owner.loaded && !deletedConversations.has(id)) conversationSync.invalidate(id);
  }
  if (selected.value.id && !conversationSync.pending(selected.value.id)) conversationSync.invalidate(selected.value.id);
  await Promise.allSettled([refreshConversationHead(allKnown), conversationSync.flush()]);
  schedulePushRecovery();
}
watch(() => [...activeTurns.values()].map(turn => turn.owner.id).filter((id): id is string => !!id), (current, previous) => {
  for (const id of new Set([...current, ...previous])) if (conversationSync.pending(id)) conversationSync.invalidate(id);
  flushConversationChanges();
});

let conversationHeadRead: Promise<void> | undefined;
let conversationHeadAbort: AbortController | undefined;
let conversationHeadTimer: ReturnType<typeof setTimeout> | undefined;
let requestedReconciliation = 0;
let completedReconciliation = 0;
let pushRecoveryTimer: ReturnType<typeof setTimeout> | undefined;
let pushRecoveryDelay = 1000;

function summaryUnchanged(previous: ConversationSummary | undefined, incoming: ConversationSummary): boolean {
  return previous !== undefined && previous.title === incoming.title && previous.titleSource === incoming.titleSource &&
    previous.createdAt === incoming.createdAt && previous.updatedAt === incoming.updatedAt &&
    previous.messageCount === incoming.messageCount && previous.lastMessagePreview === incoming.lastMessagePreview &&
    previous.hasUnreadProactive === incoming.hasUnreadProactive;
}

function refreshConversationHead(allKnown = false): Promise<void> {
  if (disposed) return Promise.resolve();
  if (allKnown) requestedReconciliation++;
  if (conversationHeadRead) return conversationHeadRead;
  const reconcileRevision = requestedReconciliation;
  const controller = new AbortController();
  conversationHeadAbort = controller;
  const timeout = setTimeout(() => controller.abort(), 8000);
  const revision = summaryRevision;
  conversationHeadRead = (async () => {
    const page = await getConversations(30, null, controller.signal);
    if (disposed || controller.signal.aborted) return;
    const previous = new Map(conversations.value.map(summary => [summary.id, summary]));
    // Retain loaded pages. If an entirely new head displaced every known row,
    // restart pagination from that head so the intervening rows remain reachable.
    if (previous.size === 0 || (page.hasMore && !page.items.some(row => previous.has(row.id)))) {
      nextHistoryCursor.value = page.nextCursor ?? null;
      hasMoreHistory.value = page.hasMore;
    }
    for (const summary of page.items) {
      if (deletedConversations.has(summary.id) || (summaryRevisions.get(summary.id) ?? 0) > revision) continue;
      const old = previous.get(summary.id);
      if (!summaryUnchanged(old, summary)) mergeConversationSummary(summary);
      const owner = contexts.get(summary.id);
      const messageCountChanged = old?.messageCount !== summary.messageCount;
      // Only fetch a detail snapshot when a loaded context is behind the server.
      // The existing queue defers this work during a local streaming turn.
      if (owner?.loaded && (owner.remoteUpdatedAt !== summary.updatedAt ||
          (messageCountChanged && owner.remoteMessageCount !== summary.messageCount)) &&
          !conversationSync.pending(summary.id)) conversationSync.invalidate(summary.id);
    }
    if (reconcileRevision > completedReconciliation) {
      completedReconciliation = reconcileRevision;
      const incoming = new Set(page.items.map(row => row.id));
      // Reconnection recovered the recent head; reconcile older rows already
      // loaded in the sidebar too, including deletions missed while disconnected.
      for (const id of previous.keys()) if (!incoming.has(id) && !deletedConversations.has(id) && !conversationSync.pending(id))
        conversationSync.invalidate(id);
    }
    flushConversationChanges();
  })().finally(() => {
    clearTimeout(timeout);
    conversationHeadRead = undefined;
    if (conversationHeadAbort === controller) conversationHeadAbort = undefined;
    schedulePushRecovery();
  });
  return conversationHeadRead;
}

// Retry failed invalidations only. No timer remains once the push channel's
// outstanding work is reconciled, even if a GET failed while the socket stayed online.
function schedulePushRecovery(): void {
  const headDirty = requestedReconciliation > completedReconciliation;
  const active = props.conversationPushActive && !disposed && document.visibilityState === 'visible' && navigator.onLine;
  const needsRetry = active && ((headDirty && !conversationHeadRead) || conversationSync.retryable());
  if (!needsRetry) {
    clearTimeout(pushRecoveryTimer);
    pushRecoveryTimer = undefined;
    if (!active || (!headDirty && !conversationSync.hasPending())) pushRecoveryDelay = 1000;
    return;
  }
  if (pushRecoveryTimer !== undefined) return;
  pushRecoveryTimer = setTimeout(async () => {
    pushRecoveryTimer = undefined;
    if (disposed || !props.conversationPushActive || document.visibilityState !== 'visible' || !navigator.onLine) { schedulePushRecovery(); return; }
    pushRecoveryDelay = Math.min(pushRecoveryDelay * 2, 30000);
    await Promise.allSettled([
      requestedReconciliation > completedReconciliation ? refreshConversationHead() : Promise.resolve(),
      conversationSync.flush()
    ]);
    schedulePushRecovery();
  }, pushRecoveryDelay);
}

// Native Android writes already emit a targeted local invalidation. Poll less
// frequently there, and only while its Activity is actually in the foreground.
function scheduleConversationHeadSync(immediate = false): void {
  clearTimeout(conversationHeadTimer);
  if (disposed || document.visibilityState !== 'visible' || !navigator.onLine) return;
  if (props.conversationPushActive) {
    if (immediate) void reconcileConversations(true);
    return;
  }
  const foreground = clientEnvironment().isForeground;
  conversationHeadTimer = setTimeout(async () => {
    if (disposed || document.visibilityState !== 'visible' || props.conversationPushActive) return;
    try {
      if (!foreground || await foreground()) await refreshConversationHead();
    } catch { /* The next bounded poll or reconnect retries. */ }
    scheduleConversationHeadSync();
  }, immediate ? 0 : foreground ? 15000 : 5000);
}

function conversationHeadForeground(): void {
  scheduleConversationHeadSync(true);
  schedulePushRecovery();
  if (document.visibilityState === 'visible') void refreshCreditNotice();
}
watch(() => props.conversationPushActive, active => {
  if (active) {
    for (const timer of historyRefreshTimers.values()) clearTimeout(timer);
    historyRefreshTimers.clear();
  }
  scheduleConversationHeadSync(true);
  schedulePushRecovery();
});

async function loadConversationHistory(reset = false): Promise<void> {
  if (isLoadingHistory.value) {
    if (reset) historyReloadRequested = true;
    return;
  }

  if (!reset && !hasMoreHistory.value) {
    return;
  }

  isLoadingHistory.value = true;
  historyErrorMessage.value = null;

  try {
    const revision = summaryRevision;
    const page = await getConversations(30, reset ? null : nextHistoryCursor.value);
    if (disposed) return;
    const updatedDuringRead = conversations.value.filter(row => (summaryRevisions.get(row.id) ?? 0) > revision);
    const incoming = reset ? [...updatedDuringRead, ...page.items] : [...updatedDuringRead, ...conversations.value, ...page.items];
    const seen = new Set<string>();
    conversations.value = incoming.filter((conversation) => {
      if (seen.has(conversation.id) || deletedConversations.has(conversation.id)) {
        return false;
      }

      seen.add(conversation.id);
      return true;
    }).sort((a, b) => new Date(b.updatedAt).getTime() - new Date(a.updatedAt).getTime() || b.id.localeCompare(a.id));
    for (const summary of page.items) if ((summaryRevisions.get(summary.id) ?? 0) <= revision) summaryRevisions.set(summary.id, ++summaryRevision);
    nextHistoryCursor.value = page.nextCursor ?? null;
    hasMoreHistory.value = page.hasMore;

    const active = conversations.value.find((conversation) => conversation.id === conversationId.value);
    if (active) {
      activeConversationTitle.value = active.title ?? 'Nova conversa';
      activeConversationCreatedAt.value = active.createdAt;
    }
  } catch {
    historyErrorMessage.value = 'Não foi possível carregar o histórico.';
  } finally {
    isLoadingHistory.value = false;
    if (!disposed && historyReloadRequested) { historyReloadRequested = false; void loadConversationHistory(true); }
  }
}

function refreshHistoryAfterResponse(ownerId: string): void {
  if (props.conversationPushActive) return;
  const existing = historyRefreshTimers.get(ownerId);
  if (existing !== undefined) window.clearTimeout(existing);
  const refresh = async (attempt: number): Promise<void> => {
    historyRefreshTimers.delete(ownerId);
    if (disposed || deletedConversations.has(ownerId)) return;
    await loadConversationHistory(true);
    const title = conversations.value.find(c => c.id === ownerId)?.title?.trim();
    if (disposed || props.conversationPushActive || attempt >= 4 || deletedConversations.has(ownerId) || (title && title !== 'Nova conversa')) return;
    historyRefreshTimers.set(ownerId, window.setTimeout(() => { void refresh(attempt + 1); }, attempt === 0 ? 1800 : 3400));
  };
  void refresh(0);
}

function setSidebarOpen(open: boolean): void {
  isSidebarOpen.value = open;
  void nextTick(() => {
    document.querySelector<HTMLButtonElement>(open ? '#sidebar-collapse-button' : '#sidebar-expand-button')?.focus({ preventScroll: true });
  });
}

// The map is loaded when first opened, so the chat bundle does not grow with it.
const MemoryMapView = defineAsyncComponent(() => import('../components/MemoryMapView.vue'));
const isMemoryMapOpen = ref(false);
function openMemoryMap(): void {
  closeSidebarDrawer();
  isMemoryMapOpen.value = true;
}

function closeSidebarDrawer(): void {
  if (sidebarDrawerQuery.matches) isSidebarOpen.value = false;
}

async function openConversation(targetConversationId: string, restoring = false, refresh = false): Promise<void> {
  if (!restoring && !refresh && targetConversationId === conversationId.value && !isRestoring.value) {
    closeSidebarDrawer();
    return;
  }
  dismissKeyboard();
  cancelMemoryActivityPolling();
  cancelRecording();
  stopPlayback();
  const request = ++conversationLoad;
  const previous = selected.value;
  const owner = contexts.get(targetConversationId) ?? createConversationContext(targetConversationId);
  contexts.set(targetConversationId, owner);
  selected.value = owner;
  rememberConversation(targetConversationId);
  feedbackTarget.value = null;
  feedbackErrorMessage.value = null;
  feedbackStatusByMessageId.value = {};
  closeSidebarDrawer();
  resizeComposer();

  // A history response must never replace the live messages of its own turn.
  if ([...activeTurns.values()].some(turn => turn.owner === owner)) {
    isRestoring.value = false;
    restoreReadingPosition(owner);
    return;
  }
  isRestoring.value = !owner.loaded;
  const revision = owner.revision;
  const metadataRevision = summaryRevisions.get(targetConversationId) ?? 0;
  try {
    const conversation = await getConversation(targetConversationId);
    if (request !== conversationLoad || selected.value !== owner || owner.revision !== revision) return;
    if ((summaryRevisions.get(targetConversationId) ?? 0) === metadataRevision) {
      owner.title = conversation.title ?? 'Nova conversa';
      owner.createdAt = conversation.createdAt;
    }
    owner.revision++;
    owner.messages = mergeConversationMessages(owner.messages, conversation.messages);
    owner.remoteUpdatedAt = conversation.updatedAt;
    owner.remoteMessageCount = conversation.messages.length;
    setBackgroundRunning(owner, conversation.runningTurnIds ?? []);
    owner.loaded = true;
    resumeMemoryActivityPolling();
  } catch {
    if (request !== conversationLoad || selected.value !== owner || owner.revision !== revision) return;
    owner.error = restoring ? 'Não foi possível carregar a conversa anterior.' : 'Não foi possível abrir esta conversa.';
    if (!owner.loaded) {
      selected.value = previous !== owner ? previous : newConversation;
      selected.value.error = owner.error;
      rememberConversation(selected.value.id ?? null);
      isRestoring.value = false;
      resizeComposer();
      restoreReadingPosition(selected.value);
    }
  } finally {
    if (request === conversationLoad && selected.value === owner) {
      isRestoring.value = false;
      restoreReadingPosition(owner);
    }
  }
}

function associateTurnConversation(turn: ActiveTurn, id: string, titleSource?: string | null): void {
  const owner = turn.owner;
  owner.id = id;
  owner.createdAt ??= turn.user.createdAt;
  owner.loaded = true;
  contexts.set(id, owner);
  turn.user.conversationId = id;
  turn.user.pending = false;
  turn.assistant.conversationId = id;
  turn.accepted = true;
  owner.retry?.files.forEach(file => releaseAttachment(file));
  owner.retry = null;
  if (owner === selected.value) rememberConversation(id);
  const previous = conversations.value.find(c => c.id === id);
  mergeConversationSummary({ ...previous, titleSource: titleSource ?? previous?.titleSource, id, title: owner.title ?? previous?.title, createdAt: owner.createdAt,
    updatedAt: new Date().toISOString(), messageCount: Math.max(owner.messages.length, previous?.messageCount ?? 0),
    lastMessagePreview: turn.user.content });
}

// After a failure whose outcome is unknown, ask the server what it holds: was this prompt stored, or is the edited message gone?
async function readSavedOutcome(conversationId: string, content: string, before: LocalChatMessage[], replaceId: string | null): Promise<'saved' | 'gone' | 'unknown'> {
  const conversation = await getConversation(conversationId).catch(() => null);
  if (!conversation) return 'unknown';
  const known = new Set(before.map(message => message.serverId ?? message.id));
  const last = conversation.messages.filter(message => message.role === 'user').at(-1);
  if (last && !known.has(last.id) && last.content.trim() === content) return 'saved';
  return replaceId && !conversation.messages.some(message => message.id === replaceId) ? 'gone' : 'unknown';
}

// Own prompts the server knows. Editing is also possible while an answer runs (sending stops it); resending needs an idle conversation.
function canEditMessage(message: LocalChatMessage): boolean {
  const id = message.serverId ?? message.id;
  return message.role === 'user' && !message.isProactive && !message.pending && !id.startsWith('local-') &&
    !props.nativeVoiceActive;
}

// Resend is offered only when no answer follows the prompt (none, or an empty one).
function hasNoAnswer(message: LocalChatMessage): boolean {
  const later = messages.value.slice(messages.value.indexOf(message) + 1).filter(item => !item.isProactive);
  return later.length === 0 || (later.length === 1 && later[0]!.role === 'assistant' && !later[0]!.content.trim());
}

const editNotice = computed(() => {
  const owner = selected.value;
  if (!owner.editing) return '';
  const index = owner.messages.findIndex(message => (message.serverId ?? message.id) === owner.editing!.messageId);
  if (index < 0) return 'Editando mensagem.';
  const leaves = owner.messages.slice(index + 1).some(message => !message.isProactive);
  const files = owner.messages[index]!.attachments?.length ? ' Os anexos continuam nesta mensagem.' : '';
  return `Editando mensagem.${selectedHasActiveTurn.value ? ' Enviar interrompe a resposta.' : ''}${leaves ? ' As mensagens seguintes saem da conversa.' : ''}${files}`;
});

function startEdit(message: LocalChatMessage): void {
  const owner = selected.value;
  if (sentEdit.value || !canEditMessage(message)) return;
  cancelEdit();
  openEdit(owner, message.serverId ?? message.id, message.content, [], null);
  resizeComposer();
  void nextTick(() => composerInput.value?.focus());
}

// The edit takes the bar; the draft, its files and its reply target wait aside.
function openEdit(owner: ConversationContext, messageId: string, content: string, files: DraftAttachment[], replyToMessageId: string | null): void {
  owner.editing = { messageId, stash: owner.draft, files: owner.files, replyToMessageId: owner.replyToMessageId };
  owner.draft = content;
  owner.files = files.slice();
  owner.replyToMessageId = replyToMessageId;
}

function cancelEdit(): void {
  const owner = selected.value;
  if (!owner.editing || sentEdit.value) return;
  owner.draft = owner.editing.stash;
  owner.files.push(...owner.editing.files);
  owner.replyToMessageId ??= owner.editing.replyToMessageId;
  owner.editing = null;
  resizeComposer();
}

function resendMessage(message: LocalChatMessage): void {
  if (selectedHasActiveTurn.value || sentEdit.value || !canEditMessage(message)) return;
  const owner = selected.value;
  const keep = owner.draft;
  owner.draft = message.content;
  // handleSubmit reads the draft synchronously, so the typed text can return at once.
  void handleSubmit(message.serverId ?? message.id);
  owner.draft = keep;
}

// What comes back from another send while an edit is open waits with the draft; it never enters the edit.
function setAside(editing: NonNullable<ConversationContext['editing']>, content: string, files: DraftAttachment[], replyToMessageId: string | null): void {
  editing.stash = [content, editing.stash].filter(Boolean).join('\n');
  editing.files = [...files, ...editing.files];
  editing.replyToMessageId ??= replyToMessageId;
}

// Stops the running turn of the owner so its edit can go out, even if another conversation is opened meanwhile. What the stop gives
// back (a turn still uploading) and what arrives during it are set aside with the draft, never mixed with the edit.
async function stopForEdit(owner: ConversationContext): Promise<boolean> {
  const turn = selectedTurn.value;
  const editing = owner.editing;
  if (!turn || !editing) return true;
  const mine = { draft: owner.draft, files: owner.files, replyToMessageId: owner.replyToMessageId };
  stoppingForEdit.set(owner, mine);
  owner.draft = '';
  owner.files = [];
  owner.replyToMessageId = null;
  const controller = new AbortController();
  const timeout = window.setTimeout(() => controller.abort(), EDIT_STOP_TIMEOUT_MS);
  const stopped = await stopActiveTurn('user_stop', turn, controller.signal);
  window.clearTimeout(timeout);
  editing.stash = [editing.stash, owner.draft].filter(Boolean).join('\n');
  editing.files.push(...owner.files);
  editing.replyToMessageId ??= owner.replyToMessageId;
  Object.assign(owner, mine);
  stoppingForEdit.delete(owner);
  // The text stays in the composer as an edit; sending again goes on without a second stop.
  if (!stopped) owner.error = 'Não foi possível parar a resposta. Tente enviar de novo.';
  const deleting = isDeletingConversation.value && deleteTarget.value?.id === owner.id;
  return stopped && !deleting && !deletedConversations.has(owner.id!);
}

async function handleSubmit(resendId?: string): Promise<void> {
  if (!canSend.value) return;
  const owner = selected.value;
  if (!resendId && selectedHasActiveTurn.value && owner.editing) {
    if (!await stopForEdit(owner)) return;
    if (selected.value === owner) editSentAt = Date.now();
  }
  const editing = resendId ? null : owner.editing;
  const replaceMessageId = resendId ?? editing?.messageId ?? null;
  const reminderAction = currentSpokenAction(owner);
  if (reminderAction && spokenReply) {
    await submitSpokenAction(owner, spokenReply, reminderAction);
    return;
  }
  try { checkAttachmentLimits(resendId ? [] : owner.files); }
  catch (error) { owner.error = (error as Error).message; return; }
  if (activeTurns.size >= MAX_CONCURRENT_TURNS) {
    owner.error = 'Já há três conversas respondendo. Aguarde uma terminar para enviar.';
    return;
  }
  const visible = selected.value === owner;
  if (visible) stopPlayback();
  owner.revision++;
  const content = owner.draft.trim();
  // Resend sends only what belongs to the failed message: the files stay with it on the server, and the composer's files and reply target are not its own.
  const replyToMessageId = resendId ? null : owner.replyToMessageId;
  const files = resendId ? [] : owner.files.slice();
  const messagesBeforeEdit = owner.messages;
  if (replaceMessageId) {
    // Hide the replaced prompt and what follows it; proactive notices stay.
    const index = owner.messages.findIndex(message => (message.serverId ?? message.id) === replaceMessageId);
    if (index >= 0) owner.messages = owner.messages.filter((message, i) => i < index || message.isProactive);
  }
  if (editing) owner.editing = null;
  unsentConversations.value = unsentConversations.value.filter(context => context !== owner);
  if (visible) {
    cancelMemoryActivityPolling();
    cancelRecording();
  }
  const retry = owner.retry?.content === content && owner.retry.replyToMessageId === replyToMessageId &&
    owner.retry.replaceMessageId === replaceMessageId &&
    owner.retry.files.length === files.length &&
    files.every((file, index) => file === owner.retry!.files[index]) ? owner.retry : null;
  const turnId = retry?.turnId ?? crypto.randomUUID();
  const requestConversationId = retry ? retry.conversationId : owner.id;
  const localMessage = createLocalUserMessage(content, files, owner.id);
  // The server moves the files of a replaced message to the new one, after the new files; show them at once.
  const keptFiles = replaceMessageId ? messagesBeforeEdit.find(message => (message.serverId ?? message.id) === replaceMessageId)?.attachments : undefined;
  if (keptFiles?.length) {
    // The kept pictures keep showing the preview already known from the replaced message until the server answers.
    const oldId = replaceMessageId!;
    const known = keptFiles.map(file => file.isImage && !file.localPreviewUrl && !file.linkUrl && !oldId.startsWith('local-') && !file.id.startsWith('local-')
      ? { ...file, localPreviewUrl: chatAttachmentUrl(oldId, file.id, '?preview=true') } : file);
    localMessage.attachments = [...(localMessage.attachments ?? []), ...known];
  }
  const assistantMessage = createLocalAssistantMessage(owner.id);
  const controller = new AbortController();
  const turn: ActiveTurn = reactive({ id: turnId, owner, user: localMessage, assistant: assistantMessage, controller,
    accepted: false, uploading: files.some(file => file.kind === 'file'), status: 'thinking',
    replaced: replaceMessageId ? { id: replaceMessageId, before: messagesBeforeEdit } : null });
  activeTurns.set(turnId, turn);
  // Consume the submitted draft, including the unsaved-conversation slot.
  if (newConversation === owner) newConversation = createConversationContext(null, '');
  owner.draft = editing?.stash ?? '';
  // Sent: a restart right now must not bring it back as a draft.
  if (!owner.draft) drafts.forget(owner.id);
  if (!resendId) {
    owner.replyToMessageId = editing?.replyToMessageId ?? null;
    owner.files = editing?.files ?? [];
  }
  owner.retry = { turnId, content, files, conversationId: requestConversationId, replyToMessageId, replaceMessageId };
  resizeComposer();
  owner.error = null;
  clearToolStatus(owner);
  if (emailConnectionState.value === 'connected') emailConnectionMessage.value = null;
  owner.messages.push(localMessage, assistantMessage);
  owner.following = true;
  if (visible) scrollToLatest();
  const presentation = createPresentation(owner, assistantMessage);
  const owns = (): boolean => activeTurns.get(turnId) === turn && !controller.signal.aborted;
  // The text written before the first tool is spoken at once; the end of the turn then speaks only what came after it.
  let streamedText = '';
  const announced: { text: string; played: Promise<boolean> | null; stops: number } = { text: '', played: null, stops: 0 };

  try {
    const attachmentUploadIds: string[] = [];
    const attachmentLinks: string[] = [];
    for (const file of files) {
      if (file.kind === 'link') {
        attachmentLinks.push(file.url);
        continue;
      }
      attachmentUploadIds.push(await uploadAttachment(file, controller.signal, bytes => {
        if (owns()) owner.toolMessage = `Enviando ${file.name} · ${attachmentSize(bytes)} de ${attachmentSize(file.size)}`;
      }));
    }
    if (!owns()) return;
    turn.uploading = false;
    clearToolStatus(owner);
    await sendMessageStream({ turnId, conversationId: requestConversationId, content,
      replyToMessageId: replyToMessageId ?? undefined,
      replaceMessageId: replaceMessageId ?? undefined,
      attachmentUploadIds: attachmentUploadIds.length ? attachmentUploadIds : undefined,
      attachmentLinks: attachmentLinks.length ? attachmentLinks : undefined,
      speakAnnouncement: voice.autoSpeak.value || undefined }, {
      onConversation: (eventTurnId, id, userMessageId) => {
        if (!owns() || eventTurnId !== turnId) return;
        if (userMessageId) localMessage.serverId = userMessageId;
        associateTurnConversation(turn, id);
      },
      onToken: (eventTurnId, token) => {
        if (!owns() || eventTurnId !== turnId) return;
        turn.status = 'responding';
        streamedText += token;
        appendPresentation(presentation, token);
      },
      onAnnouncement: (eventTurnId, announcementMessageId) => {
        if (!owns() || eventTurnId !== turnId || announced.played) return;
        if (!voice.autoSpeak.value || selected.value !== owner || document.visibilityState !== 'visible' || activeSpeechPlaybackId) return;
        announced.text = streamedText;
        announced.stops = explicitSpeechStops;
        announced.played = playSpeech(crypto.randomUUID(), announcementMessageId);
      },
      onToolStatus: (eventTurnId, status) => {
        if (!owns() || eventTurnId !== turnId) return;
        turn.status = 'thinking';
        showToolStatus(status.message, status.state, owner, status.category === 'web_search');
      },
      onWebResearchSources: (eventTurnId, sources) => {
        if (!owns() || eventTurnId !== turnId) return;
        owner.researchSites = mergeResearchSites(owner.researchSites, sources);
        if (!owner.toolMessage) showToolStatus('Pesquisando na web…', 'started', owner, true);
      },
      onDone: ({ turnId: completedTurnId, conversationId: id, messageId, conversationTitle, titleSource, memoryActivity, webResearch, attachments }) => {
        if (!owns() || completedTurnId !== turnId) return;
        owner.title = conversationTitle ?? owner.title ?? 'Nova conversa';
        associateTurnConversation(turn, id, titleSource);
        assistantMessage.serverId = messageId;
        assistantMessage.memoryActivity = memoryActivity;
        assistantMessage.webResearch = webResearch;
        assistantMessage.attachments = attachments;
        assistantMessage.pending = false;
        completePresentation(presentation);
        activeTurns.delete(turnId);
        if (files.length) conversationChanged(id, false);
        void refreshResearchJobs(id, true);
        void refreshCreditNotice();
        if (owner.toolState === 'completed' || owner.toolState === 'failed') {
          showToolStatus(owner.toolMessage ?? '', owner.toolState, owner, owner.researchActive);
        } else if (owner.researchActive && owner.researchSites.size) {
          showToolStatus('Pesquisa concluída.', 'completed', owner, true);
        } else clearToolStatus(owner);
        refreshHistoryAfterResponse(id);
        if (selected.value === owner) {
          scrollToLatest();
          startMemoryActivityPolling(assistantMessage);
        }
        // Background completions remain silent and never reclaim navigation/focus.
        const speakNow = (): boolean => voice.autoSpeak.value && selected.value === owner && document.visibilityState === 'visible' && !activeSpeechPlaybackId;
        if (announced.played) {
          // Never over other audio still playing. Silent after an explicit stop, auto-speak off, a hidden app or another conversation.
          const rest = streamedText.slice(announced.text.length).trim();
          void announced.played.then(async played => {
            if (played) {
              if (rest && speakNow()) await playSpeech(turnId, messageId);
              else await completeTurnWithoutSpeech(turnId);
            } else if (explicitSpeechStops === announced.stops && speakNow()) {
              // The announcement failed or was replaced by audio that has ended: nothing is skipped unheard, so the whole answer is read.
              await completeTurnWithoutSpeech(turnId);
              await playSpeech(crypto.randomUUID(), messageId);
            } else await completeTurnWithoutSpeech(turnId);
          }).catch(() => undefined);
        } else if (speakNow()) void playSpeech(turnId, messageId);
        else void completeTurnWithoutSpeech(turnId).catch(() => undefined);
      },
      onError: message => { if (owns()) owner.error = message; }
    }, controller.signal);
  } catch (error) {
    // The client left after the server accepted the turn (connection lost, app suspended, view left): the answer keeps running there.
    const clientLeft = error instanceof TypeError || (error instanceof DOMException && error.name === 'AbortError');
    if (turn.accepted && clientLeft && activeTurns.get(turnId) === turn) {
      settlePresentation(presentation, true);
      activeTurns.delete(turnId);
      clearToolStatus(owner);
      localMessage.pending = false;
      owner.messages = owner.messages.filter(message => message !== assistantMessage);
      if (owner.id) conversationChanged(owner.id);
      return;
    }
    if (!owns()) return;
    // Only a transport failure leaves the outcome unknown; any server answer ends this turn ID.
    if (!(error instanceof TypeError)) owner.retry = null;
    const conversationId = owner.id;
    // A 5xx, a 409, a refused edit or a lost connection can all happen after the server stored the prompt.
    const maybeStored = !turn.accepted && !!conversationId && (error instanceof TypeError ||
      (error instanceof AegisApiError && (error.status === 409 || error.status >= 500 || (!!replaceMessageId && error.status === 400))));
    let outcome: 'saved' | 'gone' | 'unknown' = 'unknown';
    if (maybeStored) outcome = await readSavedOutcome(conversationId!, content, messagesBeforeEdit, replaceMessageId);
    // A newer edit went out during that read and took this message off the screen: only the text and files come back.
    const superseded = !owner.messages.includes(localMessage);
    if (outcome === 'saved') {
      // The earlier attempt was saved: show the saved prompt instead of sending it twice.
      if (!superseded) owner.retry = null;
      owner.error = null;
      owner.messages = owner.messages.filter(message => message !== localMessage && message !== assistantMessage);
      conversationChanged(conversationId!);
      refreshHistoryAfterResponse(conversationId!);
      return;
    }
    // Confirm transport failures with the health endpoint; model/tool errors and
    // failed operations do not establish that the server is unavailable.
    if (error instanceof TypeError) void checkServerHealth(true);
    owner.error ??= error instanceof TypeError
      ? 'Servidor indisponível. Tente novamente em instantes.'
      : error instanceof Error ? error.message : 'Não foi possível enviar a mensagem.';
    settlePresentation(presentation, true);
    if (!turn.accepted) {
      // No acceptance acknowledgement: retain the prompt for a manual retry.
      // A transport failure keeps the turn ID; never automatically resend a possibly accepted turn.
      if (owner.editing) {
        // Another edit was opened while this was going out. A refused resend is still on screen and needs no copy.
        if (!resendId || outcome === 'gone') setAside(owner.editing, content, files, replyToMessageId);
      } else if (replaceMessageId && outcome !== 'gone' && !superseded) {
        // A refused edit or resend keeps replacing: its text goes to the composer as an edit of the same message, so sending cannot duplicate it.
        openEdit(owner, replaceMessageId, content, files, replyToMessageId);
      } else {
        owner.draft = [content, owner.draft].filter(Boolean).join('\n');
        owner.files = [...files, ...owner.files];
        owner.replyToMessageId ??= replyToMessageId;
      }
      if (!superseded) owner.messages = replaceMessageId && outcome !== 'gone' ? messagesBeforeEdit : owner.messages.filter(message => message !== localMessage && message !== assistantMessage);
      if (outcome === 'gone') {
        // The edited message no longer exists (another device changed it): keep the text as a normal draft.
        if (!superseded) owner.retry = null;
        conversationChanged(conversationId!);
      }
      if (!owner.id && !unsentConversations.value.includes(owner)) unsentConversations.value.push(owner);
      if (selected.value === owner) resizeComposer();
    } else {
      localMessage.pending = false;
      assistantMessage.pending = false;
      assistantMessage.streaming = false;
      if (!presentation.reveal.content) owner.messages = owner.messages.filter(message => message !== assistantMessage);
    }
  } finally {
    if (activeTurns.get(turnId) === turn) {
      activeTurns.delete(turnId);
      clearToolStatus(owner);
    }
  }
}

// Turns left running on the server: a stop cancels them there, at once.
async function stopBackgroundTurns(owner: ConversationContext, signal?: AbortSignal): Promise<boolean> {
  const ids = owner.runningTurnIds.slice();
  if (!ids.length) return true;
  setBackgroundRunning(owner, []);
  const results = await Promise.allSettled(ids.map(id => cancelTurn(id, signal)));
  if (owner.id) conversationChanged(owner.id);
  return results.every(result => result.status === 'fulfilled');
}
// False only when the server could not be told to cancel.
async function stopActiveTurn(reason = 'user_stop', turn = selectedTurn.value, signal?: AbortSignal): Promise<boolean> {
  if (!turn) return stopBackgroundTurns(selected.value, signal);
  // Invalidate only this turn before abort/cancel crosses an async boundary.
  activeTurns.delete(turn.id);
  clearToolStatus(turn.owner);
  turn.controller.abort();
  if (activeSpeechOwner === turn.owner) stopPlayback();
  const presentation = textPresentations.get(turn.assistant);
  if (presentation) settlePresentation(presentation, true);
  if (turn.uploading && turn.owner.retry) {
    const { files, content, replyToMessageId } = turn.owner.retry;
    const owner = turn.owner;
    owner.messages = turn.replaced?.before ?? owner.messages.filter(message => message !== turn.user && message !== turn.assistant);
    if (reason === 'user_stop') {
      if (owner.editing) setAside(owner.editing, content, files, replyToMessageId);
      else if (turn.replaced) openEdit(owner, turn.replaced.id, content, files, replyToMessageId);
      else {
        owner.files = [...files, ...owner.files];
        owner.draft = [content, owner.draft].filter(Boolean).join('\n');
        owner.replyToMessageId ??= replyToMessageId;
      }
      owner.error = null;
      if (!owner.id && !unsentConversations.value.includes(owner)) unsentConversations.value.push(owner);
    } else {
      files.forEach(file => releaseAttachment(file, true));
      owner.retry = null;
    }
    return true;
  }
  turn.owner.retry?.files.forEach(file => releaseAttachment(file));
  turn.assistant.pending = false;
  turn.assistant.streaming = false;
  turn.assistant.interrupted = true;
  turn.user.pending = false;
  turn.owner.retry = null;
  if (reason === 'user_stop') turn.owner.error = null;
  return cancelTurn(turn.id, signal).then(() => true, () => false);
}

// Counts the stops the owner asked for, so a replaced or failed announcement is told from a stopped one.
let explicitSpeechStops = 0;
function stopPlayback(explicit = true): void {
  if (explicit) explicitSpeechStops++;
  activeSpeechPlaybackId = null;
  activeSpeechOwner = null;
  activeSpeechMessageId.value = null;
  void voice.stop();
}

async function playSpeech(turnId: string, assistantMessageId: string): Promise<boolean> {
  const playbackId = crypto.randomUUID();
  activeSpeechPlaybackId = playbackId;
  activeSpeechOwner = selected.value;
  activeSpeechMessageId.value = assistantMessageId;
  const played = await voice.speak(turnId, assistantMessageId, true);
  if (activeSpeechPlaybackId !== playbackId) return false;
  activeSpeechPlaybackId = null;
  activeSpeechOwner = null;
  activeSpeechMessageId.value = null;
  return played;
}

async function checkServerHealth(force = false): Promise<void> {
  if (disposed || document.visibilityState !== 'visible' || healthController || (!force && Date.now() - lastHealthCheck < 30000)) return;
  const controller = new AbortController();
  healthController = controller;
  lastHealthCheck = Date.now();
  const timeout = window.setTimeout(() => controller.abort(), 3000);
  try {
    const healthy = await getHealth(controller.signal);
    if (!disposed) healthState.value = healthy === null ? 'checking' : healthy ? 'online' : 'offline';
  } catch (error) {
    if (!disposed && (error instanceof TypeError || controller.signal.aborted)) healthState.value = 'offline';
  } finally {
    window.clearTimeout(timeout);
    healthController = null;
  }
}
function serverForeground(): void { void checkServerHealth(); }
function serverNetworkChanged(): void {
  void checkServerHealth(true);
  if (navigator.onLine) void resolvePrimaryConversation();
}

async function replayMessage(message: LocalChatMessage): Promise<void> {
  const messageId = message.serverId;
  if (!messageId) return;
  const owner = selected.value;
  if (owner.replyToMessageId !== messageId) setNoticeReference(owner, null);
  stopPlayback(false);
  const played = await playSpeech(crypto.randomUUID(), messageId);
  if (played && !disposed && selected.value === owner) setNoticeReference(owner, messageId);
}

function currentSpokenAction(owner: ConversationContext): SpokenReminderAction | null {
  const reply = spokenReply;
  if (!reply || props.spokenReminders !== reply.adapter ||
      (Date.now() >= reply.until && reply.retry?.content !== owner.draft) ||
      owner.files.length || owner.id !== reply.notice.conversationId ||
      owner.replyToMessageId !== reply.notice.messageId) return null;
  return spokenReminderAction(owner.draft);
}

async function submitSpokenAction(owner: ConversationContext, reply: NonNullable<typeof spokenReply>, action: SpokenReminderAction): Promise<void> {
  const content = owner.draft;
  const id = reply.retry?.content === content ? reply.retry.id : crypto.randomUUID();
  reply.retry = { content, id };
  savingSpokenAction.value = true;
  owner.error = null;
  try {
    const result = await reply.adapter.apply(reply.notice, action, id);
    if (owner.draft === content && owner.replyToMessageId === reply.notice.messageId) {
      owner.draft = '';
      owner.replyToMessageId = null;
      if (selected.value === owner) resizeComposer();
    }
    if (spokenReply === reply) spokenReply = null;
    const text = result.pending ? 'A resposta foi salva neste dispositivo e aguarda confirmação.'
      : !result.applied ? 'O lembrete mudou. Confira o estado atual em Lembretes.'
      : action.action === 'acknowledge' ? 'Lembrete reconhecido.'
      : `Lembrete adiado por ${action.snoozeMinutes} ${action.snoozeMinutes === 1 ? 'minuto' : 'minutos'}.`;
    spokenActionFeedback.value = { conversationId: reply.notice.conversationId, text };
  } catch {
    owner.error = 'Não foi possível registrar sua resposta ao lembrete. Tente enviar novamente.';
  } finally {
    savingSpokenAction.value = false;
  }
}

function canStartSpokenReminder(adapter: SpokenReminderAdapter): boolean {
  return props.spokenReminders === adapter && !disposed && navigator.onLine && document.visibilityState === 'visible' &&
    !isRestoring.value && !hasNavigationLayer() && !document.querySelector('dialog[open]') &&
    !hasDraft(selected.value) && !hasActiveTurn.value && !props.nativeVoiceActive && !nativeVoiceTurns.size &&
    !transcription.isBusy.value && !savingSpokenAction.value && !voice.isBusy.value &&
    activeSpeechPlaybackId === null && voice.voiceAvailable.value;
}

async function mobileSpokenReadiness(adapter: SpokenReminderAdapter) {
  const readiness = await adapter.readiness(false);
  return readiness && Number.isSafeInteger(readiness.idleMilliseconds) &&
    readiness.idleMilliseconds >= 0 && readiness.idleMilliseconds <= 45_000 &&
    typeof readiness.mediaPlaying === 'boolean' && typeof readiness.privateAudio === 'boolean' ? readiness : null;
}

async function armSpokenReply(owner: ConversationContext, notice: SpokenReminder,
    adapter: SpokenReminderAdapter, until: number, captureNow: boolean): Promise<void> {
  if (Date.now() >= until) return;
  setNoticeReference(owner, notice.messageId);
  if (owner.replyToMessageId !== notice.messageId) return;
  spokenReply = { notice, adapter, until };
  if (!captureNow) return;
  const permission = await navigator.permissions?.query({ name: 'microphone' as PermissionName }).catch(() => null);
  if (permission?.state !== 'granted' || !transcription.available.value) return;
  const staysAvailable = adapter.nativeDelivery ? document.hasFocus() : Boolean(await mobileSpokenReadiness(adapter));
  if (!staysAvailable || selected.value !== owner || owner.replyToMessageId !== notice.messageId ||
      !canStartSpokenReminder(adapter) || Date.now() >= until) return;
  capture = { owner, text: owner.draft, start: 0, end: 0, replyToMessageId: notice.messageId, spokenReminder: true };
  await transcription.start(true);
}

function canAttachNativeSpokenReminder(adapter: SpokenReminderAdapter): boolean {
  return adapter.nativeDelivery === true && props.spokenReminders === adapter && !disposed && document.hasFocus() &&
    document.visibilityState === 'visible' && !isRestoring.value && !hasNavigationLayer() && !document.querySelector('dialog[open]') &&
    !hasDraft(selected.value) && !hasActiveTurn.value && !props.nativeVoiceActive && !transcription.isBusy.value && !savingSpokenAction.value;
}

async function attachNativeSpokenReminder(captureNow = false): Promise<void> {
  const notice = pendingNativeSpokenReminder;
  const adapter = props.spokenReminders;
  if (!notice || nativeSpokenReminderLoading) return;
  const until = notice.spokenAt + SPOKEN_REPLY_WINDOW_MS;
  if (Date.now() >= until) { pendingNativeSpokenReminder = null; return; }
  if (!adapter || !canAttachNativeSpokenReminder(adapter) || (!captureNow && conversationId.value !== notice.conversationId)) return;

  nativeSpokenReminderLoading = true;
  try {
    const hasNotice = (owner: ConversationContext) => owner.messages.some(message =>
      message.serverId === notice.messageId && message.isProactive && message.role === 'assistant');
    const known = hasNotice(selected.value);
    await openConversation(notice.conversationId, false, !known);
    if (pendingNativeSpokenReminder !== notice || conversationId.value !== notice.conversationId ||
        !canAttachNativeSpokenReminder(adapter) || !hasNotice(selected.value)) return;
    pendingNativeSpokenReminder = null;
    await armSpokenReply(selected.value, notice, adapter, until, captureNow);
  } finally {
    nativeSpokenReminderLoading = false;
  }
}

function acceptNativeSpokenReminder(notice: NativeSpokenReminder): void {
  if (!notice || !Number.isSafeInteger(notice.spokenAt) || notice.spokenAt > Date.now() + 5_000 ||
      Date.now() - notice.spokenAt >= SPOKEN_REPLY_WINDOW_MS) return;
  if (pendingNativeSpokenReminder && pendingNativeSpokenReminder.spokenAt >= notice.spokenAt) return;
  pendingNativeSpokenReminder = notice;
  // A hidden or unfocused window keeps the reply available for deliberate opening.
  const canReplyImmediately = notice.focusedAtCompletion && Date.now() - notice.spokenAt <= 2_000;
  void attachNativeSpokenReminder(canReplyImmediately);
}

function attachNativeSpokenReminderOnFocus(): void {
  void attachNativeSpokenReminder();
}
watch(() => [props.spokenReminders, conversationId.value, isRestoring.value], attachNativeSpokenReminderOnFocus);

function endSpokenOpportunity(): void {
  spokenOpportunityUntil = 0;
  spokenActivity = null;
}

function retrySpokenReminder(): void {
  clearTimeout(spokenRetry);
  if (props.spokenReminders && !props.spokenReminders.nativeDelivery && !disposed &&
      document.visibilityState === 'visible' && performance.now() < spokenOpportunityUntil)
    spokenRetry = setTimeout(() => void pollSpokenReminder(), 1800);
}

async function pollSpokenReminder(): Promise<void> {
  const adapter = props.spokenReminders;
  if (!adapter || adapter.nativeDelivery || spokenPollBusy) return;
  if (!canStartSpokenReminder(adapter)) { retrySpokenReminder(); return; }
  spokenPollBusy = true;
  let playbackLimit: ReturnType<typeof setTimeout> | undefined;
  try {
    const revision = spokenOpportunityRevision;
    const opportunity = await adapter.opportunity();
    if (!opportunity || opportunity.requiresPrivateAudio !== false) {
      if (revision === spokenOpportunityRevision) endSpokenOpportunity();
      return;
    }
    if (spokenOpportunityUntil <= performance.now()) spokenOpportunityUntil = performance.now() + 12_000;
    if (!canStartSpokenReminder(adapter)) return;
    if (!spokenActivity) {
      const sample = await mobileSpokenReadiness(adapter);
      if (!canStartSpokenReminder(adapter)) return;
      spokenActivity = { sample, sampledAt: performance.now(), reported: false };
    }
    const activity = spokenActivity;
    if (!activity.sample || performance.now() - activity.sampledAt >= 9_000) {
      spokenActivity = null;
      if (revision === spokenOpportunityRevision) endSpokenOpportunity();
      return;
    }
    const previous = selected.value;
    const speechDeadline = performance.now() + 40_000;
    const notice = await adapter.claim(activity.reported ? undefined : activity.sample);
    activity.reported = true;
    if (!notice) return;
    endSpokenOpportunity();
    if (notice.requiresPrivateAudio !== false || selected.value !== previous || !canStartSpokenReminder(adapter)) return;
    const alreadyLoaded = previous.messages.some(message => message.serverId === notice.messageId && message.isProactive);
    await openConversation(notice.conversationId, false, !alreadyLoaded);
    const owner = selected.value;
    if (owner.id !== notice.conversationId || !canStartSpokenReminder(adapter) ||
        !owner.messages.some(message => message.serverId === notice.messageId && message.isProactive)) return;
    if (!await mobileSpokenReadiness(adapter)) return;
    if (selected.value !== owner || !canStartSpokenReminder(adapter)) return;
    const remaining = speechDeadline - performance.now();
    if (remaining < 5_000) return;
    spokenActionFeedback.value = null;
    spokenPlaybackMessageId = notice.messageId;
    playbackLimit = setTimeout(stopSpokenReminder, remaining);
    const played = await playSpeech(crypto.randomUUID(), notice.messageId);
    clearTimeout(playbackLimit);
    if (!played || selected.value !== owner || !canStartSpokenReminder(adapter)) return;
    await armSpokenReply(owner, notice, adapter, Date.now() + SPOKEN_REPLY_WINDOW_MS, true);
  } catch {
    // The existing visual notification covers an unavailable claim, audio or microphone.
  } finally {
    clearTimeout(playbackLimit);
    spokenPlaybackMessageId = null;
    spokenPollBusy = false;
    retrySpokenReminder();
  }
}

function reminderOpportunityReceived(): void {
  if (!props.spokenReminders || props.spokenReminders.nativeDelivery || disposed) return;
  spokenOpportunityRevision++;
  spokenOpportunityUntil = performance.now() + 12_000;
  void pollSpokenReminder();
}

function stopSpokenReminder(): void {
  if (spokenPlaybackMessageId && activeSpeechMessageId.value === spokenPlaybackMessageId) stopPlayback();
  if (capture?.spokenReminder) cancelRecording();
}
function spokenReminderVisibility(): void {
  if (document.visibilityState === 'hidden') {
    clearTimeout(spokenRetry);
    endSpokenOpportunity();
    stopSpokenReminder();
  } else {
    void pollSpokenReminder();
    attachNativeSpokenReminderOnFocus();
  }
}
function spokenReminderNativeVisibility(): void {
  const foreground = clientEnvironment().isForeground;
  if (!foreground || (!spokenPlaybackMessageId && !capture?.spokenReminder)) return;
  void foreground().then(visible => { if (!visible) stopSpokenReminder(); }, stopSpokenReminder);
}
function spokenReminderBlur(): void {
  if (clientEnvironment().voiceMeterProfile !== 'mobile' && capture?.spokenReminder) cancelRecording();
}
function configureSpokenReminders(): void {
  clearTimeout(spokenRetry);
  endSpokenOpportunity();
  if (!props.spokenReminders) { stopSpokenReminder(); return; }
  void pollSpokenReminder();
}
watch(() => props.spokenReminders, configureSpokenReminders);
watch(() => props.nativeVoiceActive, active => { if (active) stopSpokenReminder(); });

function handleKeydown(event: KeyboardEvent): void {
  if (event.key === 'Escape' && selected.value.editing) {
    event.preventDefault();
    cancelEdit();
    return;
  }
  if (event.key === 'Escape' && transcription.isBusy.value) {
    event.preventDefault();
    cancelRecording();
    return;
  }

  if (event.key === 'Enter' && enterSends(composerProfileNow(), event.shiftKey) && canSend.value) {
    event.preventDefault();
    void handleSubmit();
  }
}

function composerProfileNow(): ComposerProfile {
  return composerProfile(clientEnvironment().voiceMeterProfile, window.matchMedia('(pointer: coarse)').matches);
}

async function toggleRecording(): Promise<void> {
  if (!canStartRecording.value) return;
  stopPlayback();
  const owner = selected.value;
  const input = composerInput.value;
  capture = { owner, text: owner.draft, replyToMessageId: owner.replyToMessageId,
    start: input?.selectionStart ?? owner.draft.length, end: input?.selectionEnd ?? owner.draft.length };
  void dismissKeyboard();
  await transcription.start();
}

function startNewConversation(explicit = true): void {
  cancelMemoryActivityPolling();
  cancelRecording();
  stopPlayback();
  ++conversationLoad;
  isRestoring.value = false;
  rememberConversation(null);
  selected.value = newConversation;
  selected.value.error = null;
  feedbackTarget.value = null;
  feedbackErrorMessage.value = null;
  feedbackStatusByMessageId.value = {};
  closeSidebarDrawer();
  resizeComposer();
  restoreReadingPosition(selected.value);
  if (explicit) focusComposer(true);
}


function recoverUnsentConversation(): void {
  const owner = unsentConversation.value;
  if (!owner) return;
  cancelRecording();
  cancelMemoryActivityPolling();
  ++conversationLoad;
  isRestoring.value = false;
  selected.value = owner;
  closeSidebarDrawer();
  resizeComposer();
  restoreReadingPosition(owner);
}

function requestRenameConversation(conversation: ConversationSummary): void {
  dismissKeyboard(); renameError.value = null; renameTarget.value = conversation;
}
async function handleRenameConversation(title: string): Promise<void> {
  if (!renameTarget.value || isRenaming.value) return;
  isRenaming.value = true; renameError.value = null;
  try {
    const targetId = renameTarget.value.id;
    const summary = await renameConversation(targetId, title);
    mergeConversationSummary(summary);
    if (conversationId.value === targetId) activeConversationTitle.value = summary.title ?? 'Nova conversa';
    renameTarget.value = null;
  } catch { renameError.value = 'Não consegui salvar o título. Tente novamente.'; }
  finally { isRenaming.value = false; }
}

function requestDeleteConversation(conversation: ConversationSummary): void {
  dismissKeyboard();
  deleteTarget.value = conversation;
}

function cancelDeleteConversation(): void {
  if (isDeletingConversation.value) {
    return;
  }

  deleteTarget.value = null;
}

async function confirmDeleteConversation(): Promise<void> {
  if (!deleteTarget.value || isDeletingConversation.value) {
    return;
  }

  const targetId = deleteTarget.value.id;
  isDeletingConversation.value = true;

  try {
    if (capture?.owner.id === targetId) cancelRecording();
    const turn = [...activeTurns.values()].find(turn => turn.owner.id === targetId);
    if (turn) await stopActiveTurn('conversation_deleted', turn);
    await deleteConversation(targetId);
    deletedConversations.add(targetId);
    researchByConversation.delete(targetId);
    pendingResearchReads.get(targetId)?.controller.abort();
    contexts.get(targetId)?.files.forEach(file => releaseAttachment(file, true));
    contexts.delete(targetId);
    drafts.forget(targetId);
    conversations.value = conversations.value.filter((conversation) => conversation.id !== targetId);
    if (conversationId.value === targetId) {
      startNewConversation(false);
    }

    recoverPrimaryConversation(targetId);
    deleteTarget.value = null;
    await loadConversationHistory(true);
  } catch {
    errorMessage.value = 'Não foi possível apagar a conversa.';
  } finally {
    isDeletingConversation.value = false;
  }
}

function openFeedback(message: LocalChatMessage, rating: FeedbackRating): void {
  feedbackTarget.value = { message, rating };
  feedbackErrorMessage.value = null;
}

function closeFeedback(): void {
  if (isSavingFeedback.value) {
    return;
  }

  feedbackTarget.value = null;
  feedbackErrorMessage.value = null;
}

async function handleFeedbackSubmit(request: SubmitMessageFeedbackRequest): Promise<void> {
  if (!feedbackTarget.value) {
    return;
  }

  isSavingFeedback.value = true;
  feedbackErrorMessage.value = null;

  try {
    const messageId = feedbackTarget.value.message.serverId;
    if (!messageId) {
      throw new Error('A resposta ainda não está pronta para receber feedback.');
    }

    await submitMessageFeedback(messageId, request);
    feedbackStatusByMessageId.value = {
      ...feedbackStatusByMessageId.value,
      [messageId]: 'Feedback salvo'
    };
    feedbackTarget.value = null;
  } catch {
    feedbackErrorMessage.value = 'Não foi possível salvar o feedback.';
  } finally {
    isSavingFeedback.value = false;
  }
}

type ConversationDestination = { id: string; messageId?: string };
let explicitDestination: ConversationDestination | null = null;
let destinationRevision = 0;
let pendingMessageFocus: { id: string; messageId: string; load: number } | null = null;
async function openDestination({ id, messageId }: ConversationDestination): Promise<void> {
  const revision = destinationRevision;
  const missing = !!messageId && !contexts.get(id)?.messages.some(message => (message.serverId ?? message.id) === messageId);
  const opening = openConversation(id, false, missing);
  const load = conversationLoad;
  await opening;
  if (!messageId || disposed || revision !== destinationRevision || conversationLoad !== load || conversationId.value !== id) return;
  await nextTick();
  if (disposed || revision !== destinationRevision || conversationLoad !== load) return;
  if (!focusNotificationMessage(messageId)) {
    if (selectedHasActiveTurn.value) {
      pendingMessageFocus = { id, messageId, load };
      conversationChanged(id);
    } else if (!contexts.get(id)?.messages.some(message => (message.serverId ?? message.id) === messageId)) {
      errorMessage.value = 'Essa mensagem não está mais aqui.';
    }
  }
}
function navigateToConversation(id: string, messageId?: string): void {
  const destination = { id, messageId };
  if (messageId) stopPlayback();
  if (conversationId.value === id) setNoticeReference(selected.value, null);
  destinationRevision++;
  pendingMessageFocus = null;
  if (isRestoring.value) { explicitDestination = destination; return; }
  void openDestination(destination);
}
// The native hands-free session selects its own chat without foregrounding the
// window or focusing the keyboard. Drafts belong to their original contexts.
function navigateNativeVoiceConversation(target: string | null): void {
  // An activation may end without a request. Navigate once there is a destination.
  if (!target || transcription.isBusy.value) return;
  if (conversationId.value !== target) void openConversation(target);
  conversationChanged(target, false);
}
watch(nativeComposerActive, active => { if (!active) resizeComposer(); });
// Covers drafts changed in code (send, restore, clear, conversation switch) and a remounted textarea.
watch([draft, composerInput], resizeComposer);
watch(() => props.nativeVoiceActive, active => { if (!active) clearNativeVoiceStreams(true); });
watch(isRestoring, restoring => {
  if (restoring) return;
  if (explicitDestination) {
    const destination = explicitDestination;
    explicitDestination = null;
    void openDestination(destination);
  }
  if (shareRequested) void receiveSharedFiles();
});
watch(() => [conversationId.value, messages.value.length, selectedHasActiveTurn.value], () => {
  const target = pendingMessageFocus;
  if (!target) return;
  if (target.load !== conversationLoad || target.id !== conversationId.value || focusNotificationMessage(target.messageId))
    pendingMessageFocus = null;
}, { flush: 'post' });
defineExpose({ openConversation: navigateToConversation, navigateNativeVoiceConversation, acceptNativeVoiceStream, conversationChanged, reconcileConversations, resetConversationChanges, prepareReminderAudio: voice.prepare, reminderOpportunityReceived, acceptNativeSpokenReminder, startRecording: toggleRecording });
onMounted(() => {
  document.addEventListener('visibilitychange', spokenReminderVisibility);
  window.addEventListener('aegis-app-visibility', spokenReminderNativeVisibility);
  window.addEventListener('focus', attachNativeSpokenReminderOnFocus);
  window.addEventListener('blur', spokenReminderBlur);
  configureSpokenReminders();
  document.addEventListener('visibilitychange', serverForeground);
  document.addEventListener('visibilitychange', flushPresentationOnHidden);
  document.addEventListener('visibilitychange', drafts.flush); window.addEventListener('pagehide', drafts.flush);
  window.addEventListener('focus', serverForeground);
  window.addEventListener('aegis-app-visibility', serverForeground);
  window.addEventListener('online', serverNetworkChanged);
  window.addEventListener('offline', serverNetworkChanged);
  document.addEventListener('visibilitychange', conversationHeadForeground);
  window.addEventListener('focus', conversationHeadForeground);
  window.addEventListener('online', conversationHeadForeground);
  window.addEventListener('offline', conversationHeadForeground);
  scheduleConversationHeadSync();
  syncViewportHeight();
  layoutObserver = new ResizeObserver(handleMessagesLayout);
  if (messagesContainer.value) layoutObserver.observe(messagesContainer.value);
  if (messagesContent.value) layoutObserver.observe(messagesContent.value);
  proactiveObserver = new IntersectionObserver(proactiveVisibilityChanged, { root: messagesContainer.value, threshold: [0, 1] });
  messagesContainer.value?.addEventListener('scroll', proactiveVisibilityChanged, { passive: true });
  window.addEventListener('aegis-chat-visible', proactiveVisibilityChanged); window.addEventListener('aegis-navigation-layer', proactiveVisibilityChanged);
  window.addEventListener('aegis-app-visibility', proactiveForeground);
  document.addEventListener('visibilitychange', proactiveForeground); window.addEventListener('focus', proactiveForeground); window.addEventListener('online', proactiveForeground);
  document.addEventListener('visibilitychange', researchForeground);
  window.addEventListener('aegis-app-visibility', researchForeground);
  window.addEventListener('online', researchForeground);
  researchForeground();
  void syncProactiveMessages(); scheduleProactiveSync();
  stopObservingGoogle = observeGoogleConnection({
    started: () => {
      emailConnectionState.value = 'pending';
      emailConnectionMessage.value = 'Conectando conta Google…';
    },
    connected: () => void confirmEmailConnection()
  });
  const handleViewportChange = (): void => {
    syncViewportHeight();
    proactiveVisibilityChanged();
  };
  const handleSidebarBreakpointChange = (event: MediaQueryListEvent): void => {
    isSidebarOpen.value = !event.matches;
  };

  sidebarDrawerQuery.addEventListener('change', handleSidebarBreakpointChange);
  window.addEventListener('resize', handleViewportChange);
  if (window.visualViewport) {
    window.visualViewport.addEventListener('resize', handleViewportChange);
    window.visualViewport.addEventListener('scroll', handleViewportChange);
  }
  viewportCleanup = () => {
    sidebarDrawerQuery.removeEventListener('change', handleSidebarBreakpointChange);
    window.removeEventListener('resize', handleViewportChange);
    window.visualViewport?.removeEventListener('resize', handleViewportChange);
    window.visualViewport?.removeEventListener('scroll', handleViewportChange);
  };

  void loadConversationHistory(true);
  window.addEventListener('aegis-shared-attachments', receiveSharedFiles);
  document.addEventListener('visibilitychange', receiveAfterCamera);
  void restoreConversation().finally(() => {
    receiveSharedFiles();
    void pollSpokenReminder();
  });
  void voice.refreshStatus();
  void transcription.refreshStatus();
  void checkServerHealth();
  void refreshCreditNotice();
});

onBeforeUnmount(() => {
  clearTimeout(spokenRetry);
  document.removeEventListener('visibilitychange', spokenReminderVisibility);
  window.removeEventListener('aegis-app-visibility', spokenReminderNativeVisibility);
  window.removeEventListener('focus', attachNativeSpokenReminderOnFocus);
  window.removeEventListener('blur', spokenReminderBlur);
  stopSpokenReminder();
  window.removeEventListener('aegis-shared-attachments', receiveSharedFiles);
  document.removeEventListener('visibilitychange', receiveAfterCamera);
  document.removeEventListener('visibilitychange', flushPresentationOnHidden);
  document.removeEventListener('visibilitychange', drafts.flush); window.removeEventListener('pagehide', drafts.flush); drafts.flush();
  for (const p of textPresentations.values()) clearTimeout(p.timer);
  textPresentations.clear(); nativeVoiceTurns.clear(); closedNativeVoiceTurns.clear();
  disposed = true;
  primaryAbort?.abort();
  conversationSync.dispose(); clearTimeout(conversationSyncTimer); clearTimeout(pushRecoveryTimer); for (const timer of conversationRetryTimers.values()) clearTimeout(timer); conversationRetryTimers.clear();
  healthController?.abort();
  clearTimeout(conversationHeadTimer);
  conversationHeadAbort?.abort();
  document.removeEventListener('visibilitychange', conversationHeadForeground);
  window.removeEventListener('focus', conversationHeadForeground);
  window.removeEventListener('online', conversationHeadForeground);
  window.removeEventListener('offline', conversationHeadForeground);
  document.removeEventListener('visibilitychange', serverForeground);
  window.removeEventListener('focus', serverForeground);
  window.removeEventListener('aegis-app-visibility', serverForeground);
  window.removeEventListener('online', serverNetworkChanged);
  window.removeEventListener('offline', serverNetworkChanged);
  proactiveAbort.abort(); clearTimeout(proactiveTimer); proactiveObserver?.disconnect();
  if (proactiveReadFrame !== undefined) cancelAnimationFrame(proactiveReadFrame);
  messagesContainer.value?.removeEventListener('scroll', proactiveVisibilityChanged);
  window.removeEventListener('aegis-chat-visible', proactiveVisibilityChanged); window.removeEventListener('aegis-navigation-layer', proactiveVisibilityChanged);
  window.removeEventListener('aegis-app-visibility', proactiveForeground);
  document.removeEventListener('visibilitychange', proactiveForeground); window.removeEventListener('focus', proactiveForeground); window.removeEventListener('online', proactiveForeground);
  document.removeEventListener('visibilitychange', researchForeground);
  window.removeEventListener('aegis-app-visibility', researchForeground);
  window.removeEventListener('online', researchForeground);
  clearTimeout(researchTimer);
  clearTimeout(nativeResearchTimer);
  for (const { controller } of pendingResearchReads.values()) controller.abort();
  cancelMemoryActivityPolling();
  clearToolStatus();
  emailConnectionAbortController?.abort();
  stopObservingGoogle?.();
  transcription.dispose();
  capture = null;
  ++conversationLoad;
  layoutObserver?.disconnect();
  if (streamScrollFrame !== null) cancelAnimationFrame(streamScrollFrame);
  // An accepted answer keeps running on the server; only this client's stream ends. Unaccepted sends are stopped as before.
  for (const turn of [...activeTurns.values()]) {
    if (turn.accepted) turn.controller.abort();
    else void stopActiveTurn('view_unmounted', turn);
  }
  for (const context of new Set([selected.value, newConversation, ...unsentConversations.value, ...contexts.values()]))
    context.files.forEach(file => releaseAttachment(file, true));
  stopPlayback();
  for (const timer of historyRefreshTimers.values()) window.clearTimeout(timer);
  historyRefreshTimers.clear();
  for (const timer of toolStatusTimers.values()) window.clearTimeout(timer);
  toolStatusTimers.clear();

  viewportCleanup?.();
  releaseSidebarLayer?.(); releaseDeleteLayer?.();
});
</script>

<template>
  <main class="app-shell">
    <div ref="sidebarGestureSurface" class="hideout-shell" :class="{ 'hideout-shell--dragging': sidebarGesture.dragging.value, 'hideout-shell--sidebar-open': isSidebarOpen }" :style="sidebarGesture.style.value">
      <button
        v-if="!isSidebarOpen"
        id="sidebar-expand-button"
        type="button"
        class="sidebar-toggle sidebar-toggle--floating"
        aria-label="Abrir histórico"
        title="Expandir barra lateral"
        aria-controls="conversation-sidebar"
        :aria-expanded="false"
        @click="setSidebarOpen(true)"
      >
        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="3" /><path d="M9 4v16" /></svg>
      </button>
      <ConversationSidebar
        :app-version="appVersion"
        :conversations="conversations"
        :generating-conversation-ids="generatingConversationIds"
        :active-conversation-id="conversationId"
        :primary-conversation-id="primaryConversationId"
        :primary-conversation-unread="primaryConversationUnread"
        :open="isSidebarOpen"
        :has-more="hasMoreHistory"
        :is-loading-more="isLoadingHistory"
        :history-error="historyErrorMessage"
        @close="setSidebarOpen(false)"
        @new-conversation="startNewConversation"
        @open-conversation="openConversation"
        @open-hit="navigateToConversation"
        @rename-conversation="requestRenameConversation"
        @info-conversation="infoTarget = $event"
        @request-delete-conversation="requestDeleteConversation"
        @load-more="loadConversationHistory(false)"
        @retry-history="loadConversationHistory(true)"
        @open-memory-map="openMemoryMap"
      ><template #global-navigation><slot name="global-navigation" /></template></ConversationSidebar>
      <MemoryMapView v-if="isMemoryMapOpen" @close="isMemoryMapOpen = false" />

      <section class="chat-panel" aria-label="Conversa com a Aegis" @dragover="dragFiles" @drop="dragFiles">
      <header class="chat-header">
        <div class="conversation-heading">
          <span>{{ conversationId ? 'Conversa ativa' : 'Nova conversa' }}</span>
          <div>
            <h1>{{ conversationLabel }}</h1>
            <p v-if="conversationCreatedLabel">{{ conversationCreatedLabel }}</p>
          </div>
        </div>

        <div v-if="$slots['voice-status'] || conversationId || healthState === 'offline'" class="chat-voice-controls">
          <slot name="voice-status" />
          <span v-if="healthState === 'offline'" class="server-indicator" role="status" title="Servidor indisponível">
            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m3 3 18 18M9.5 4.4A16.4 16.4 0 0 1 22 8M2 8a16.6 16.6 0 0 1 3.3-2.1M13.5 9.2A11.3 11.3 0 0 1 18.5 12M5.5 12a11.2 11.2 0 0 1 3-1.9M9 16a4.7 4.7 0 0 1 6 0M12 20h.01" /></svg>
            <span class="sr-only">Servidor indisponível</span>
          </span>
          <ConversationMenu v-if="conversationId" :title="activeConversationTitle || 'Nova conversa'" show-title :disabled="isRestoring" @info="infoTarget = currentConversationSummary" @rename="requestRenameConversation(currentConversationSummary)" @delete="requestDeleteConversation(currentConversationSummary)" />
        </div>
      </header>

      <div v-if="$slots.notice" class="chat-notices"><slot name="notice" /></div>
      <div ref="messagesContainer" class="messages" aria-live="polite" tabindex="0"
        @scroll="handleMessagesScroll" @wheel.passive="handleMessagesWheel"
        @touchstart.passive="handleMessagesTouchStart" @touchmove.passive="handleMessagesTouchMove"
        @pointerdown="noteScrollIntent(0)" @pointermove="($event.buttons === 1) && noteScrollIntent(0)" @keydown="handleMessagesKey">
        <div ref="messagesContent" class="messages-content">
        <div v-if="isRestoring" class="empty-state">
          <AegisMark />
          <span>Carregando conversa...</span>
        </div>

        <div v-else-if="messages.length === 0" class="empty-state">
          <RuriMascot />
          <span v-if="!isPrimaryConversation" class="empty-state__eyebrow">Aegis</span>
          <strong v-if="!isPrimaryConversation">Nova conversa</strong>
          <span>Digite ou fale uma mensagem.</span>
        </div>

        <template v-else>
          <template v-for="(message, index) in messages" :key="message.id">
          <h2 v-if="noticeMessageDates[index]?.day" class="message-day-divider">
            <time :datetime="noticeMessageDates[index]?.day?.dateTime">{{ noticeMessageDates[index]?.day?.label }}</time>
          </h2>
          <ChatMessage
            :message="message"
            :timestamp="noticeMessageDates[index]?.time"
            :data-chat-message-id="message.serverId ?? message.id"
            tabindex="-1"
            :data-proactive-sequence="message.isProactive ? message.proactiveSequence : undefined"
            :data-proactive-conversation="message.isProactive ? message.conversationId : undefined"
            :feedback-status="feedbackStatusByMessageId[message.serverId ?? message.id]"
            :is-playing="voice.isBusy.value && message.serverId === activeSpeechMessageId"
            :activity-status="message.role === 'assistant' && message.id === messages[messages.length - 1]?.id
              ? (toolStatusMessage ?? (message.pending && selectedHasActiveTurn && isLoading && (turnStatus === 'thinking' || !message.content.trim()) ? 'Pensando…' : null))
              : null"
            :activity-state="toolStatusState === 'completed' ? 'completed' : toolStatusState === 'failed' ? 'failed' : 'working'"
            :research-sites="message.role === 'assistant' && message.id === messages[messages.length - 1]?.id ? selectedResearchSites : null"
            :resolve-video="resolveVideo"
            :can-edit="canEditMessage(message)"
            :edit-locked="!!sentEdit"
            :can-resend="!selectedHasActiveTurn && !sentEdit && canEditMessage(message) && hasNoAnswer(message)"
            @open-video="openVideo"
            @feedback="openFeedback"
            @replay="replayMessage"
            @stop-playback="stopPlayback()"
            @edit="startEdit"
            @resend="resendMessage"
          />
          <BackgroundResearchStatus :job="selectedJobByMessage.get(message.serverId ?? message.id)"
            :cancelling="cancellingResearch" @cancel="stopBackgroundResearch" />
          </template>
        </template>

        <div v-if="selectedNativeResearch" class="message-row message-row--assistant">
          <div class="message-stack">
            <WebResearchActivity v-if="selectedNativeResearch.status.category === 'web_search'" :sites="selectedNativeResearch.sites"
              :state="selectedNativeResearch.status.state === 'started' ? 'working' : selectedNativeResearch.status.state"
              :label="selectedNativeResearch.status.message" />
            <span v-else class="background-turn-notice" role="status">{{ selectedNativeResearch.status.message }}</span>
          </div>
        </div>
        <div class="messages-end"></div>
        </div>
      </div>

      <form class="composer" @submit.prevent="!nativeComposerActive && (stopMode ? Date.now() - editSentAt > 700 && stopActiveTurn() : handleSubmit())">
        <p v-if="unsentConversation && unsentConversation !== selected" class="background-turn-notice" role="status">
          Uma mensagem não pôde ser enviada.
          <button type="button" @click="recoverUnsentConversation">Recuperar mensagem</button>
        </p>
        <p v-if="emailConnectionMessage" class="email-connection-notice" :class="`email-connection-notice--${emailConnectionState}`" role="status">{{ emailConnectionMessage }}</p>
        <p v-if="selectedBackgroundRunning" class="composer-hint" role="status">A Aegis está respondendo.</p>
        <p v-if="showErrorMessage" class="composer-error" role="alert">{{ errorMessage }}</p>
        <div v-if="selected.editing" class="composer-edit" role="status">
          <span>{{ editNotice }}</span>
          <button type="button" aria-label="Cancelar edição" title="Cancelar edição" :disabled="!!sentEdit" @click="cancelEdit">×</button>
        </div>
        <p v-if="spokenActionFeedback && spokenActionFeedback.conversationId === conversationId" class="composer-hint" role="status">{{ spokenActionFeedback.text }}</p>
        <p v-if="creditNotice" class="composer-credit" role="status">{{ creditNotice }}</p>
        <div class="composer-box" :class="{ 'composer-box--with-files': composerFiles.length }">
          <ul v-if="composerFiles.length" class="attachment-previews" :inert="!!sentEdit" aria-label="Anexos da mensagem">
            <AttachmentPreview v-for="(file, index) in composerFiles" :key="file.localId" :file="file"
              @remove="releaseAttachment(selected.files.splice(index, 1)[0]!, true)" />
          </ul>
          <div v-show="nativeComposerActive"><slot name="native-voice-composer" /></div>
          <template v-if="!nativeComposerActive">
            <RecordingComposer v-if="transcription.isBusy.value" :state="transcription.state.value" :levels="transcription.inputLevels.value"
              @cancel="cancelRecording" @review="transcription.stopRecording('review')" @send="transcription.stopRecording('send')" />
            <div v-else class="composer-field" :class="{ 'composer-field--stacked': isComposerStacked }" @focusout="leaveComposer" @click="settleComposer">
              <ChatAttachmentPicker @files="stageFiles(selected, $event.map(pickedFile))" @gallery="pickGalleryMedia" @camera="takeNativePhoto" />
              <ChatModelPicker @layout="resizeComposer" @active="setPickingModel" />
              <textarea
                v-model="draft"
                rows="1"
                :readonly="!!sentEdit"
                :placeholder="composerHint"
                aria-label="Mensagem"
                :class="{ 'composer-input--scrollable': isComposerScrollable, 'composer-input--empty': !draft }"
                ref="composerInput"
                @input="resizeComposer"
                @focus="isWriting = true; resizeComposer()"
                @paste="pasteFiles"
                enterkeyhint="enter"
                @keydown="handleKeydown"
              ></textarea>

              <button
                class="record-button"
                type="button"
                :disabled="!canStartRecording"
                aria-label="Gravar mensagem de voz"
                title="Gravar mensagem de voz"
                @click="toggleRecording"
              >
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="9" y="3" width="6" height="12" rx="3"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4m-4 0h8"/></svg>
              </button>

              <button class="send-button" :class="{ 'send-button--stop': stopMode }" type="submit" :disabled="(!stopMode && !canSend) || isRestoring || emailConnectionState === 'pending'" :aria-label="stopMode ? 'Interromper geração' : 'Enviar mensagem'">
                <svg v-if="stopMode" viewBox="0 0 20 20" aria-hidden="true"><rect x="6.25" y="6.25" width="7.5" height="7.5" rx="1.2" /></svg>
                <svg v-else viewBox="0 0 20 20" aria-hidden="true" focusable="false"><path d="M10 16V4m0 0L5.8 8.2M10 4l4.2 4.2" /></svg>
              </button>
            </div>
          </template>
        </div>
        <template v-if="!nativeComposerActive">
          <p v-if="transcription.errorMessage.value" class="composer-error" role="status">{{ transcription.errorMessage.value }}</p>
          <p v-if="voice.voiceMessage.value && !voice.voiceAvailable.value" class="composer-error" role="status">{{ voice.voiceMessage.value }}</p>
          <span v-if="transcription.isBusy.value || composerProfileNow() === 'desktop'" class="composer-hint">{{ transcription.isBusy.value ? 'Esc para cancelar' : 'Enter para enviar · Shift + Enter para nova linha' }}</span>
        </template>
      </form>
      </section>
    </div>

    <ConversationInfo v-if="infoTarget" :conversation-id="infoTarget.id" :created-at="infoTarget.createdAt" @close="infoTarget = null" />
    <VideoAttachmentDialog v-if="videoTarget" :citation="videoTarget.citation" :file-name="videoTarget.fileName" @close="videoTarget = null" />
    <RenameConversationDialog v-if="renameTarget" :title="renameTarget.title || 'Nova conversa'" :saving="isRenaming" :error="renameError" @cancel="renameTarget = null" @save="handleRenameConversation" />

    <FeedbackDialog
      v-if="feedbackTarget"
      :message="feedbackTarget.message"
      :rating="feedbackTarget.rating"
      :is-saving="isSavingFeedback"
      :error-message="feedbackErrorMessage"
      @cancel="closeFeedback"
      @submit="handleFeedbackSubmit"
    />

    <div v-if="deleteTarget" class="confirm-overlay" role="dialog" aria-modal="true" aria-label="Apagar conversa">
      <div class="confirm-dialog">
        <p>Apagar esta conversa?</p>
        <span>Ela sairá do histórico e não será usada para continuar raciocínios futuros.</span>
        <div class="confirm-dialog__actions">
          <button type="button" class="ghost-button" :disabled="isDeletingConversation" @click="cancelDeleteConversation">
            Cancelar
          </button>
          <button
            type="button"
            class="delete-confirm-button"
            :disabled="isDeletingConversation"
            @click="confirmDeleteConversation"
          >
            Apagar
          </button>
        </div>
      </div>
    </div>
  </main>
</template>
