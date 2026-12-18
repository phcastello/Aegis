// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Common;
using Aegis.Application.Tools;
using Aegis.Domain;
using Aegis.Domain.Entities;

namespace Aegis.Application.Email.Tools;

// Block and unblock are proposals like other mutations: the address is stored on the pending action.
public abstract class EmailSenderRulePendingTool(IAegisDbContext dbContext) : EmailToolBase
{
    public override JsonElement ParametersSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {
            "senderAddress": {
              "type": "string",
              "description": "Endereço exato do remetente, como aparece no e-mail. Nunca um domínio inteiro."
            }
          },
          "required": ["senderAddress"],
          "additionalProperties": false
        }
        """);

    protected abstract string ActionType { get; }

    protected abstract string Verb { get; }

    public override async Task<AegisToolResult> ExecuteAsync(
        JsonElement arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!await PendingActionGuard.HasValidUserMessageAsync(dbContext, context, cancellationToken: cancellationToken))
            return RecoverableArgumentError(new { error = "invalid_email_tool_arguments", message = "A mensagem atual precisa pertencer a esta conversa." });
        var previous = await dbContext.GetUnresolvedPendingEmailActionsAsync(context.ConversationId, cancellationToken);
        if (previous.Any(action => action.MayHaveAppliedChanges))
            return Error("email_action_outcome_unknown", "Há uma tentativa anterior com possíveis efeitos, mesmo se expirada. Verifique a regra antes de propor outra.");

        var address = GmailSenderAddress.Parse(GetString(arguments, "senderAddress"));
        if (address is null)
            return RecoverableArgumentError(new { error = "invalid_email_tool_arguments", message = "Informe o endereço exato do remetente, no formato nome@dominio." });

        var summary = $"{Verb} {address}";
        var pendingAction = new PendingEmailAction(
            context.ConversationId, ActionType, "[]", summary, DateTimeOffset.UtcNow.AddMinutes(10), address);
        foreach (var old in previous)
        {
            old.Supersede(pendingAction.Id);
            dbContext.AddEmailActionAudit(new(context.ConversationId, "supersede_" + old.ActionType, old.EmailIdsJson,
                context.UserMessageId, true, "Proposta " + old.Id + " substituída por " + pendingAction.Id));
        }
        dbContext.AddPendingEmailAction(pendingAction);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            pendingActionId = pendingAction.Id,
            supersededActionIds = previous.Select(old => old.Id),
            pendingAction.ActionType,
            pendingAction.HumanSummary,
            pendingAction.ExpiresAt,
            userMessage = $"Proposta preparada: {summary}. Apresente o resumo e peça confirmação em uma nova mensagem; ainda não executei a alteração."
        });
    }
}

public sealed class EmailBlockSenderTool(IAegisDbContext dbContext) : EmailSenderRulePendingTool(dbContext)
{
    public override string Name => "email_block_sender";

    public override string Description =>
        "Prepara proposta para bloquear um remetente exato no Gmail: novos emails dele vão para spam sem aviso. Não executa até confirmação em turno posterior.";

    protected override string ActionType => EmailActionTypes.BlockSender;

    protected override string Verb => "bloquear o remetente";
}

public sealed class EmailUnblockSenderTool(IAegisDbContext dbContext) : EmailSenderRulePendingTool(dbContext)
{
    public override string Name => "email_unblock_sender";

    public override string Description =>
        "Prepara proposta para remover o bloqueio ou silenciamento de um remetente exato, voltando a notificar sobre ele. Não executa até confirmação em turno posterior.";

    protected override string ActionType => EmailActionTypes.UnblockSender;

    protected override string Verb => "desbloquear o remetente";
}

public sealed class EmailListSenderRulesTool(GmailSenderRuleStore senderRules) : EmailToolBase
{
    public override string Name => "email_list_sender_rules";

    public override string Description =>
        "Lista remetentes bloqueados ou silenciados pela Aegis no Gmail. Use para mostrar o que pode ser desbloqueado.";

    public override JsonElement ParametersSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {},
          "additionalProperties": false
        }
        """);

    public override async Task<AegisToolResult> ExecuteAsync(
        JsonElement arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var rules = await senderRules.ListAsync(cancellationToken);
        return Ok(new
        {
            rules = rules.Select(rule => new { senderAddress = rule.SenderAddress, mode = rule.Mode }),
            count = rules.Count
        });
    }
}
