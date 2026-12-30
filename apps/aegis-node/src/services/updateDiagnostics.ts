// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

export type UpdatePhase = 'discovery' | 'download' | 'verification' | 'install_permission' | 'installer_launch';

const messages: Record<string, [UpdatePhase, string]> = {
  update_feed_missing: ['discovery', 'O manifesto de atualizações não está disponível. Tente novamente mais tarde.'],
  update_feed_unavailable: ['discovery', 'Não foi possível consultar as atualizações. Confira a conexão e tente novamente.'],
  update_timeout: ['discovery', 'A consulta de atualizações demorou demais. Tente novamente.'],
  update_metadata_invalid: ['discovery', 'O manifesto retornou informações inválidas. Nenhum arquivo foi instalado.'],
  update_asset_mismatch: ['discovery', 'Os dados do instalador não correspondem à versão anunciada.'],
  update_download_failed: ['download', 'Não foi possível baixar o instalador. Confira a conexão e tente novamente.'],
  update_archive_invalid: ['verification', 'O arquivo baixado não pôde ser validado. Tente baixar novamente.'],
  update_package_mismatch: ['verification', 'O instalador não corresponde a este aplicativo.'],
  update_version_mismatch: ['verification', 'O instalador não corresponde à versão anunciada.'],
  update_signature_mismatch: ['verification', 'A assinatura do instalador não corresponde à Aegis instalada.'],
  update_permission_failed: ['install_permission', 'Não foi possível abrir a permissão de instalação do Android.'],
  update_authorization_failed: ['install_permission', 'Não foi possível abrir a autorização do Fedora. Tente novamente na sessão gráfica.'],
  update_install_cancelled: ['install_permission', 'Instalação cancelada. Você pode tentar novamente.'],
  update_install_busy: ['installer_launch', 'Já há uma instalação em andamento.'],
  update_android_1: ['installer_launch', 'O Android não conseguiu instalar a atualização. Tente de novo.'],
  update_android_2: ['installer_launch', 'O Android bloqueou a instalação. Veja se o Play Protect ou outra proteção barrou a Aegis.'],
  update_android_4: ['installer_launch', 'O Android disse que o arquivo da atualização é inválido. Tente baixar de novo.'],
  update_android_5: ['installer_launch', 'Outra instalação estava em andamento. Tente de novo.'],
  update_android_6: ['installer_launch', 'Falta espaço no celular para instalar. Libere espaço e tente de novo.'],
  update_android_7: ['installer_launch', 'A atualização não é compatível com este celular.'],
  update_android_8: ['installer_launch', 'O Android demorou demais para instalar. Tente de novo.'],
  update_no_answer: ['installer_launch', 'O Android não respondeu. Feche a Aegis e abra de novo para tentar outra vez.'],
  update_installer_returned: ['installer_launch', 'A atualização ainda não terminou. O Android pode estar conferindo o arquivo. Se não terminar, use as opções abaixo.'],
  update_installer_failed: ['installer_launch', 'Não foi possível abrir o instalador do sistema.'],
};

export function updateFailure(error: unknown, fallback: UpdatePhase) {
  const candidate = typeof error === 'string' ? error : error instanceof Error ? error.message : '';
  const known = Object.prototype.hasOwnProperty.call(messages, candidate) ? messages[candidate] : undefined;
  if (known) return { code: candidate, phase: known[0], message: known[1] };
  return { code: fallback === 'discovery' ? 'update_check_failed' : 'update_install_failed', phase: fallback,
    message: fallback === 'discovery' ? 'Não foi possível verificar atualizações. Confira a conexão e tente novamente.' : 'Não foi possível atualizar. Tente novamente.' };
}

const attempts: Record<string, string> = {
  downloading: 'baixando', verifying: 'conferindo', installing: 'instalando', waiting_user: 'esperando confirmação',
  success: 'instalada', failed: 'falhou', cancelled: 'cancelada', no_answer: 'sem resposta do Android', handed_off: 'instalador do Android aberto', not_finished: 'ainda não terminou',
};
export const attemptLabel = (status: string) => attempts[status] ?? status;
/** Seconds of the attempt; a success counts from the hand-over to Android, not from the download. */
export const attemptSeconds = (a: { status: string; startedAt: number; committedAt: number; endedAt: number }) => Math.round((a.endedAt - (a.status === 'success' && a.committedAt ? a.committedAt : a.startedAt)) / 1000);

const traceText: Record<string, (a: string) => string> = {
  handover: () => 'Arquivo entregue ao instalador do Android',
  apk_opened: () => 'O instalador abriu o arquivo',
  session_created: (a) => `Sessão ${a} criada pelo Android`,
  session_committed: (a) => `Sessão ${a} confirmada, ainda antes da verificação`,
  session_verifying: (a) => `Sessão ${a} entregue à verificação e à instalação`,
  session_ok: (a) => `Sessão ${a} terminou: instalada`,
  session_failed: (a) => `Sessão ${a} terminou: falhou`,
  process_start: () => 'A Aegis iniciou um processo novo',
  verifier_timeout: (a) => a === 'unreadable' ? 'Tempo do verificador de pacotes: o Android não deixa ler' : `Tempo do verificador de pacotes: ${a} ms`,
  verifier_default_response: (a) => a === 'unreadable' ? 'Resposta padrão do verificador: o Android não deixa ler' : `Resposta padrão do verificador: ${a}`,
};
/** One plain line per recorded step, with the seconds since the last hand-over to Android; nothing if it never got there. */
export function traceLines(trace: [number, string, string][] | undefined): string[] {
  if (!trace?.some(([, event]) => event === 'handover')) return [];
  let zero = trace[0][0];
  return trace.map(([t, event, arg]) => {
    if (event === 'handover') zero = t;
    let text = traceText[event]?.(arg);
    const check = /^check_(\d+)$/.exec(event);
    if (check) { const [open, progress] = arg.split(',').map(Number); text = open ? `Conferência aos ${check[1]} s: ${open} sessão(ões) do Android aberta(s), progresso ${progress}%` : `Conferência aos ${check[1]} s: nenhuma sessão do Android visível para a Aegis`; }
    return `${Math.max(0, Math.round((t - zero) / 1000))} s: ${text ?? event}`;
  });
}
