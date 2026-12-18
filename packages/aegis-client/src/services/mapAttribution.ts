// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import DOMPurify from 'dompurify';
export function sanitizeMapAttribution(value: string): string {
  return DOMPurify.sanitize(value, { ALLOWED_TAGS: ['a'], ALLOWED_ATTR: ['href', 'title', 'target', 'rel'] });
}
