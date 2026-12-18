// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export function emailConnectionSuccessMessage(address: string | null): string {
  return address ? `Conta Google conectada como ${address}.` : 'Conta Google conectada.';
}
