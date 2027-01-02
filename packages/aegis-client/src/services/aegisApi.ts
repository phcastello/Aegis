// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import type { SearchResponse } from './conversationSearch';
import type {
  ChatAttachment,
  ChatStreamHandlers,
  Conversation,
  ConversationPage,
  ConversationSummary,
  MessageFeedbackResponse,
  MemoryActivitySnapshot,
  WebResearch,
  SendMessageRequest,
  SendMessageResponse,
  StartSpeechRequest,
  SubmitMessageFeedbackRequest,
  VoiceStatus,
  TranscriptionResponse,
  TranscriptionStatus
} from '../types/chat';

import type { ChatModelSaveResult, ChatModelSettings } from './chatModelSettings';
import { clientEnvironment } from './clientEnvironment';
import { parseWebResearchSourceCounts } from './streamTextPresentation';

function getApiBaseUrl(): string {
  return clientEnvironment().apiBaseUrl;
}

export class AegisApiError extends Error {
  constructor(message: string, readonly status: number) { super(message); }
}

export async function requestJson<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(`${getApiBaseUrl()}${path}`, {
    ...options,
    headers: {
      Accept: 'application/json',
      'Content-Type': 'application/json',
      ...options?.headers
    }
  });

  if (!response.ok) {
    let message = 'Não foi possível conectar com a Aegis.';

    try {
      const errorBody = (await response.json()) as { error?: string };
      message = errorBody.error ?? message;
    } catch {
      message = response.statusText || message;
    }

    throw new AegisApiError(message, response.status);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export function deviceTimeZone(): string | undefined {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined; } catch { return undefined; }
}

export async function sendMessage(request: SendMessageRequest): Promise<SendMessageResponse> {
  return requestJson<SendMessageResponse>('/api/chat/messages', {
    method: 'POST',
    body: JSON.stringify({ timeZoneId: deviceTimeZone(), ...request })
  });
}

export async function sendMessageStream(
  request: SendMessageRequest,
  handlers: ChatStreamHandlers,
  signal?: AbortSignal
): Promise<void> {
  const response = await fetch(`${getApiBaseUrl()}/api/chat/messages/stream`, {
    method: 'POST',
    headers: {
      Accept: 'application/x-ndjson',
      'Content-Type': 'application/json'
    },
    body: JSON.stringify({ timeZoneId: deviceTimeZone(), ...request, includeWebResearchSources: true }),
    signal
  });

  if (!response.ok || !response.body) {
    let message = 'Não foi possível iniciar a resposta da Aegis.';

    try {
      const errorBody = (await response.json()) as { error?: string; message?: string };
      message = errorBody.error ?? errorBody.message ?? message;
    } catch {
      message = response.statusText || message;
    }

    throw new AegisApiError(message, response.status);
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  let receivedDone = false;

  const processLine = (line: string): void => {
    if (!line.trim()) {
      return;
    }

    const event = JSON.parse(line) as {
      type?: string;
      conversationId?: string;
      userMessageId?: string;
      turnId?: string;
      content?: string;
      messageId?: string;
      assistantMessageId?: string;
      message?: string;
      category?: string;
      state?: string;
      conversationTitle?: string | null;
      titleSource?: string | null;
      memoryActivity?: MemoryActivitySnapshot | null;
      webResearch?: WebResearch | null;
      attachments?: ChatAttachment[];
      sources?: unknown;
    };

    switch (event.type) {
      case 'conversation':
        if (event.turnId && event.conversationId) {
          handlers.onConversation(event.turnId, event.conversationId, event.userMessageId);
        }
        break;
      case 'token':
        if (event.turnId && event.content) {
          handlers.onToken(event.turnId, event.content);
        }
        break;
      case 'tool_status':
        if (event.turnId && event.category &&
            (event.state === 'started' || event.state === 'completed' || event.state === 'failed') &&
            event.message) {
          handlers.onToolStatus?.(event.turnId, {
            category: event.category,
            state: event.state,
            message: event.message
          });
        }
        break;
      case 'web_research_sources': {
        const sources = parseWebResearchSourceCounts(event.sources);
        if (event.turnId && sources.length) handlers.onWebResearchSources?.(event.turnId, sources);
        break;
      }
      case 'announcement':
        if (event.turnId && event.assistantMessageId) handlers.onAnnouncement?.(event.turnId, event.assistantMessageId);
        break;
      case 'done':
        if (event.turnId && event.conversationId && (event.assistantMessageId || event.messageId)) {
          receivedDone = true;
          handlers.onDone({
            turnId: event.turnId,
            conversationId: event.conversationId,
            messageId: event.assistantMessageId || event.messageId!,
            conversationTitle: event.conversationTitle,
            titleSource: event.titleSource,
            memoryActivity: event.memoryActivity,
            webResearch: event.webResearch,
            attachments: event.attachments
          });
        }
        break;
      case 'error':
        {
          const message = event.message || 'A resposta da Aegis foi interrompida.';
          handlers.onError(message);
          throw new Error(message);
        }
    }
  };

  while (true) {
    const { value, done } = await reader.read();
    buffer += decoder.decode(value, { stream: !done });

    const lines = buffer.split('\n');
    buffer = lines.pop() ?? '';

    for (const line of lines) {
      processLine(line);
    }

    if (done) {
      break;
    }
  }

  processLine(buffer);

  if (!receivedDone) {
    throw new Error('A resposta da Aegis terminou antes da confirmação final.');
  }
}

export async function cancelTurn(turnId: string, signal?: AbortSignal): Promise<void> {
  await requestJson<void>(`/api/chat/turns/${encodeURIComponent(turnId)}`, { method: 'DELETE', signal });
}

export async function getHealth(signal?: AbortSignal): Promise<boolean | null> {
  const response = await fetch(`${getApiBaseUrl()}/api/health`, { cache: 'no-store', signal });
  // Authentication, throttling and other request errors say nothing about
  // server availability. Only an unavailable health service means offline.
  if (response.status >= 500) return false;
  if (!response.ok) return null;
  try { return ((await response.json()) as { status?: string }).status === 'ok'; } catch { return false; }
}

export function getEmailStatus(signal?: AbortSignal): Promise<{ isConnected: boolean; emailAddress: string | null }> {
  return requestJson<{ isConnected: boolean; emailAddress: string | null }>('/api/email/status', {
    cache: 'no-store',
    signal
  });
}

export async function completeTurnWithoutSpeech(turnId: string): Promise<void> {
  await requestJson<void>(`/api/chat/turns/${encodeURIComponent(turnId)}/complete`, { method: 'POST' });
}

export async function streamSpeech(
  request: StartSpeechRequest,
  onChunk: (chunk: Uint8Array) => Promise<void>,
  signal?: AbortSignal
): Promise<void> {
  const response = await fetch(`${getApiBaseUrl()}/api/voice/speech`, {
    method: 'POST',
    headers: { Accept: 'application/octet-stream', 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
    signal
  });
  if (!response.ok || !response.body) {
    const message = response.status === 404 ? 'Mensagem para áudio indisponível.'
      : response.status === 409 ? 'Não foi possível iniciar a voz neste turno.'
      : response.status === 503 || response.status === 504 ? 'Serviço de voz temporariamente indisponível.'
      : 'Não foi possível conectar ao serviço de voz.';
    throw new Error(message);
  }
  if (response.headers.get('X-Aegis-Audio-Format') !== 'pcm_s16le' ||
      response.headers.get('X-Aegis-Sample-Rate') !== '24000' ||
      response.headers.get('X-Aegis-Channels') !== '1') throw new Error('Invalid audio format.');
  const reader = response.body.getReader();
  try {
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      if (value) await onChunk(value);
    }
  } finally { reader.releaseLock(); }
}

export async function cancelSpeech(speechRequestId: string): Promise<void> {
  await requestJson<void>(`/api/voice/speech/${encodeURIComponent(speechRequestId)}`, { method: 'DELETE' });
}

export function getVoiceStatus(): Promise<VoiceStatus> {
  return requestJson<VoiceStatus>('/api/voice/status');
}

export function getTranscriptionStatus(signal?: AbortSignal): Promise<TranscriptionStatus> {
  return requestJson<TranscriptionStatus>('/api/voice/transcription/status', {
    cache: 'no-store',
    signal
  });
}

export async function transcribeAudio(
  audio: Blob,
  transcriptionRequestId: string,
  clientDurationMilliseconds: number,
  fileName: string,
  signal?: AbortSignal
): Promise<TranscriptionResponse> {
  const form = new FormData();
  form.append('audio', audio, fileName);
  form.append('transcriptionRequestId', transcriptionRequestId);
  form.append('clientDurationMilliseconds', String(clientDurationMilliseconds));

  const response = await fetch(`${getApiBaseUrl()}/api/voice/transcriptions`, {
    method: 'POST',
    headers: { Accept: 'application/json' },
    body: form,
    cache: 'no-store',
    signal
  });

  if (!response.ok) {
    let message = 'Não foi possível transcrever a gravação.';
    try {
      const errorBody = (await response.json()) as { error?: string };
      message = errorBody.error ?? message;
    } catch {
      message = response.statusText || message;
    }
    throw new Error(message);
  }

  return (await response.json()) as TranscriptionResponse;
}

export async function getConversation(conversationId: string): Promise<Conversation> {
  return requestJson<Conversation>(`/api/chat/conversations/${conversationId}`, { cache: 'no-store' });
}

export async function getPrimaryConversation(signal: AbortSignal): Promise<string | null> {
  const target = await requestJson<{ conversationId?: string }>('/api/chat/conversations/primary', { cache: 'no-store', signal });
  const id = target?.conversationId;
  return typeof id === 'string' && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id) ? id : null;
}

export function getMemoryActivity(assistantMessageId: string, signal?: AbortSignal): Promise<MemoryActivitySnapshot> {
  return requestJson<MemoryActivitySnapshot>(`/api/chat/messages/${encodeURIComponent(assistantMessageId)}/memory-activity`, {
    cache: 'no-store', signal
  });
}

export async function getConversations(limit = 30, cursor?: string | null, signal?: AbortSignal): Promise<ConversationPage> {
  const params = new URLSearchParams({ limit: String(limit) });
  if (cursor) {
    params.set('cursor', cursor);
  }

  return requestJson<ConversationPage>(`/api/chat/conversations?${params.toString()}`, { cache: 'no-store', signal });
}

export async function searchConversations(query: string, signal?: AbortSignal): Promise<SearchResponse> {
  return requestJson<SearchResponse>(`/api/chat/search?q=${encodeURIComponent(query)}`, { cache: 'no-store', signal });
}

export async function renameConversation(
  conversationId: string,
  title: string
): Promise<ConversationSummary> {
  return requestJson<ConversationSummary>(`/api/chat/conversations/${conversationId}/title`, {
    method: 'PATCH',
    body: JSON.stringify({ title })
  });
}

export async function deleteConversation(conversationId: string): Promise<void> {
  await requestJson<void>(`/api/chat/conversations/${conversationId}`, {
    method: 'DELETE'
  });
}

export async function submitMessageFeedback(
  messageId: string,
  request: SubmitMessageFeedbackRequest
): Promise<MessageFeedbackResponse> {
  return requestJson<MessageFeedbackResponse>(`/api/chat/messages/${messageId}/feedback`, {
    method: 'POST',
    body: JSON.stringify(request)
  });
}


export interface ProactiveActivity { conversationId: string; lastProactiveSequence: number; readProactiveSequence: number }
export function getProactiveActivity(signal?: AbortSignal): Promise<ProactiveActivity[]> { return requestJson('/api/chat/proactive-activity', { signal }); }
export function getProactiveMessages(id: string, after: number, signal?: AbortSignal): Promise<import('../types/chat').ChatMessage[]> {
  return requestJson(`/api/chat/conversations/${encodeURIComponent(id)}/proactive-messages?after=${after}`, { signal });
}
export function markProactiveRead(id: string, sequence: number): Promise<void> { return requestJson(`/api/chat/conversations/${encodeURIComponent(id)}/proactive-read`, { method: 'POST', body: JSON.stringify({ sequence }) }); }

export function getChatModelSettings(signal?: AbortSignal): Promise<ChatModelSettings> {
  return requestJson<ChatModelSettings>('/api/chat/model-settings', { cache: 'no-store', signal });
}

export function saveChatModelSettings(input: { model: string; reasoningEffort: string; revision: string }): Promise<ChatModelSaveResult> {
  return requestJson<ChatModelSaveResult>('/api/chat/model-settings', { method: 'PUT', body: JSON.stringify(input) });
}
