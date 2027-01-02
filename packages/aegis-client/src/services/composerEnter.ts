// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

export type ComposerProfile = 'desktop' | 'mobile';

// The host's declared profile wins; the coarse-pointer query only covers web clients without a host.
export function composerProfile(declared: ComposerProfile | undefined, coarsePointer: boolean): ComposerProfile {
  return declared ?? (coarsePointer ? 'mobile' : 'desktop');
}

// Phone keyboards insert a newline on Enter; the send button is the only send path there.
export function enterSends(profile: ComposerProfile, shiftKey: boolean): boolean {
  return profile === 'desktop' && !shiftKey;
}
