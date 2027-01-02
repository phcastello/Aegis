// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Mirrors GET /api/nodes/settings/ai-usage ("Uso de IA"). Cost is an estimate from public list prices.
export interface AiUsageLine { purpose: string; calls: number; tokens: number; cacheReadTokens: number; outputTokens: number; webSearches: number; costUsd: number; unpricedCalls: number; failures: number }
export interface AiUsagePeriod { key: 'today' | 'days7' | 'days30'; costUsd: number; lines: AiUsageLine[] }
export interface AiUsage { periods: AiUsagePeriod[]; estimate: string }

const purposes: Record<string, string> = {
  chat: 'Conversa por texto', voice: 'Conversa por voz', voice_judge: 'Decisões da voz', voice_warm: 'Preparo da voz',
  research: 'Pesquisa em segundo plano', sentinel_evaluation: 'Avisos: avaliação', sentinel_news_selection: 'Avisos: notícias',
  sentinel_task: 'Avisos: tarefas', sentinel_digest: 'Avisos: resumo', sentinel_initiative_think: 'Iniciativa: ideia', sentinel_initiative_judge: 'Iniciativa: decisão',
  reminder_intervention: 'Lembretes', preview: 'Prévia de notificações', title: 'Títulos das conversas', memory_learning: 'Aprendizado da memória',
  embedding: 'Busca na memória', refusal: 'Respostas a recusas', other: 'Outros usos',
};

export const periodLabels: Record<AiUsagePeriod['key'], string> = { today: 'Hoje', days7: '7 dias', days30: '30 dias' };

export function purposeLabel(purpose: string): string { return purposes[purpose] ?? 'Outros usos'; }

/** "US$ 1,25"; below one cent it says so instead of showing zero. */
export function dollars(value: number): string {
  if (value > 0 && value < 0.01) return 'menos de US$ 0,01';
  return `US$ ${value.toFixed(2).replace('.', ',')}`;
}

/** Width of a bar, 0 to 100, against the most expensive line; lines with no price fall back to tokens. */
export function barPercent(line: AiUsageLine, lines: AiUsageLine[]): number {
  const byCost = lines.some(item => item.costUsd > 0);
  const top = Math.max(...lines.map(item => byCost ? item.costUsd : item.tokens), 0);
  const mine = byCost ? line.costUsd : line.tokens;
  return top > 0 ? Math.max(2, Math.round(mine / top * 100)) : 0;
}

/** One plain sentence under a line: calls, and what is not priced or failed. */
export function lineDetail(line: AiUsageLine): string {
  const parts = [`${line.calls} ${line.calls === 1 ? 'chamada' : 'chamadas'}`];
  if (line.unpricedCalls > 0) parts.push(`${line.unpricedCalls} sem preço conhecido`);
  if (line.failures > 0) parts.push(`${line.failures} ${line.failures === 1 ? 'falhou' : 'falharam'}`);
  return parts.join(', ');
}
