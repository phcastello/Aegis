// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

export function emailConnectionSuccessMessage(address: string | null): string {
  return address ? `Conta Google conectada como ${address}.` : 'Conta Google conectada.';
}
