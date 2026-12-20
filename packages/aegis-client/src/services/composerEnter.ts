// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export type ComposerProfile = 'desktop' | 'mobile';

// The host's declared profile wins; the coarse-pointer query only covers web clients without a host.
export function composerProfile(declared: ComposerProfile | undefined, coarsePointer: boolean): ComposerProfile {
  return declared ?? (coarsePointer ? 'mobile' : 'desktop');
}

// Phone keyboards insert a newline on Enter; the send button is the only send path there.
export function enterSends(profile: ComposerProfile, shiftKey: boolean): boolean {
  return profile === 'desktop' && !shiftKey;
}
