// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

export interface SearchHit {
  conversationId: string;
  messageId: string | null;
  title: string;
  isPrimary: boolean;
  role: string | null;
  createdAt: string;
  snippet: string;
  marks: [number, number][];
}

export interface SearchResponse { hits: SearchHit[]; more: boolean }

export interface SearchState {
  status: 'idle' | 'loading' | 'done' | 'error';
  hits: SearchHit[];
  message: string | null;
}

const id = '[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}';
const linkPattern = new RegExp(`^aegis-message:(${id})(?::(${id}))?$`, 'i');

/** The chat answer cites a conversation as aegis-message:{conversation}[:{message}]; anything else stays a plain link. */
export function parseMessageLink(reference: string): { conversationId: string; messageId?: string } | null {
  const match = linkPattern.exec(reference);
  return match ? { conversationId: match[1].toLowerCase(), messageId: match[2]?.toLowerCase() } : null;
}

/** Splits a snippet on its highlighted ranges. The screen writes each part as text, never as HTML. */
export function snippetParts(snippet: string, marks: readonly (readonly [number, number])[]): { text: string; mark: boolean }[] {
  const parts: { text: string; mark: boolean }[] = [];
  let at = 0;
  for (const [start, length] of [...marks].sort((a, b) => a[0] - b[0])) {
    if (start < at || length <= 0 || start + length > snippet.length) continue;
    if (start > at) parts.push({ text: snippet.slice(at, start), mark: false });
    parts.push({ text: snippet.slice(start, start + length), mark: true });
    at = start + length;
  }
  if (at < snippet.length) parts.push({ text: snippet.slice(at), mark: false });
  return parts;
}

export function hitTitle(hit: SearchHit): string {
  return hit.isPrimary ? 'Conversa principal' : hit.title.trim() || 'Nova conversa';
}

export const minSearchLength = 2;

/** Search as you type: waits for a pause, cancels the request in flight and drops any answer that is no longer the latest. */
export function createSearchRunner(
  fetcher: (query: string, signal: AbortSignal) => Promise<SearchResponse>,
  publish: (state: SearchState) => void,
  delay = 300
) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  let controller: AbortController | undefined;
  let latest = 0;
  const idle: SearchState = { status: 'idle', hits: [], message: null };
  function failure(error: unknown): string {
    if ((error as { status?: number })?.status === 503) return 'A busca demorou. Tente de novo.';
    return error instanceof TypeError || (typeof navigator !== 'undefined' && navigator.onLine === false)
      ? 'Sem conexão. A busca precisa do servidor.' : 'Não foi possível buscar agora.';
  }
  async function run(query: string, turn: number): Promise<void> {
    controller = new AbortController();
    publish({ status: 'loading', hits: [], message: null });
    try {
      const response = await fetcher(query, controller.signal);
      if (turn !== latest) return;
      publish({ status: 'done', hits: response.hits, message: response.hits.length ? null : `Não achei '${query}' nas conversas.` });
    } catch (error) {
      if (turn !== latest) return;
      publish({ status: 'error', hits: [], message: failure(error) });
    }
  }
  return {
    input(text: string): void {
      const query = text.trim();
      clearTimeout(timer);
      controller?.abort();
      const turn = ++latest;
      if (query.length < minSearchLength) { publish(idle); return; }
      timer = setTimeout(() => void run(query, turn), delay);
    },
    dispose(): void { latest++; clearTimeout(timer); controller?.abort(); }
  };
}
