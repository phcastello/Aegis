// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import DOMPurify from 'dompurify';
export function sanitizeMapAttribution(value: string): string {
  return DOMPurify.sanitize(value, { ALLOWED_TAGS: ['a'], ALLOWED_ATTR: ['href', 'title', 'target', 'rel'] });
}
