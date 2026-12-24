// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

const reasons: Record<string, string> = {
  spoken_off: 'Desligado neste aparelho.',
  not_paired: 'Este computador ainda não está pareado.',
  no_reference_phone: 'Falta escolher o seu celular em Dispositivos.',
  phone_not_home: 'O celular não confirmou que você está em casa.',
  no_recent_activity: 'Ninguém usou este computador há pouco.',
  session_not_active: 'A sessão está bloqueada ou não é a ativa.',
  do_not_disturb: 'O modo não perturbe está ligado.',
  output_muted: 'A saída de som está sem áudio.',
  output_unavailable: 'A saída de som não está disponível.',
  private_audio_required: 'No horário de silêncio é preciso um fone.',
  playback_failed: 'A fala falhou ao tocar.',
  in_call: 'O celular está em uma chamada.',
  hands_free_open: 'Há uma conversa por voz aberta.',
  background_blocked: 'O Android não deixou falar com a tela apagada.',
  announcement_spacing: 'Outro lembrete falou há menos de um minuto.',
  other_device_chosen: 'Outro aparelho foi escolhido para falar.',
  no_eligible_device: 'Nenhum aparelho estava apto a falar.',
  no_due_reminder: 'Nenhum lembrete estava vencido.',
  server_unavailable: 'Não foi possível falar com a Aegis.',
};

/** One short sentence for a reason code; empty when there is none. */
export function spokenReasonText(reason: string | null | undefined): string {
  return reason ? reasons[reason] ?? 'Motivo desconhecido.' : '';
}
