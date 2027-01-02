// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Reminders;
using Aegis.Application.Trips;
using Aegis.Infrastructure.Reminders;
using Aegis.Application.Common;
using Aegis.Application.Chat;
using Aegis.Application.Calendar;
using Aegis.Application.Google;
using Aegis.Infrastructure.Calendar;
using Aegis.Application.Email;
using Aegis.Application.Prompts;
using Aegis.Application.Models;
using Aegis.Application.Tools;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Email;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Titles;
using Aegis.Infrastructure.Tools;
using Aegis.Infrastructure.Voice;
using Aegis.Infrastructure.Voice.Transcription;
using Aegis.Application.Memory;
using Aegis.Infrastructure.Memory;
using Aegis.Application.Voice;
using Aegis.Application.Voice.Transcription;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace Aegis.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("AegisDatabase")
            ?? throw new InvalidOperationException("Connection string 'AegisDatabase' was not found.");

        services.AddSingleton<ConversationChangeCommitInterceptor>();
        services.AddDbContext<AegisDbContext>((provider, options) =>
            options.UseNpgsql(connectionString).AddInterceptors(provider.GetRequiredService<ConversationChangeCommitInterceptor>()));

        services.AddScoped<Aegis.Application.Nodes.INodeTransportHistory, Aegis.Infrastructure.Nodes.NodeTransportHistory>();
        services.AddScoped<Aegis.Application.Nodes.INodeRegistry, Aegis.Infrastructure.Nodes.NodeRegistry>();
        services.AddScoped<IAegisDbContext>(provider => provider.GetRequiredService<AegisDbContext>());
        services.AddScoped<IPrimaryConversation, PrimaryConversationService>();
        services.AddScoped<IOwnerInstructions, OwnerInstructionsStore>();
        services.AddScoped<IChatModelSettings, OwnerChatModelStore>();
        services.AddScoped<ChatUploadStore>();
        services.AddSingleton<IScriptArtifactStore, ScriptArtifactStore>();
        services.AddHostedService<ChatUploadCleanup>();
        services.AddDataProtection()
            .SetApplicationName("Aegis");

        var webSearch = new WebSearchOptions();
        configuration.GetSection(WebSearchOptions.SectionName).Bind(webSearch);
        webSearch.Enabled = ReadBool(configuration, "AEGIS_WEB_SEARCH_ENABLED", webSearch.Enabled);
        webSearch.MaxSearchActionsPerTurn = ReadIntAny(configuration, webSearch.MaxSearchActionsPerTurn,
            "AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS", "AEGIS_WEB_SEARCH_MAX_CALLS");
        if (webSearch.MaxSearchActionsPerTurn is < 1 or > 20)
            throw new InvalidOperationException("Invalid web search action budget.");
        services.AddSingleton(webSearch);
        services.AddSingleton<ScriptWorkspace>();
        services.AddSingleton<IScriptWorkspaceCleanup>(p => p.GetRequiredService<ScriptWorkspace>());
        services.AddHostedService<ScriptWorkspaceCleanup>();
        services.AddSingleton<IPythonScriptRunner, WasmPythonScriptRunner>();
        services.AddScoped<PythonScriptTool>();
        services.AddScoped<IAegisTool>(provider => provider.GetRequiredService<PythonScriptTool>());
        services.AddSingleton<ResearchFaviconDiscovery>();
        services.AddScoped<ResearchJobStore>();
        services.AddScoped<IResearchDelegationQueue>(provider => provider.GetRequiredService<ResearchJobStore>());
        services.AddScoped<IBackgroundWorkStatusReader>(provider => provider.GetRequiredService<ResearchJobStore>());
        services.AddScoped<IAegisTool, BackgroundWorkStatusTool>();
        services.AddHostedService<ResearchWorker>();
        services.AddSingleton<IWebSearchUsageRecorder, WebSearchUsageRecorder>();
        services.AddSingleton<IModelUsageLedger, ModelUsageLedger>();

        services.Configure<OpenAIOptions>(options =>
        {
            configuration.GetSection(OpenAIOptions.SectionName).Bind(options);
            options.ApiKey = Read(configuration, "OPENAI_API_KEY", options.ApiKey);
            options.BaseUrl = Read(configuration, "AEGIS_OPENAI_BASE_URL", options.BaseUrl);
            options.ChatModel = Read(configuration, "AEGIS_CHAT_MODEL", options.ChatModel);
            options.ChatReasoningEffort = Read(configuration, "AEGIS_CHAT_REASONING_EFFORT", options.ChatReasoningEffort);
            options.ServiceTier = Read(configuration, "AEGIS_OPENAI_SERVICE_TIER", options.ServiceTier);
            options.StoreResponses = ReadBool(
                configuration,
                "AEGIS_OPENAI_STORE_RESPONSES",
                options.StoreResponses);
            options.MaxOutputTokens = ReadInt(
                configuration,
                "AEGIS_MAX_OUTPUT_TOKENS",
                options.MaxOutputTokens);
        });
        services.AddHttpClient<OpenAIResponsesClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<OpenAIOptions>>().Value;
            var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl)
                ? OpenAIOptions.DefaultBaseUrl
                : options.BaseUrl;

            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromMinutes(5);
        });

        services.Configure<AnthropicOptions>(options =>
        {
            options.ApiKey = Read(configuration, "ANTHROPIC_API_KEY", null);
            options.ChatModel = Read(configuration, "AEGIS_ANTHROPIC_CHAT_MODEL", options.ChatModel);
            options.UtilityModel = Read(configuration, "AEGIS_ANTHROPIC_UTILITY_MODEL", options.UtilityModel);
            options.ChatReasoningEffort = Read(configuration, "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT",
                options.ChatReasoningEffort).ToLowerInvariant();
            options.VoiceModel = Read(configuration, "AEGIS_ANTHROPIC_VOICE_MODEL", options.VoiceModel);
            options.VoiceReasoningEffort = Read(configuration, "AEGIS_ANTHROPIC_VOICE_REASONING_EFFORT",
                options.VoiceReasoningEffort).ToLowerInvariant();
            options.BackgroundModel = Read(configuration, "AEGIS_ANTHROPIC_BACKGROUND_MODEL", options.BackgroundModel);
            options.BackgroundReasoningEffort = Read(configuration, "AEGIS_ANTHROPIC_BACKGROUND_REASONING_EFFORT",
                options.BackgroundReasoningEffort).ToLowerInvariant();
            options.MaxOutputTokens = ReadInt(configuration, "AEGIS_MAX_OUTPUT_TOKENS", options.MaxOutputTokens);
        });
        services.AddOptions<AiProviderOptions>().Configure(options =>
        {
            options.DefaultProvider = Read(configuration, "AEGIS_AI_PROVIDER", AiProviderOptions.OpenAI).ToLowerInvariant();
            var fallback = Read(configuration, "AEGIS_AI_FALLBACK_PROVIDER", null).ToLowerInvariant();
            options.FallbackProvider = fallback is "" or "null" ? null : fallback;
        }).Validate(options => options.DefaultProvider is AiProviderOptions.OpenAI or AiProviderOptions.Anthropic &&
            options.FallbackProvider is null or AiProviderOptions.OpenAI or AiProviderOptions.Anthropic &&
            options.DefaultProvider != options.FallbackProvider,
            "Invalid AEGIS_AI_PROVIDER/AEGIS_AI_FALLBACK_PROVIDER. Choose distinct supported providers or leave fallback empty.")
          .Validate<IOptions<AnthropicOptions>>((route, anthropic) =>
            (route.DefaultProvider != AiProviderOptions.Anthropic && route.FallbackProvider != AiProviderOptions.Anthropic) ||
            !string.IsNullOrWhiteSpace(anthropic.Value.ApiKey), "ANTHROPIC_API_KEY is required for this route.")
          .Validate<IOptions<OpenAIOptions>>((route, openai) =>
            (route.FallbackProvider is null && string.IsNullOrWhiteSpace(configuration["AEGIS_AI_PROVIDER"])) ||
            (route.DefaultProvider != AiProviderOptions.OpenAI && route.FallbackProvider != AiProviderOptions.OpenAI) ||
            !string.IsNullOrWhiteSpace(openai.Value.ApiKey), "OPENAI_API_KEY is required for this route.")
          .ValidateOnStart();

        static void ConfigureAnthropic(IServiceProvider provider, HttpClient client)
        {
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<AnthropicOptions>>().Value.BaseUrl);
            client.Timeout = TimeSpan.FromMinutes(5);
        }
        services.AddHttpClient<AnthropicMessagesClient>(ConfigureAnthropic)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<AuxiliaryModelClient>(ConfigureAnthropic)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddKeyedTransient<IAegisModelClient>(AiProviderOptions.OpenAI, (sp, _) => sp.GetRequiredService<OpenAIResponsesClient>());
        services.AddKeyedTransient<IAegisModelClient>(AiProviderOptions.Anthropic, (sp, _) => sp.GetRequiredService<AnthropicMessagesClient>());
        if (IsAnthropicRoute(configuration))
            services.AddTransient<IModelCacheWarmer>(sp => sp.GetRequiredService<AnthropicMessagesClient>());
        services.AddTransient<Func<string, IAegisModelClient>>(sp => name => sp.GetRequiredKeyedService<IAegisModelClient>(name));
        services.AddSingleton<ProviderCreditState>();
        services.AddTransient<IAegisModelClient, RoutedModelClient>();

        services.Configure<AegisTtsOptions>(options =>
        {
            configuration.GetSection(AegisTtsOptions.SectionName).Bind(options);
            options.Enabled = ReadBool(configuration, "AEGIS_TTS_ENABLED", options.Enabled);
            options.BaseUrl = Read(configuration, "AEGIS_TTS_BASE_URL", options.BaseUrl);
            options.Profile = Read(configuration, "AEGIS_TTS_PROFILE", options.Profile);
            options.DefaultPriority = ReadInt(configuration, "AEGIS_TTS_DEFAULT_PRIORITY", options.DefaultPriority);
            options.ConnectTimeoutSeconds = ReadInt(configuration, "AEGIS_TTS_CONNECT_TIMEOUT_SECONDS", options.ConnectTimeoutSeconds);
            options.FirstAudioTimeoutSeconds = ReadInt(configuration, "AEGIS_TTS_FIRST_AUDIO_TIMEOUT_SECONDS", options.FirstAudioTimeoutSeconds);
            options.IdleStreamTimeoutSeconds = ReadInt(configuration, "AEGIS_TTS_IDLE_STREAM_TIMEOUT_SECONDS", options.IdleStreamTimeoutSeconds);
            options.ApiToken = Read(configuration, "AEGIS_TTS_API_TOKEN", options.ApiToken);
        });
        services.AddHttpClient<IAegisSpeechClient, AegisSpeechClient>((provider, client) =>
        {
            var tts = provider.GetRequiredService<IOptions<AegisTtsOptions>>().Value;
            client.BaseAddress = new Uri(tts.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        services.Configure<SttOptions>(options =>
        {
            configuration.GetSection(SttOptions.SectionName).Bind(options);
            options.Enabled = ReadBool(configuration, "AEGIS_STT_ENABLED", options.Enabled);
            options.RealtimeEnabled = ReadBool(configuration, "AEGIS_STT_REALTIME_ENABLED", options.RealtimeEnabled);
            options.PrimaryProvider = Read(configuration, "AEGIS_STT_PRIMARY_PROVIDER", options.PrimaryProvider);
            options.FallbackEnabled = ReadBool(configuration, "AEGIS_STT_FALLBACK_ENABLED", options.FallbackEnabled);
            options.FallbackProvider = Read(configuration, "AEGIS_STT_FALLBACK_PROVIDER", options.FallbackProvider);
            options.Language = Read(configuration, "AEGIS_STT_LANGUAGE", options.Language);
            options.TimeoutSeconds = ReadInt(configuration, "AEGIS_STT_TIMEOUT_SECONDS", options.TimeoutSeconds);
            options.MaxAudioBytes = ReadInt(configuration, "AEGIS_STT_MAX_AUDIO_BYTES", options.MaxAudioBytes);
            options.MaxRecordingSeconds = ReadInt(configuration, "AEGIS_STT_MAX_RECORDING_SECONDS", options.MaxRecordingSeconds);
            options.MaxKeyterms = ReadInt(configuration, "AEGIS_STT_MAX_KEYTERMS", options.MaxKeyterms);
            options.Keyterms = Read(configuration, "AEGIS_STT_KEYTERMS", options.Keyterms);
        });
        services.Configure<ElevenLabsSttOptions>(options =>
        {
            options.ApiKey = Read(configuration, "AEGIS_STT_ELEVENLABS_API_KEY", options.ApiKey);
            options.Model = Read(configuration, "AEGIS_STT_ELEVENLABS_MODEL", options.Model);
            options.BaseUrl = Read(configuration, "AEGIS_STT_ELEVENLABS_BASE_URL", options.BaseUrl);
        });
        services.Configure<OpenAiSttOptions>(options =>
        {
            // Deliberately only reads AEGIS_STT_OPENAI_API_KEY. Never use OPENAI_API_KEY here.
            options.ApiKey = Read(configuration, "AEGIS_STT_OPENAI_API_KEY", options.ApiKey);
            options.Model = Read(configuration, "AEGIS_STT_OPENAI_MODEL", options.Model);
            options.BaseUrl = Read(configuration, "AEGIS_STT_OPENAI_BASE_URL", options.BaseUrl);
        });
        services.AddSingleton<ISttKeytermProvider, SttKeytermProvider>();
        services.AddSingleton<IRealtimeTranscriptionConnector, RealtimeTranscriptionConnector>();
        services.AddScoped<ElevenLabsRealtimeTranscription>();
        services.AddHttpClient<ElevenLabsTranscriptionClient>((provider, client) =>
        {
            var stt = provider.GetRequiredService<IOptions<ElevenLabsSttOptions>>().Value;
            client.BaseAddress = new Uri(stt.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddHttpClient<OpenAiTranscriptionClient>((provider, client) =>
        {
            var stt = provider.GetRequiredService<IOptions<OpenAiSttOptions>>().Value;
            client.BaseAddress = new Uri(stt.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddScoped<ISpeechTranscriptionProvider>(provider => provider.GetRequiredService<ElevenLabsTranscriptionClient>());
        services.AddScoped<ISpeechTranscriptionProvider>(provider => provider.GetRequiredService<OpenAiTranscriptionClient>());
        services.AddScoped<ITranscriptionSettings>(provider => provider.GetRequiredService<IOptions<SttOptions>>().Value);

        services.Configure<GmailOptions>(options =>
        {
            options.ClientId = ReadAny(configuration, options.ClientId, "GOOGLE_CLIENT_ID", "Google:ClientId");
            options.ClientSecret = ReadAny(configuration, options.ClientSecret, "GOOGLE_CLIENT_SECRET", "Google:ClientSecret");
            options.RedirectUri = ReadAny(configuration, options.RedirectUri, "GOOGLE_REDIRECT_URI", "Google:RedirectUri");
            options.PublicAppUrl = ReadAny(configuration, options.PublicAppUrl, "AEGIS_PUBLIC_APP_URL", "Google:PublicAppUrl");
            options.Scopes = ReadAny(configuration, options.Scopes, "GOOGLE_OAUTH_SCOPES", "Google:OAuthScopes");
            options.SuccessRedirectPath = ReadAny(
                configuration,
                options.SuccessRedirectPath,
                "GOOGLE_OAUTH_SUCCESS_REDIRECT_PATH",
                "Google:OAuthSuccessRedirectPath");
            options.FailureRedirectPath = ReadAny(
                configuration,
                options.FailureRedirectPath,
                "GOOGLE_OAUTH_FAILURE_REDIRECT_PATH",
                "Google:OAuthFailureRedirectPath");
            options.MaxEmailsPerManualBriefing = ReadIntAny(
                configuration,
                options.MaxEmailsPerManualBriefing,
                "AEGIS_MAX_EMAILS_PER_MANUAL_BRIEFING",
                "Aegis:MaxEmailsPerManualBriefing");
            options.MaxEmailsToReadPerBriefing = ReadIntAny(
                configuration,
                options.MaxEmailsToReadPerBriefing,
                "AEGIS_MAX_EMAILS_TO_READ_PER_BRIEFING",
                "Aegis:MaxEmailsToReadPerBriefing");
            options.MaxEmailBriefingBodyChars = ReadIntAny(
                configuration,
                options.MaxEmailBriefingBodyChars,
                "AEGIS_MAX_EMAIL_BRIEFING_BODY_CHARS",
                "Aegis:MaxEmailBriefingBodyChars");
            options.MaxEmailFullBodyChars = ReadIntAny(
                configuration,
                options.MaxEmailFullBodyChars,
                "AEGIS_MAX_EMAIL_FULL_BODY_CHARS",
                "Aegis:MaxEmailFullBodyChars");
            options.EmailBriefingLookbackDays = ReadIntAny(
                configuration,
                options.EmailBriefingLookbackDays,
                "AEGIS_EMAIL_BRIEFING_LOOKBACK_DAYS",
                "Aegis:EmailBriefingLookbackDays");
        });
        services.AddSingleton<EmailTokenProtector>();
        services.AddHttpClient<IEmailConnectionService, GmailConnectionService>();
        services.AddHttpClient<IGoogleAccessTokenProvider, GoogleAccessTokenProvider>();
        services.AddHttpClient<IEmailService, GmailService>();
        services.AddHttpClient<Aegis.Application.Email.IEmailAttachmentReader, GmailService>();
        services.AddHttpClient<Aegis.Application.Sentinels.ISentinelSource, GmailService>();
        services.AddHttpClient<Aegis.Infrastructure.Sentinels.ITechnologyNewsFeedReader, Aegis.Infrastructure.Sentinels.TechnologyNewsFeedReader>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<Aegis.Infrastructure.Sentinels.ITechnologyNewsSelector, Aegis.Infrastructure.Sentinels.TechnologyNewsSelector>();
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource, Aegis.Infrastructure.Sentinels.TechnologyNewsSource>();
        services.AddScoped<Aegis.Infrastructure.Sentinels.ISentinelTaskResearcher, Aegis.Infrastructure.Sentinels.SentinelTaskResearcher>();
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource, Aegis.Infrastructure.Sentinels.TaskSource>();
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource>(provider => new Aegis.Infrastructure.Sentinels.InitiativeSource(
            provider.GetRequiredService<Aegis.Infrastructure.Sentinels.ISentinelTaskResearcher>(),
            provider.GetRequiredService<Aegis.Application.Models.IAegisModelClient>(),
            (now, ct) => Aegis.Infrastructure.Sentinels.InitiativeSource.ReadContextAsync(
                provider.GetRequiredService<Aegis.Application.Memory.IMemoryStore>(),
                provider.GetRequiredService<Aegis.Infrastructure.Persistence.AegisDbContext>(), now, ct),
            provider.GetService<Aegis.Application.Sentinels.INoticeLessons>(), provider.GetService<TimeProvider>(),
            provider.GetService<Microsoft.Extensions.Logging.ILogger<Aegis.Infrastructure.Sentinels.InitiativeSource>>(),
            provider.GetService<Aegis.Application.Memory.MemoryClaimRetriever>(),
            watch: provider.GetService<Aegis.Infrastructure.Sentinels.IInitiativeWatch>()));
        services.AddScoped<Aegis.Infrastructure.Sentinels.IInitiativeWatch, Aegis.Infrastructure.Sentinels.InitiativeWatchStore>();
        services.AddHttpClient<Aegis.Infrastructure.Sentinels.IWeatherAlertFeed, Aegis.Infrastructure.Sentinels.WeatherAlertFeedReader>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource, Aegis.Infrastructure.Sentinels.WeatherAlertSource>();
        services.AddTransient<Aegis.Infrastructure.Calendar.ICalendarSyncFeed>(provider =>
            (Aegis.Infrastructure.Calendar.ICalendarSyncFeed)provider.GetRequiredService<ICalendarService>());
        services.AddScoped<Aegis.Infrastructure.Sentinels.ICalendarActionOrigins, Aegis.Infrastructure.Sentinels.CalendarActionOrigins>();
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource, Aegis.Infrastructure.Sentinels.CalendarChangeSource>();
        services.Configure<Aegis.Infrastructure.Sentinels.GitHubOptions>(options =>
            options.Token = ReadAny(configuration, null, "AEGIS_GITHUB_TOKEN"));
        services.AddHttpClient<Aegis.Infrastructure.Sentinels.GitHubNotificationSource>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Aegis-Sentinel");
        });
        services.AddScoped<Aegis.Application.Sentinels.ISentinelSource>(sp =>
            sp.GetRequiredService<Aegis.Infrastructure.Sentinels.GitHubNotificationSource>());
        services.AddHttpClient<Aegis.Application.Tools.IPublicPageReader, Aegis.Infrastructure.Chat.PublicPageReader>(client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => Aegis.Infrastructure.Chat.ResearchFaviconNetwork.CreateHandler()).RemoveAllLoggers();
        // The same protected reader serves attach_image's downloads.
        services.AddTransient<Aegis.Application.Tools.IPublicImageReader>(sp =>
            (Aegis.Application.Tools.IPublicImageReader)sp.GetRequiredService<Aegis.Application.Tools.IPublicPageReader>());
        services.AddScoped<Aegis.Infrastructure.Sentinels.SentinelService>();
        services.AddScoped<Aegis.Application.Sentinels.ISentinelService>(sp =>
            sp.GetRequiredService<Aegis.Infrastructure.Sentinels.SentinelService>());
        services.AddScoped<Aegis.Application.Sentinels.ISentinelScheduler>(sp =>
            sp.GetRequiredService<Aegis.Infrastructure.Sentinels.SentinelService>());
        services.AddScoped<Aegis.Application.Sentinels.INoticeLessons, Aegis.Infrastructure.Sentinels.NoticeLessonStore>();
        services.AddScoped<Aegis.Infrastructure.Sentinels.ISentinelPersonalContext, Aegis.Infrastructure.Sentinels.SentinelPersonalContext>();
        services.AddScoped<Aegis.Infrastructure.Sentinels.ISentinelEvaluator, Aegis.Infrastructure.Sentinels.SentinelEvaluator>();
        services.AddHttpClient<Aegis.Infrastructure.Sentinels.ISentinelNotificationPreviewGenerator, Aegis.Infrastructure.Sentinels.SentinelNotificationPreviewGenerator>((provider, client) =>
        {
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<OpenAIOptions>>().Value.BaseUrl);
        });
        // The writer takes the shared AuxiliaryModelClient by constructor, as the preview generator does.
        services.AddHttpClient<Aegis.Infrastructure.Sentinels.ISentinelDigestWriter, Aegis.Infrastructure.Sentinels.SentinelDigestWriter>((provider, client) =>
        {
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<OpenAIOptions>>().Value.BaseUrl);
        });
        services.AddScoped<Aegis.Infrastructure.Sentinels.SentinelProcessor>();
        services.AddHostedService<Aegis.Infrastructure.Sentinels.SentinelWorker>();
        services.AddOptions<GoogleCalendarOptions>()
            .Configure(options =>
            {
                var section = configuration.GetSection(GoogleCalendarOptions.SectionName);
                options.TimedEventDefaultReminders = ReminderMinutes("AEGIS_CALENDAR_TIMED_REMINDERS",
                    section.GetSection(nameof(options.TimedEventDefaultReminders)).Get<int[]>() ?? options.TimedEventDefaultReminders);
                options.AllDayDefaultReminders = ReminderMinutes("AEGIS_CALENDAR_ALL_DAY_REMINDERS",
                    section.GetSection(nameof(options.AllDayDefaultReminders)).Get<int[]>() ?? options.AllDayDefaultReminders);
            })
            .Validate(options => GoogleCalendarOptions.ValidMinutes(options.TimedEventDefaultReminders) &&
                GoogleCalendarOptions.ValidMinutes(options.AllDayDefaultReminders),
                "Calendar reminder defaults require at most five distinct minute values between 0 and 40320.")
            .ValidateOnStart();
        services.AddHttpClient<ICalendarService, GoogleCalendarService>();

        int[] ReminderMinutes(string key, int[] fallback)
        {
            var value = configuration[key];
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            var parts = value.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Any(part => !int.TryParse(part, out _)))
                throw new OptionsValidationException(key, typeof(GoogleCalendarOptions), ["Use comma-separated integer minute values."]);
            return parts.Select(int.Parse).ToArray();
        }

        services.Configure<TitleOptions>(options =>
        {
            configuration.GetSection(TitleOptions.SectionName).Bind(options);
            options.Model = Read(configuration, "AEGIS_TITLE_MODEL", options.Model);
            options.ReasoningEffort = Read(configuration, "AEGIS_TITLE_REASONING_EFFORT", options.ReasoningEffort);
            options.TimeoutSeconds = ReadInt(
                configuration,
                "AEGIS_TITLE_TIMEOUT_SECONDS",
                options.TimeoutSeconds);
            options.MaxOutputTokens = ReadInt(
                configuration,
                "AEGIS_TITLE_MAX_OUTPUT_TOKENS",
                options.MaxOutputTokens);
        });
        services.AddHttpClient<IConversationTitleGenerator, OpenAiTitleGenerator>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<TitleOptions>>().Value;
            var openAi = provider.GetRequiredService<IOptions<OpenAIOptions>>().Value;
            client.BaseAddress = new Uri(openAi.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds + 2));
        });
        services.AddHostedService<ConversationTitleWorker>();
        // One instance serves the controller and the shutdown hook; each turn opens its own scope.
        services.AddSingleton<Aegis.Application.Turns.AnswerWorkTracker>();
        services.AddSingleton<Aegis.Application.Turns.IAnswerWork>(p => p.GetRequiredService<Aegis.Application.Turns.AnswerWorkTracker>());
        services.AddSingleton<Aegis.Application.Turns.IAnswerWorkSink, Aegis.Infrastructure.Nodes.NodeAnswerWorkSink>();
        services.AddHostedService<AnswerWorkService>();
        services.AddSingleton<DetachedChatTurns>();
        services.AddSingleton<IDetachedChatTurns>(provider => provider.GetRequiredService<DetachedChatTurns>());
        services.AddHostedService(provider => provider.GetRequiredService<DetachedChatTurns>());
        services.AddOptions<ReminderOptions>().Configure(o =>
        {
            configuration.GetSection("Reminders").Bind(o);
            o.PollSeconds = ReadInt(configuration, "AEGIS_REMINDER_POLL_SECONDS", o.PollSeconds);
        }).Validate(o => o.PollSeconds is >= 1 and <= 60, "Reminder polling must be between 1 and 60 seconds.").ValidateOnStart();
        var semantic = new MemorySemanticOptions();
        configuration.GetSection("MemorySemantic").Bind(semantic);
        semantic.Enabled = ReadBool(configuration, "AEGIS_MEMORY_SEMANTIC_ENABLED", semantic.Enabled);
        semantic.EmbeddingModel = Read(configuration, "AEGIS_MEMORY_EMBEDDING_MODEL", semantic.EmbeddingModel);
        semantic.EmbeddingDimensions = ReadInt(configuration, "AEGIS_MEMORY_EMBEDDING_DIMENSIONS", semantic.EmbeddingDimensions);
        semantic.EmbeddingBaseUrl = Read(configuration, "AEGIS_MEMORY_EMBEDDING_BASE_URL", semantic.EmbeddingBaseUrl);
        semantic.EmbeddingApiKey = ReadAny(configuration, semantic.EmbeddingApiKey, "AEGIS_MEMORY_EMBEDDING_API_KEY", "OPENAI_API_KEY");
        semantic.QdrantBaseUrl = Read(configuration, "AEGIS_MEMORY_QDRANT_URL", semantic.QdrantBaseUrl);
        semantic.CollectionName = Read(configuration, "AEGIS_MEMORY_QDRANT_COLLECTION", semantic.CollectionName);
        semantic.WorkerPollSeconds = ReadInt(configuration, "AEGIS_MEMORY_PROJECTION_POLL_SECONDS", semantic.WorkerPollSeconds);
        if (double.TryParse(configuration["AEGIS_MEMORY_SEMANTIC_SCORE_THRESHOLD"], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var threshold)) semantic.SearchScoreThreshold = threshold;
        if (semantic.EmbeddingDimensions is < 1 or > 3072 || semantic.WorkerPollSeconds is < 1 or > 60 ||
            semantic.SearchScoreThreshold is < 0 or > 1 || !double.IsFinite(semantic.SearchScoreThreshold) ||
            !System.Text.RegularExpressions.Regex.IsMatch(semantic.CollectionName, "^[A-Za-z0-9_-]{1,100}$"))
            throw new InvalidOperationException("Invalid MemorySemantic configuration.");
        services.AddSingleton(semantic);
        services.AddSingleton<MemoryEmbeddingCache>();
        services.AddHttpClient<IMemoryEmbeddingClient, OpenAiMemoryEmbeddingClient>(client =>
        {
            client.BaseAddress = new Uri(semantic.EmbeddingBaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(30);
        }).RemoveAllLoggers();
        services.AddHttpClient<IMemoryVectorStore, QdrantMemoryVectorStore>(client =>
        {
            client.BaseAddress = new Uri(semantic.QdrantBaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(20);
        }).RemoveAllLoggers();
        services.AddScoped<IMemoryStore, MemoryStore>();
        services.AddScoped<Aegis.Application.Chat.IConversationSearch, Aegis.Infrastructure.Chat.ConversationSearch>();
        services.AddScoped<MemoryClaimStore>();
        services.AddScoped<IMemoryClaimStore>(sp => sp.GetRequiredService<MemoryClaimStore>());
        services.AddScoped<IMemoryActivityStore, MemoryActivityStore>();
        var automatic = new MemoryAutomaticOptions();
        configuration.GetSection("MemoryAutomatic").Bind(automatic);
        automatic.Enabled = ReadBool(configuration, "AEGIS_MEMORY_AUTOMATIC_WRITES_ENABLED", automatic.Enabled);
        automatic.ClaimsEnabled = ReadBool(configuration, "AEGIS_MEMORY_CLAIMS_ENABLED", automatic.ClaimsEnabled);
        // Without a configured name, the owner is the entity the existing graph already treats as the owner.
        automatic.OwnerName = Read(configuration, "AEGIS_OWNER_NAME", MemoryHybridRetriever.PersonalHubName);
        automatic.Model = Read(configuration, "AEGIS_MEMORY_EXTRACTION_MODEL", automatic.Model);
        automatic.ReasoningEffort = Read(configuration, "AEGIS_MEMORY_EXTRACTION_REASONING_EFFORT", automatic.ReasoningEffort);
        automatic.BaseUrl = Read(configuration, "AEGIS_MEMORY_EXTRACTION_BASE_URL", automatic.BaseUrl);
        automatic.ApiKey = ReadAny(configuration, automatic.ApiKey, "AEGIS_MEMORY_EXTRACTION_API_KEY", "OPENAI_API_KEY");
        automatic.TimeoutSeconds = ReadInt(configuration, "AEGIS_MEMORY_EXTRACTION_TIMEOUT_SECONDS", automatic.TimeoutSeconds);
        automatic.MaxOutputTokens = ReadInt(configuration, "AEGIS_MEMORY_EXTRACTION_MAX_OUTPUT_TOKENS", automatic.MaxOutputTokens);
        automatic.PollSeconds = ReadInt(configuration, "AEGIS_MEMORY_EXTRACTION_POLL_SECONDS", automatic.PollSeconds);
        if (automatic.TimeoutSeconds is < 1 or > 90 || automatic.MaxOutputTokens is < 100 or > 8000 ||
            automatic.PollSeconds is < 1 or > 60 || automatic.ReasoningEffort is not ("none" or "low" or "medium" or "high"))
            throw new InvalidOperationException("Invalid MemoryAutomatic configuration.");
        if (automatic.ClaimsEnabled)
        {
            // Installed settings date from the limit of eight claims.
            automatic.TimeoutSeconds = Math.Max(automatic.TimeoutSeconds, MemoryAutomaticOptions.ClaimTimeoutSeconds);
            automatic.MaxOutputTokens = Math.Max(automatic.MaxOutputTokens, MemoryAutomaticOptions.ClaimOutputTokens);
        }
        services.AddSingleton(automatic);
        if (automatic.ClaimsEnabled)
        {
            services.AddScoped<IAegisTool, MemoryForgetEntityTool>();
            services.AddScoped<IAegisTool, MemoryRestrictEntityTool>();
        }
        services.AddHttpClient<IMemoryExtractionClient, OpenAiMemoryExtractionClient>(client =>
        {
            client.BaseAddress = new Uri(automatic.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(automatic.TimeoutSeconds + 5);
        }).RemoveAllLoggers();
        services.AddHttpClient<IMemoryClaimExtractionClient, OpenAiMemoryClaimExtractionClient>(client =>
        {
            client.BaseAddress = new Uri(automatic.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(automatic.TimeoutSeconds + 5);
        }).RemoveAllLoggers();
        services.AddScoped<IMemoryExtractionJobStore, MemoryExtractionJobStore>();
        services.AddHostedService<MemoryExtractionWorker>();
        var autoContext = new MemoryAutoContextOptions();
        configuration.GetSection("MemoryAutoContext").Bind(autoContext);
        autoContext.Enabled = ReadBool(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_ENABLED", autoContext.Enabled);
        if (double.TryParse(configuration["AEGIS_MEMORY_AUTO_CONTEXT_SCORE_THRESHOLD"], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var autoThreshold)) autoContext.ScoreThreshold = autoThreshold;
        autoContext.MemoryLimit = ReadInt(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_MEMORY_LIMIT", autoContext.MemoryLimit);
        autoContext.GraphPathLimit = ReadInt(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_GRAPH_PATH_LIMIT", autoContext.GraphPathLimit);
        autoContext.GraphDepth = ReadInt(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_GRAPH_DEPTH", autoContext.GraphDepth);
        autoContext.MaxChars = ReadInt(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_MAX_CHARS", autoContext.MaxChars);
        autoContext.TimeoutMs = ReadInt(configuration, "AEGIS_MEMORY_AUTO_CONTEXT_TIMEOUT_MS", autoContext.TimeoutMs);
        if (!double.IsFinite(autoContext.ScoreThreshold) || autoContext.ScoreThreshold is < 0 or > 1 ||
            autoContext.MemoryLimit is < 1 or > 30 || autoContext.GraphPathLimit is < 1 or > 50 ||
            autoContext.GraphDepth is < 1 or > 3 || autoContext.MaxChars is < 200 or > 10000 ||
            autoContext.TimeoutMs is < 100 or > 10000)
            throw new InvalidOperationException("Invalid MemoryAutoContext configuration.");
        services.AddSingleton(autoContext);
        var reconcile = new MemoryReconcileOptions();
        reconcile.IntervalMinutes = ReadInt(configuration, "AEGIS_MEMORY_RECONCILE_INTERVAL_MINUTES", reconcile.IntervalMinutes);
        if (reconcile.IntervalMinutes is < 0 or > 1440) throw new InvalidOperationException("Invalid Memory reconcile interval.");
        services.AddSingleton(reconcile);
        services.AddScoped<IMemorySemanticProjectionStore, MemorySemanticProjectionStore>();
        services.AddScoped<MemorySemanticProjectionProcessor>();
        services.AddHostedService<MemorySemanticProjectionWorker>();
        var graph = new MemoryGraphOptions();
        configuration.GetSection("MemoryGraph").Bind(graph);
        graph.Enabled = ReadBool(configuration, "AEGIS_MEMORY_GRAPH_ENABLED", graph.Enabled);
        graph.Neo4jUri = Read(configuration, "AEGIS_MEMORY_NEO4J_URI", graph.Neo4jUri);
        graph.Neo4jUsername = Read(configuration, "AEGIS_MEMORY_NEO4J_USERNAME", graph.Neo4jUsername);
        graph.Neo4jPassword = ReadAny(configuration, graph.Neo4jPassword, "AEGIS_MEMORY_NEO4J_PASSWORD", "NEO4J_PASSWORD");
        graph.Neo4jDatabase = Read(configuration, "AEGIS_MEMORY_NEO4J_DATABASE", graph.Neo4jDatabase);
        graph.WorkerPollSeconds = ReadInt(configuration, "AEGIS_MEMORY_GRAPH_PROJECTION_POLL_SECONDS", graph.WorkerPollSeconds);
        graph.MaxTraversalDepth = ReadInt(configuration, "AEGIS_MEMORY_GRAPH_MAX_DEPTH", graph.MaxTraversalDepth);
        graph.MaxTraversalResults = ReadInt(configuration, "AEGIS_MEMORY_GRAPH_MAX_RESULTS", graph.MaxTraversalResults);
        if (graph.WorkerPollSeconds is < 1 or > 60 || graph.MaxTraversalDepth is < 1 or > 3 ||
            graph.MaxTraversalResults is < 1 or > 50 || !Uri.TryCreate(graph.Neo4jUri, UriKind.Absolute, out var neo4jUri) ||
            neo4jUri.Scheme is not ("bolt" or "neo4j" or "bolt+s" or "neo4j+s") ||
            string.IsNullOrWhiteSpace(graph.Neo4jDatabase) || string.IsNullOrWhiteSpace(graph.Neo4jUsername))
            throw new InvalidOperationException("Invalid MemoryGraph configuration.");
        services.AddSingleton(graph);
        services.AddSingleton<IDriver>(_ => GraphDatabase.Driver(graph.Neo4jUri,
            AuthTokens.Basic(graph.Neo4jUsername, graph.Neo4jPassword)));
        services.AddSingleton<IMemoryGraphStore, Neo4jMemoryGraphStore>();
        services.AddScoped<IMemoryGraphProjectionStore, MemoryGraphProjectionStore>();
        services.AddScoped<MemoryGraphProjectionProcessor>();
        services.AddScoped<MemoryGraphRebuild>();
        services.AddHostedService<MemoryGraphProjectionWorker>();
        services.AddScoped<ReminderStore>();
        services.AddSingleton<NodeWidgetCalendar>();
        services.AddScoped<NodeWidgetFeed>();
        services.AddScoped<ReminderSeriesStore>();
        services.AddScoped<Aegis.Infrastructure.Trips.TripStore>();
        services.AddScoped<ITripStore>(p => p.GetRequiredService<Aegis.Infrastructure.Trips.TripStore>());
        services.AddScoped<IReminderSeriesStore, ReminderSeriesStore>();
        services.AddScoped<IReminderActionStore, ReminderActionStore>();
        services.AddScoped<IReminderActionTokens, ReminderActionTokens>();
        services.AddScoped<ReminderWithdrawalReconciler>();
        services.AddScoped<Aegis.Infrastructure.Places.ReminderPlaceWaits>();
        services.AddScoped<Aegis.Application.Places.IPlaceService, Aegis.Infrastructure.Places.PlaceService>();
        services.Configure<Aegis.Infrastructure.Places.PlaceMapOptions>(configuration.GetSection("PlaceMaps"));
        services.AddScoped<Aegis.Infrastructure.Places.PlaceMaps>();
        services.AddHttpClient("place-geocoder", client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddOptions<Aegis.Application.Places.LocationContextOptions>()
            .Bind(configuration.GetSection("LocationContext")).Validate(o => o.IsValid(), "Invalid location context thresholds.").ValidateOnStart();
        services.AddScoped<IReminderStore>(p => p.GetRequiredService<ReminderStore>());
        services.AddScoped<ReminderProcessor>();
        services.AddSingleton<ReminderDeliveryContext>();
        services.AddScoped<SpokenReminderClaims>();
        services.AddScoped<ILegacyReminderInteractionTokens, LegacyReminderInteractionTokens>();
        services.AddScoped<Aegis.Application.Chat.IConversationProactivity, Aegis.Infrastructure.Proactivity.ConversationProactivity>();
        services.AddScoped<Aegis.Infrastructure.Proactivity.ProactiveNotificationProcessor>();
        services.AddHostedService<Aegis.Infrastructure.Proactivity.ProactiveNotificationWorker>();
        services.AddScoped<Aegis.Infrastructure.Proactivity.ReminderInterventionStore>();
        services.AddScoped<Aegis.Infrastructure.Proactivity.IProactiveMessageGenerator, Aegis.Infrastructure.Proactivity.ProactiveMessageGenerator>();
        services.AddHostedService<Aegis.Infrastructure.Proactivity.ReminderInterventionWorker>();
        services.AddHostedService<ReminderWorker>();
        // The direct voice reply was measured on Claude only, so it exists on the Anthropic route only: other routes
        // keep the in-request decision and the segmented contract. AEGIS_VOICE_DIRECT_REPLY=false switches it off.
        if (IsAnthropicRoute(configuration) && ReadBool(configuration, "AEGIS_VOICE_DIRECT_REPLY", true))
        {
            services.AddScoped<IVoiceDirectionGate, VoiceDirectionGate>();
            services.AddHttpClient<IVoiceDirectionSecondOpinion, VoiceDirectionSecondOpinion>((provider, client) =>
            {
                client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<OpenAIOptions>>().Value.BaseUrl);
            });
            // Warms the Anthropic cache when the wake word is granted. AEGIS_VOICE_PREWARM=false switches it off.
            if (ReadBool(configuration, "AEGIS_VOICE_PREWARM", true))
            {
                services.AddScoped<Aegis.Application.Voice.VoiceTurnWarmer>();
                services.AddSingleton<Aegis.Application.Voice.VoiceWarmTrigger>();
            }
        }

        return services;
    }

    private static bool IsAnthropicRoute(IConfiguration configuration) =>
        Read(configuration, "AEGIS_AI_PROVIDER", AiProviderOptions.OpenAI).ToLowerInvariant() == AiProviderOptions.Anthropic;

    private static string Read(IConfiguration configuration, string key, string? fallback)
    {
        var value = configuration[key];
        return string.IsNullOrWhiteSpace(value)
            ? fallback ?? string.Empty
            : value.Trim();
    }

    private static bool ReadBool(IConfiguration configuration, string key, bool fallback)
    {
        return bool.TryParse(configuration[key], out var value)
            ? value
            : fallback;
    }

    private static int ReadInt(IConfiguration configuration, string key, int fallback)
    {
        return int.TryParse(configuration[key], out var value)
            ? value
            : fallback;
    }

    private static string ReadAny(IConfiguration configuration, string? fallback, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = configuration[key];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return fallback ?? string.Empty;
    }

    private static int ReadIntAny(IConfiguration configuration, int fallback, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (int.TryParse(configuration[key], out var value))
            {
                return value;
            }
        }

        return fallback;
    }
}
