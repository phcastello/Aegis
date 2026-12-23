// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import type { MapModel } from './memoryMapModel';
import { factsAt, linkEnded, linkVisible, monthOf, starVisible } from './memoryMapModel';

const MONTHS = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez'];

// Month index: year * 12 + (month - 1) in UTC, as produced by monthOf.
export function monthLabel(index: number): string {
  const month = ((index % 12) + 12) % 12;
  return `${MONTHS[month]} ${Math.floor(index / 12)}`;
}

export function timelineSpan(model: MapModel): number {
  return Math.max(0, model.monthMax - model.monthMin);
}

// Slider position 0..span is the month monthMin + position.
export function monthAt(model: MapModel, position: number): number {
  return model.monthMin + Math.min(timelineSpan(model), Math.max(0, Math.round(position)));
}

export function positionOf(model: MapModel, month: number): number {
  return Math.min(timelineSpan(model), Math.max(0, month - model.monthMin));
}

// Smoothed count of memories per month, 0..1, for the density curve behind the slider.
export function densityCurve(model: MapModel, buckets = 96): number[] {
  const span = timelineSpan(model);
  const counts = new Array<number>(span + 1).fill(0);
  for (const star of model.stars) if (star.month >= model.monthMin) counts[Math.min(span, star.month - model.monthMin)] += 2;
  for (const star of model.stars) for (const fact of star.facts) {
    const month = monthOf(fact.createdAt);
    if (month !== null && month >= model.monthMin) counts[Math.min(span, month - model.monthMin)] += 1;
  }
  const out: number[] = [];
  let max = 0;
  for (let b = 0; b < buckets; b++) {
    const i = Math.min(span, Math.floor(((b + 0.5) / buckets) * (span + 1)));
    let sum = 0, weight = 0;
    for (let k = -2; k <= 2; k++) {
      const j = i + k;
      if (j < 0 || j > span) continue;
      const w = 3 - Math.abs(k);
      sum += counts[j] * w; weight += w;
    }
    const value = weight ? sum / weight : 0;
    out.push(value);
    max = Math.max(max, value);
  }
  return out.map(value => (max ? Math.pow(value / max, 0.8) : 0));
}

export function timelineSummary(model: MapModel, month: number): { stars: number; links: number; ended: number } {
  let stars = 0, links = 0, ended = 0;
  for (const star of model.stars) if (starVisible(star, month)) stars++;
  for (const link of model.links) {
    if (!linkVisible(link, model, month)) continue;
    links++;
    if (linkEnded(link, month, model.monthMax)) ended++;
  }
  return { stars, links, ended };
}

export function factCountAt(model: MapModel, index: number, month: number): number {
  return factsAt(model.stars[index], month).length;
}
