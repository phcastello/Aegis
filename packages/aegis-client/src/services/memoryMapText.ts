// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Label placement on screen: every label is tested against the boxes already placed, so names never overlap.
export interface Box { x0: number; y0: number; x1: number; y1: number }
export type Measure = (text: string, font: string) => number;

export const NAME_FONT = '500 12.5px "Noto Sans","Segoe UI",system-ui,sans-serif';
export const BOLD_FONT = '600 13px "Noto Sans","Segoe UI",system-ui,sans-serif';
export const CHIP_FONT = '500 10.5px "Noto Sans","Segoe UI",system-ui,sans-serif';
export const CAPTION_FONT = '600 9.5px "Noto Sans","Segoe UI",system-ui,sans-serif';

export function overlaps(a: Box, b: Box): boolean {
  return a.x0 < b.x1 && a.x1 > b.x0 && a.y0 < b.y1 && a.y1 > b.y0;
}

export class LabelBoard {
  private boxes: Box[] = [];
  constructor(private readonly area: Box) {}
  free(box: Box): boolean {
    if (box.x0 < this.area.x0 || box.x1 > this.area.x1 || box.y0 < this.area.y0 || box.y1 > this.area.y1) return false;
    return !this.boxes.some(other => overlaps(box, other));
  }
  add(box: Box): void { this.boxes.push(box); }
  all(): Box[] { return this.boxes.slice(); }
  get count(): number { return this.boxes.length; }
}

// Whole words while they fit in two lines; the rest is cut with an ellipsis.
export function wrapLines(text: string, maxWidth: number, measure: Measure, font: string, maxLines = 2): string[] {
  const words = text.replace(/\s+/g, ' ').trim().split(' ');
  const lines: string[] = [];
  let current = '';
  for (const word of words) {
    const candidate = current ? `${current} ${word}` : word;
    if (measure(candidate, font) <= maxWidth || !current) current = candidate;
    else { lines.push(current); current = word; }
  }
  lines.push(current);
  if (lines.length <= maxLines) return lines.map((line, i) => (i === lines.length - 1 && measure(line, font) > maxWidth ? cut(line, maxWidth, measure, font) : line));
  const kept = lines.slice(0, maxLines - 1);
  kept.push(cut(lines.slice(maxLines - 1).join(' '), maxWidth, measure, font));
  return kept;
}

// Shortest text that fits: keeps code points whole, so emoji are never split.
export function cut(text: string, maxWidth: number, measure: Measure, font: string): string {
  if (measure(text, font) <= maxWidth) return text;
  const chars = Array.from(text);
  let end = chars.length - 1;
  while (end > 1 && measure(`${chars.slice(0, end).join('').trimEnd()}…`, font) > maxWidth) end -= 1;
  return `${chars.slice(0, end).join('').trimEnd()}…`;
}

// Twelve candidate spots around a star, in the order used by the prototype: right, left, below, above, then further out.
export function nameCandidates(sx: number, sy: number, radius: number, width: number, height = 16): Array<Box & { side: number }> {
  const r = radius + 3, h = height;
  const make = (x0: number, y0: number, side: number): Box & { side: number } => ({ x0: x0 - 3, y0, x1: x0 + width + 3, y1: y0 + h, side });
  return [
    make(sx + r + 5, sy - h / 2, 0), make(sx - r - 5 - width, sy - h / 2, 1), make(sx - width / 2, sy + r + 4, 2), make(sx - width / 2, sy - r - 4 - h, 3),
    make(sx + r + 3, sy + 3, 4), make(sx + r + 3, sy - h - 3, 5), make(sx - r - 3 - width, sy + 3, 6), make(sx - r - 3 - width, sy - h - 3, 7),
    make(sx + r + 16, sy - h / 2, 8), make(sx - r - 16 - width, sy - h / 2, 9), make(sx - width / 2, sy + r + 18, 10), make(sx - width / 2, sy - r - 18 - h, 11)
  ];
}

// First free candidate, starting from the star's last side so labels do not jump between frames.
export function placeName(board: LabelBoard, sx: number, sy: number, radius: number, width: number, lastSide: number, height = 16): { x: number; y: number; side: number } | null {
  const candidates = nameCandidates(sx, sy, radius, width, height);
  for (let i = 0; i < 12; i++) {
    const c = candidates[(Math.max(0, lastSide) + i) % 12];
    if (board.free(c)) {
      board.add(c);
      return { x: c.x0 + 3, y: c.y0, side: c.side };
    }
  }
  return null;
}

// A block (name plus relation chip) beside a star: right side first when the star is on the left half, and the reverse.
export function placeBlock(board: LabelBoard, sx: number, sy: number, radius: number, width: number, height: number, sides: number[]): { x: number; y: number; side: number } | null {
  for (const side of sides) {
    const c = nameCandidates(sx, sy, radius, width, height).find(box => box.side === side);
    if (c && board.free(c)) { board.add(c); return { x: c.x0 + 3, y: c.y0, side }; }
  }
  return null;
}

export function preferredSides(dx: number, dy: number): number[] {
  if (Math.abs(dx) >= Math.abs(dy)) return dx >= 0 ? [0, 1, 2, 3] : [1, 0, 2, 3];
  return dy >= 0 ? [2, 3, 0, 1] : [3, 2, 0, 1];
}

// Draw a name with a dark halo so it reads over the stars.
export function drawHaloText(ctx: CanvasRenderingContext2D, text: string, x: number, y: number, font: string, fill: string, alpha: number, align: CanvasTextAlign = 'left'): void {
  ctx.font = font; ctx.textAlign = align; ctx.globalAlpha = alpha;
  ctx.lineJoin = 'round'; ctx.lineWidth = 3.4; ctx.strokeStyle = 'rgba(5,9,20,.82)';
  ctx.strokeText(text, x, y);
  ctx.fillStyle = fill; ctx.fillText(text, x, y);
}
