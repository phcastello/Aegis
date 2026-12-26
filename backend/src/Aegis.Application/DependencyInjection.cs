// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Reminders;
using Aegis.Application.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Aegis.Application.Chat;
using Aegis.Application.Calendar;
using Aegis.Application.Calendar.Tools;
using Aegis.Application.Email;
using Aegis.Application.Email.Tools;
using Aegis.Application.Feedback;
using Aegis.Application.Models;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Sentinels;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Application.Voice.Transcription;
using Aegis.Application.Observability;
using Microsoft.Extensions.DependencyInjection;

namespace Aegis.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ReminderService>();
        services.AddScoped<ReminderSeriesService>();
        services.AddScoped<ReminderActionService>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.PlaceListTool>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.PlaceResolveTool>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.LocationStatusTool>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.GeographicReminderCreateTool>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.GeographicReminderListTool>();
        services.AddScoped<IAegisTool, Aegis.Application.Places.GeographicReminderChangeTool>();
        services.AddScoped<MemoryService>();
        services.AddScoped<MemorySemanticSearch>();
        services.AddScoped<MemoryEntityResolver>();
        services.AddScoped<MemoryGraphQuery>();
        services.AddScoped<MemoryHybridRetriever>();
        services.AddScoped<MemoryClaimRetriever>();
        services.AddSingleton(new MemoryClaimRetrieverOptions());
        services.AddScoped<MemoryMapService>();
        services.AddScoped<MemoryAutomaticIngestionService>();
        services.AddScoped<MemoryClaimIngestionService>();
        services.AddScoped<IAegisTool, MemoryRememberTool>();
        services.AddScoped<IAegisTool, MemorySearchTool>();
        services.AddScoped<IAegisTool, MemoryUpdateTool>();
        services.AddScoped<IAegisTool, MemoryForgetTool>();
        services.AddScoped<IAegisTool, ReminderCreateTool>();
        services.AddScoped<IAegisTool, ReminderListTool>();
        services.AddScoped<IAegisTool, ReminderUpdateTool>();
        services.AddScoped<IAegisTool, ReminderCancelTool>();
        services.AddScoped<IAegisTool, ReminderSeriesCreateTool>();
        services.AddScoped<IAegisTool, ReminderSeriesListTool>();
        services.AddScoped<IAegisTool, ReminderSeriesChangeTool>();
        services.AddScoped<IAegisTool, ReminderActionTool>();
        services.AddSingleton<SentinelToolReferences>();
        services.AddScoped<IAegisTool, SentinelCreateTool>();
        services.AddScoped<IAegisTool, SentinelEnableGeneralGmailTool>();
        services.AddScoped<IAegisTool, SentinelEnableTechnologyNewsTool>();
        services.AddScoped<IAegisTool, SentinelListTool>();
        services.AddScoped<IAegisTool, SentinelUpdateTool>();
        services.AddScoped<IAegisTool, SentinelHistoryTool>();
        services.AddScoped<IAegisTool, SentinelAcknowledgeTool>();
        services.AddScoped<IAegisTool, NoticeLessonSaveTool>();
        services.AddScoped<IAegisTool, NoticeLessonListTool>();
        services.AddScoped<IAegisTool, NoticeLessonRemoveTool>();
        services.AddScoped<IChatService, ChatService>();
        services.AddSingleton<AegisMetrics>();
        services.AddScoped<IVoiceService, VoiceService>();
        services.AddScoped<ISpeechTranscriptionService, SpeechTranscriptionService>();
        services.AddScoped<IVideoAttachmentAudio, VideoAttachmentAudio>();
        services.AddSingleton<VoiceStatusCache>();
        services.AddSingleton<IActiveTurnRegistry, ActiveTurnRegistry>();
        services.AddSingleton<VoiceInterruptionReceipts>();
        services.AddScoped<VoiceInterruptionDecisionService>();
        services.AddScoped<IConversationTitleService, ConversationTitleService>();
        services.AddScoped<IMessageFeedbackService, MessageFeedbackService>();
        services.AddScoped<CalendarToolContextService>();
        services.AddScoped<IAegisTool, CalendarGetStatusTool>();
        services.AddScoped<IAegisTool, CalendarCreateConnectLinkTool>();
        services.AddScoped<IAegisTool, CalendarListCalendarsTool>();
        services.AddScoped<IAegisTool, CalendarListEventsTool>();
        services.AddScoped<IAegisTool, CalendarGetEventTool>();
        services.AddScoped<IAegisTool, CalendarCreateEventTool>();
        services.AddScoped<IAegisTool, CalendarUpdateEventTool>();
        services.AddScoped<IAegisTool, CalendarDeleteEventTool>();
        services.AddScoped<IAegisTool, CalendarAmendPendingActionTool>();
        services.AddScoped<IAegisTool, CalendarConfirmPendingActionTool>();
        services.AddScoped<IAegisTool, CalendarCancelPendingActionTool>();
        services.AddScoped<IEmailToolContextService, EmailToolContextService>();
        services.AddScoped<IAegisToolLoop, AegisToolLoop>();
        services.AddScoped<IAegisToolRegistry, AegisToolRegistry>();
        services.AddScoped<IAegisTool, AttachmentReadTool>();
        services.AddScoped<IAegisTool, PublicPageReadTool>();
        services.AddScoped<IAegisTool, AttachImageTool>();
        services.AddScoped<AttachmentVideoTool>();
        services.AddScoped<IAegisTool>(provider => provider.GetRequiredService<AttachmentVideoTool>());
        services.AddScoped<IAegisTool, EmailGetStatusTool>();
        services.AddScoped<IAegisTool, EmailCreateConnectLinkTool>();
        services.AddScoped<IAegisTool, EmailSearchTool>();
        services.AddScoped<IAegisTool, EmailReadTool>();
        services.AddScoped<IAegisTool, EmailReadThreadTool>();
        services.AddScoped<IAegisTool, EmailMarkReadTool>();
        services.AddScoped<IAegisTool, EmailMarkUnreadTool>();
        services.AddScoped<IAegisTool, EmailStarTool>();
        services.AddScoped<IAegisTool, EmailUnstarTool>();
        services.AddScoped<IAegisTool, EmailMarkImportantTool>();
        services.AddScoped<IAegisTool, EmailUnmarkImportantTool>();
        services.AddScoped<IAegisTool, EmailConfirmPendingActionTool>();
        services.AddScoped<IAegisTool, EmailMarkSpamTool>();
        services.AddScoped<IAegisTool, EmailBlockSenderTool>();
        services.AddScoped<IAegisTool, EmailUnblockSenderTool>();
        services.AddScoped<IAegisTool, EmailListSenderRulesTool>();
        services.AddScoped<GmailSenderRuleStore>();
        services.AddScoped<IAegisTool, EmailCancelPendingActionTool>();
        services.AddSingleton<IConversationTitleJobQueue, ConversationTitleJobQueue>();
        services.AddSingleton<IRuntimeContextProvider, RuntimeContextProvider>();
        services.AddScoped<IPromptBuilder, PromptBuilder>();

        return services;
    }
}
