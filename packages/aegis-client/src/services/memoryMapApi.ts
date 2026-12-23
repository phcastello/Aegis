// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import type { MemoryMapData } from '../types/memoryMap';
import { requestJson } from './aegisApi';

// Read-only; the response is never cached and is kept only while the map is open.
export async function getMemoryMap(signal?: AbortSignal): Promise<MemoryMapData> {
  const data = await requestJson<MemoryMapData>('/api/memory/map', { cache: 'no-store', signal });
  if (!data || !Array.isArray(data.nodes) || !Array.isArray(data.links) || !Array.isArray(data.unlinked)) {
    throw new Error('Resposta do mapa fora do formato esperado.');
  }
  return data;
}
