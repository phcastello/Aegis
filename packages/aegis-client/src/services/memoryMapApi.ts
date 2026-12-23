// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
