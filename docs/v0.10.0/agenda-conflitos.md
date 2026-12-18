# Aviso de conflito na agenda (Etapa 4, v0.10.0)

Dois caminhos usam a mesma regra, em `backend/src/Aegis.Application/Calendar/CalendarConflicts.cs`:

- Sentinel de mudança no Google Agenda: nota no aviso de convite novo ou de mudança de horário (ver [sentinels.md](sentinels.md#avisos-de-mudança-no-google-agenda)).
- Chat: `conflictSummary` nas propostas de criar e alterar evento com horário, e no resultado da criação imediata.

## Quando conta como ocupado

- Só eventos com horário. Dia inteiro não conta.
- Só eventos de agenda que é do proprietário (papel `owner` na lista de agendas da Google; `MonitoredCalendar.Owned` na Sentinel). Compromissos em agendas compartilhadas, de colegas ou de família, inscritas ou ocultas não ocupam o horário dele.
- Não cancelados. Não transparentes (localização de trabalho e evento "livre"). Não recusados pelo proprietário. Não aniversário nem `fromGmail`.
- Tentativo, sem resposta, fora do escritório e foco contam como ocupados.
- Sobreposição estrita: `inicioA < fimB && inicioB < fimA`. Encostar no início ou no fim não é conflito. Duração zero não conta.
- O próprio evento (mesmo `EventId`) é excluído.

## Quando a nota aparece

- Sentinel: só em convite novo ou mudança de horário de evento numa agenda própria, e só se o horário novo ocupa o proprietário. Cita o primeiro evento sobreposto (o mais cedo) e diz se há outros no mesmo horário. Séries recorrentes avisadas juntas não recebem a nota. Mudança que só toca o horário antigo (o evento saiu de um horário que estava na janela) é checada no horário novo, mesmo que ele fique longe; o aviso segue a regra de horário da Sentinel.
- Chat: criação ou alteração de evento com horário, em agenda própria. A nota cita os eventos sobrepostos, em uma frase ("Sobrepõe-se a A e B no horário pedido."). Em evento recorrente, só a primeira ocorrência é checada. Sem sobreposição, nada é acrescentado.
- A nota é só informação. A proposta não é bloqueada e nunca há aviso de "sem conflito".

## Motivo da abordagem

- Silêncio por padrão (regra do proprietário e de AGENTS.md): só avisa quando há sobreposição com compromisso dele.
- Agendas de terceiros não entram: o evento de outra pessoa não ocupa o tempo do proprietário, como no free/busy do Google, que parte da agenda do próprio usuário.
- Sem chamada extra à API na Sentinel: usa a janela de 48 horas que o cursor já guarda. No chat, uma leitura por agenda própria no intervalo do evento.
- Nomes e contagens: a Sentinel cita um evento e diz "há outros"; o chat cita até todos os sobrepostos em uma frase, sem contar.

## Referências

- Eventos (`transparency`, `attendees[].responseStatus`, `status`): https://developers.google.com/workspace/calendar/api/v3/reference/events
- Estados de agenda (localização de trabalho transparente; foco e fora do escritório opacos): https://developers.google.com/workspace/calendar/api/guides/calendar-status
- Outlook "Mostrar como" (Livre, Tentativo, Ocupado, Fora do escritório): https://support.microsoft.com/en-US/Outlook/calendar/add-your-out-of-office-event-to-the-outlook-calendar-of-others (resultado de busca; o texto sobre tentativo não foi confirmado na página).
- Pesquisa e premissas completas: `artifacts/calendar-conflicts/design.md` (fora do repositório).

## Limites conhecidos

- Mesmo evento copiado em duas agendas próprias (mesmo `iCalUID`, `EventId` diferente) aparece como conflito consigo mesmo. Não tratado (shortcut: comparar `iCalUID` se isso aparecer).
- A nota da proposta pode ficar desatualizada até a confirmação. Não é revalidada ao confirmar.
- Cursores gravados antes desta versão não têm os campos novos (transparência, recusa, tipo). Até a próxima leitura completa (no máximo 24 horas), eles são lidos como não livres, não recusados e sem tipo especial. Pode haver um aviso falso nesse período.
- Não há teste com a conta Google real: as respostas são validadas com fakes. Os campos `transparency`, `attendees` e `eventType` precisam de validação em homologação.
- Falha de rede durante a consulta do chat ainda pode impedir a proposta (o erro de Google é tratado, o erro de rede não). A Sentinel não é afetada.
- Eventos recorrentes no chat: só a primeira ocorrência é checada, e o texto não diz isso.
- Testes com fakes; sem chamada real ao Google nem a modelo.
