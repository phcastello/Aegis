// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export interface PlaceTreeNode { id: string; name: string; parentId: string | null }
export interface PlaceTreeRow<T extends PlaceTreeNode> { place: T; depth: number; last: boolean; guides: boolean[] }

// Depth-first rows. guides[i] is true when the ancestor at depth i + 1 is not its parent's last child,
// so a vertical line passes through this row at that level. Places unreachable from a root are listed last at depth 0.
export function placeTreeRows<T extends PlaceTreeNode>(places: T[]): PlaceTreeRow<T>[] {
  const rows: PlaceTreeRow<T>[] = []; const visited = new Set<string>();
  function add(parent: string | null, depth: number, guides: boolean[]) {
    const siblings = places.filter(place => place.parentId === parent).sort((a, b) => a.name.localeCompare(b.name));
    siblings.forEach((place, index) => {
      if (visited.has(place.id)) return;
      visited.add(place.id);
      const last = index === siblings.length - 1;
      rows.push({ place, depth, last, guides });
      add(place.id, depth + 1, depth === 0 ? [] : [...guides, !last]);
    });
  }
  add(null, 0, []);
  places.filter(place => !visited.has(place.id)).forEach(place => rows.push({ place, depth: 0, last: true, guides: [] }));
  return rows;
}
