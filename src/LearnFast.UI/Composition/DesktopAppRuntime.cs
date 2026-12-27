using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LearnFast.Agent.Runners;
using LearnFast.App.State;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Editing;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Grading;
using LearnFast.Infrastructure.History;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Lms;
using LearnFast.Infrastructure.Packaging;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Speech;
using LearnFast.Infrastructure.Tutor;
using Microsoft.Extensions.AI;

namespace LearnFast.App.Composition;

/// <summary>
/// 应用组合根：集中管理配置目录、数据目录、加密存储、共享 SSRF 安全 <see cref="HttpClient"/>、仓储、事件总线、口述控制器与示例课程初始化。
/// </summary>
public sealed class DesktopAppRuntime : IDisposable
{
    /// <summary>默认文件选择对话框工厂（桌面头工程经模块初始化器注册 Win32 实现，Android 端注入 SAF 实现）。</summary>
    public static Func<IPlatformFileDialogService> DefaultFileDialogFactory { get; set; } =
        static () => new LearnFast.App.Platform.UnsupportedFileDialogService();

    /// <summary>默认课程版本历史工厂（桌面头工程注册 Git 实现，Android/iOS 自动使用纯托管快照历史）。</summary>
    public static Func<ICourseGitService> DefaultHistoryServiceFactory { get; set; } =
        static () => new FileSnapshotCourseHistoryService();

    /// <summary>默认主密钥提供器工厂（非 Windows 平台可由头工程注入 Android Keystore / macOS Keychain 实现）。</summary>
    public static Func<string, IMasterKeyProvider>? DefaultMasterKeyProviderFactory { get; set; }

    private readonly IMasterKeyProvider _masterKeyProvider;
    private readonly bool _ownsMasterKeyProvider;
    private readonly EncryptedConfigStore _encryptedStore;
    private readonly HttpClient _sharedHttpClient;
    private readonly HybridEmbeddingClient _embeddingClient;
    private readonly RerankService _rerankService;
    private readonly ProviderRuntimeMemory _llmRuntimeMemory = new();
    private readonly ProviderRequestPacer _llmPacer = new();

    public DesktopAppRuntime(
        string? configDirectory = null,
        string? dataDirectory = null,
        IMasterKeyProvider? masterKeyProvider = null,
        IAudioCaptureProbe? audioProbe = null,
        Action<Action>? uiDispatcher = null,
        IPlatformFileDialogService? fileDialogs = null,
        ICourseGitService? historyService = null,
        IPlatformMediaCaptureService? mediaCapture = null,
        IIngestJobRunner? ingestWorker = null,
        bool? useFakeAi = null)
    {
        ConfigDirectory = configDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LearnFast");
        var defaultDataDir = dataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LearnFast");

        Directory.CreateDirectory(ConfigDirectory);
        DataDirectory = ResolveDataDirectory(ConfigDirectory, defaultDataDir);
        Directory.CreateDirectory(DataDirectory);

        if (masterKeyProvider is not null)
        {
            _masterKeyProvider = masterKeyProvider;
            _ownsMasterKeyProvider = false;
        }
        else if (DefaultMasterKeyProviderFactory is not null)
        {
            _masterKeyProvider = DefaultMasterKeyProviderFactory(ConfigDirectory);
            _ownsMasterKeyProvider = true;
        }
        else if (OperatingSystem.IsWindows())
        {
            _masterKeyProvider = new WindowsDpapiMasterKeyProvider(Path.Combine(ConfigDirectory, "master.dpapi"));
            _ownsMasterKeyProvider = true;
        }
        else
        {
            _masterKeyProvider = new InMemoryMasterKeyProvider();
            _ownsMasterKeyProvider = true;
        }

        _encryptedStore = new EncryptedConfigStore(_masterKeyProvider);
        // 全局复用单个 SSRF 防护 HttpClient（禁自动重定向 + 连接池生命周期 + DNS 解析 IP 校验），杜绝每轮对话泄漏套接字。
        _sharedHttpClient = SafeHttpClientFactory.CreatePublicHttpsClient();

        UseFakeAi = useFakeAi ?? string.Equals(Environment.GetEnvironmentVariable("LEARNFAST_FAKE_AI"), "1", StringComparison.Ordinal);

        EventBus = new InProcessEventBus(uiDispatcher);
        CourseRepository = new FileSystemCourseRepository(DataDirectory);
        if (ingestWorker is null) ingestWorker = _inProcessWorker = new InProcessIngestJobRunner();
        Ingest = new FileSystemIngestService(CourseRepository, ingestWorker);
        GitHistory = historyService ?? DefaultHistoryServiceFactory();
        HistoryReader = GitHistory as ICourseHistoryReader ?? new FileSnapshotCourseHistoryService();
        Grading = new GradingEngine();
        Validator = new CourseValidator(Grading, formulaCheck: OperatingSystem.IsAndroid() ? null : UI.Components.FormulaView.CanRender);
        Fsrs = new Fsrs6Scheduler();
        Mastery = new BetaMasteryCalculator();
        DailyPlan = new DailyPlanScheduler(Mastery);

        Settings = LoadJsonSync(Path.Combine(ConfigDirectory, "app_settings.json"), ContractsJsonContext.Default.AppSettingsPayload)
            ?? new AppSettingsPayload();
        Theme = LoadJsonSync(Path.Combine(ConfigDirectory, "ui-theme.json"), ContractsJsonContext.Default.UiThemePayload)
            ?? new UiThemePayload();
        if (!string.Equals(Theme.Language, LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System, StringComparison.OrdinalIgnoreCase))
        {
            LearnFast.App.UI.Localization.AppStrings.SetCulture(Theme.Language);
        }

        Onboarding = LoadJsonSync(Path.Combine(ConfigDirectory, "onboarding.json"), ContractsJsonContext.Default.OnboardingStatePayload)
            ?? new OnboardingStatePayload();

        // 启动时恢复已加密保存的文本模型、语音识别、增强模型与检索（嵌入/重排）配置，避免重启丢失 API 密钥与开关状态。
        AsrConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "asr", "config.enc"), ContractsJsonContext.Default.AsrConfigPayload)
            ?? new AsrConfigPayload();
        EnhancersConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "enhancers", "config.enc"), ContractsJsonContext.Default.EnhancersConfigPayload)
            ?? new EnhancersConfigPayload();
        EmbeddingConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "embedding", "config.enc"), ContractsJsonContext.Default.EmbeddingConfigPayload)
            ?? new EmbeddingConfigPayload();
        RerankConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "rerank", "config.enc"), ContractsJsonContext.Default.RerankConfigPayload)
            ?? LoadEncryptedSync(Path.Combine(ConfigDirectory, "rerank.enc"), ContractsJsonContext.Default.RerankConfigPayload)
            ?? new RerankConfigPayload();
        LlmConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "llm", "config.enc"), ContractsJsonContext.Default.LlmProviderConfigPayload)
            ?? new LlmProviderConfigPayload
            {
                ProviderKey = "deepseek",
                Protocol = "chat_completions",
                Endpoint = "https://api.deepseek.com",
                Model = "deepseek-chat"
            };

        Dictation = new DictationController(audioProbe ?? DesktopAudio.CreateProbe(), EffectiveAsr);
        SpeechRecognizer = new HybridSpeechRecognizer(EffectiveAsr, _sharedHttpClient, DataDirectory, EffectiveFileAsr);
        VadService = new SileroVadService(() => DetectedLocalVadModelPath);

        MemoryStore = new FileSystemMemoryStoreRepository(DataDirectory);
        TutorConversations = new FileSystemTutorConversationRepository(CourseRepository);
        _embeddingClient = new HybridEmbeddingClient(httpClient: _sharedHttpClient);
        _rerankService = new RerankService(BuildEffectiveRerankConfig, _sharedHttpClient);
        RetrievalService = new HybridRetrievalService(
            CourseRepository,
            _embeddingClient,
            BuildEffectiveEmbeddingOptions,
            _rerankService);
        var tutorRoleRunner = new TutorRoleRunner(CreateTutorChatClient, Grading);
        TutorService = new TutorService(
            CourseRepository,
            RetrievalService,
            MemoryStore,
            TutorConversations,
            tutorRoleRunner,
            Grading,
            BuildCapabilitySnapshot,
            GitHistory);
        CourseEdits = new CourseEditService(CourseRepository, Grading, GitHistory);
        LocalSpeech = new LocalSpeechWorker(() => EnhancersConfig.Tts.LocalModelDir, DataDirectory);
        Tts = new TtsService(() => EnhancersConfig.Tts, DataDirectory, LocalSpeech, _sharedHttpClient);
        AudioTranscriber = new AudioIngestTranscriber(SpeechRecognizer, CourseRepository);
        Enhancers = new EnhancerClients(() => EnhancersConfig, _sharedHttpClient);
        Lfpack = new LfpackArchiveService(CourseRepository, RetrievalService);
        OpenEndedGrader = new OpenEndedGradingService(() => UseFakeAi
            ? new FakeChatClient([FakeChatTurn.Text("""{"score":0.5,"feedback":"Fake AI · 50%"}""")])
            : CreateTutorChatClient());
        LmsSync = new LmsReadOnlySyncService(CourseRepository);
        FileDialogs = fileDialogs ?? DefaultFileDialogFactory();
        MediaCapture = mediaCapture ?? new LearnFast.App.Platform.UnsupportedMediaCaptureService();
        Lifecycle = new AppLifecycleCoordinator(CourseRepository, uiDispatcher);
        Lifecycle.RegisterLowMemoryCacheCleaner(BuiltinWatercolorObjects.ClearCaches);
        Lifecycle.RegisterLowMemoryCacheCleaner(LearnFast.App.UI.Illustrations.WatercolorIllustrations.ClearCaches);
        Lifecycle.RegisterLowMemoryCacheCleaner(LearnFast.App.UI.Illustrations.WatercolorAtmosphereBackdrop.ClearCaches);
        Lifecycle.RegisterLowMemoryCacheCleaner(_embeddingClient.ReleaseSession);
        Lifecycle.RegisterLowMemoryCacheCleaner(_rerankService.ReleaseSession);
        Lifecycle.RegisterLowMemoryCacheCleaner(VadService.ReleaseSession);
    }

    public IPlatformFileDialogService FileDialogs { get; }
    public IPlatformMediaCaptureService MediaCapture { get; }
    public AppLifecycleCoordinator Lifecycle { get; }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public bool UseFakeAi { get; }
    public InProcessEventBus EventBus { get; }
    public FileSystemCourseRepository CourseRepository { get; }
    private readonly InProcessIngestJobRunner? _inProcessWorker;
    public FileSystemIngestService Ingest { get; }
    public ICourseGitService GitHistory { get; }
    public ICourseHistoryReader HistoryReader { get; }
    public GradingEngine Grading { get; }
    public CourseValidator Validator { get; }
    public Fsrs6Scheduler Fsrs { get; }
    public BetaMasteryCalculator Mastery { get; }
    public DailyPlanScheduler DailyPlan { get; }
    public DictationController Dictation { get; }
    public HybridSpeechRecognizer SpeechRecognizer { get; }
    public SileroVadService VadService { get; }
    public FileSystemMemoryStoreRepository MemoryStore { get; }
    public FileSystemTutorConversationRepository TutorConversations { get; }
    public HybridRetrievalService RetrievalService { get; }
    public TutorService TutorService { get; }
    public CourseEditService CourseEdits { get; }
    public LocalSpeechWorker LocalSpeech { get; }
    private AsrConfigPayload EffectiveAsr() => AsrConfig with
    {
        LocalModelDir = LocalModelLocator.ResolveStreamingModelDir(AsrConfig.LocalModelDir, DataDirectory)
    };
    /// <summary>文件转写按用户单独授权切换。在线卡不改变 F9 本地麦克风的路由。</summary>
    private AsrConfigPayload EffectiveFileAsr()
    {
        var card = EnhancersConfig.OnlineAsr;
        if (!card.Enabled) return EffectiveAsr();
        return AsrConfig with { ProviderType = "online", Endpoint = card.Endpoint, Model = card.Model,
            ApiKey = card.ApiKey, OnlineConsent = EnhancerClients.IsCardReady(card) };
    }

    public TtsService Tts { get; }
    public AudioIngestTranscriber AudioTranscriber { get; }
    public EnhancerClients Enhancers { get; }
    public LfpackArchiveService Lfpack { get; }
    public OpenEndedGradingService OpenEndedGrader { get; }
    public LmsReadOnlySyncService LmsSync { get; }

    public AppSettingsPayload Settings { get; private set; }
    public UiThemePayload Theme { get; private set; }
    public OnboardingStatePayload Onboarding { get; private set; }
    public AsrConfigPayload AsrConfig { get; private set; }
    public EnhancersConfigPayload EnhancersConfig { get; private set; }
    public EmbeddingConfigPayload EmbeddingConfig { get; private set; }
    public RerankConfigPayload RerankConfig { get; private set; }
    public LlmProviderConfigPayload LlmConfig { get; private set; }

    public string? DetectedLocalEmbeddingModelDir =>
        LocalModelLocator.ResolveEmbeddingModelDir(EmbeddingConfig.LocalModelDir, DataDirectory);

    public string? DetectedLocalRerankModelDir =>
        LocalModelLocator.ResolveRerankerModelDir(RerankConfig.LocalModelDir, DataDirectory);

    public string? DetectedLocalVadModelPath =>
        LocalModelLocator.ResolveSileroVadModelPath(null, DataDirectory);

    public bool IsEmbeddingActive => _embeddingClient.IsAvailable(BuildEffectiveEmbeddingOptions());
    public bool IsRerankActive => _rerankService.IsAvailable;

    public CapabilityProfile BuildCapabilitySnapshot() => new()
    {
        SupportsTools = UseFakeAi || LlmConfig.SupportsTools,
        SupportsStructuredOutput = LlmConfig.SupportsStructuredOutput,
        SupportsReasoningEffort = LlmConfig.SupportsReasoningEffort,
        ContextWindowTokens = LlmConfig.ContextWindowTokens,
        EmbeddingAvailable = IsEmbeddingActive,
        RerankAvailable = IsRerankActive,
        LocalAsrAvailable = SherpaOnnxRuntimeProbe.Probe(EffectiveAsr().LocalModelDir).IsReady,
        OnlineAsrAvailable = EffectiveFileAsr() is { ProviderType: "online", OnlineConsent: true },
        VisionAvailable = EnhancerClients.IsCardReady(EnhancersConfig.Vision),
        ImageGenerationAvailable = EnhancerClients.IsCardReady(EnhancersConfig.ImageGeneration),
        LocalTtsAvailable = LocalSpeech.IsReady && EnhancersConfig.Tts.Enabled && string.Equals(EnhancersConfig.Tts.ProviderType, "local", StringComparison.OrdinalIgnoreCase),
        OnlineTtsAvailable = EnhancerClients.IsCardReady(EnhancersConfig.Tts) && string.Equals(EnhancersConfig.Tts.ProviderType, "online", StringComparison.OrdinalIgnoreCase)
    };

    public string PreviewLlmRequestUri()
    {
        try
        {
            var protocol = StandardChatCompletionClient.ParseProtocol(LlmConfig.Protocol);
            return LlmEndpoint.BuildUri(LlmConfig.Endpoint, protocol, LlmConfig.Model).ToString();
        }
        catch (Exception ex)
        {
            return $"Invalid endpoint: {ex.Message}";
        }
    }

    /// <summary>持久化跨课程的每日时间预算，保留现有模型与审批配置。</summary>
    public async Task SaveBudgetAsync(int minutes)
    {
        Settings = Settings with { DailyStudyBudgetMinutes = Math.Max(5, minutes) };
        await AtomicJsonStore.WriteAsync(Path.Combine(ConfigDirectory, "app_settings.json"), Settings,
            ContractsJsonContext.Default.AppSettingsPayload, LearnFast.Contracts.LearnFastDomainConstants.CurrentConfigSchemaVersion,
            Settings.SchemaVersion).ConfigureAwait(false);
    }

    public async Task SaveThemeAsync(UiThemePayload theme, CancellationToken cancellationToken = default)
    {
        Theme = theme;
        await AtomicJsonStore.WriteAsync(
            Path.Combine(ConfigDirectory, "ui-theme.json"),
            theme,
            ContractsJsonContext.Default.UiThemePayload,
            LearnFast.Contracts.LearnFastDomainConstants.CurrentConfigSchemaVersion,
            theme.SchemaVersion,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveOnboardingAsync(OnboardingStatePayload onboarding, CancellationToken cancellationToken = default)
    {
        Onboarding = onboarding;
        await AtomicJsonStore.WriteAsync(
            Path.Combine(ConfigDirectory, "onboarding.json"),
            onboarding,
            ContractsJsonContext.Default.OnboardingStatePayload,
            LearnFast.Contracts.LearnFastDomainConstants.CurrentConfigSchemaVersion,
            onboarding.SchemaVersion,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveLlmConfigAsync(LlmProviderConfigPayload config, CancellationToken cancellationToken = default)
    {
        LlmConfig = config;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, ContractsJsonContext.Default.LlmProviderConfigPayload);
        await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, "llm", "config.enc"), bytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsrConfigAsync(AsrConfigPayload config, CancellationToken cancellationToken = default)
    {
        AsrConfig = config;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, ContractsJsonContext.Default.AsrConfigPayload);
        await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, "asr", "config.enc"), bytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveEnhancersConfigAsync(EnhancersConfigPayload config, CancellationToken cancellationToken = default)
    {
        EnhancersConfig = config;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, ContractsJsonContext.Default.EnhancersConfigPayload);
        await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, "enhancers", "config.enc"), bytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveEmbeddingConfigAsync(EmbeddingConfigPayload config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        EmbeddingConfig = config;
        if (string.Equals(config.ProviderType, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            _embeddingClient.ReleaseSession();
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, ContractsJsonContext.Default.EmbeddingConfigPayload);
        await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, "embedding", "config.enc"), bytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveRerankConfigAsync(RerankConfigPayload config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        RerankConfig = config;
        if (string.Equals(config.Mode, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            _rerankService.ReleaseSession();
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, ContractsJsonContext.Default.RerankConfigPayload);
        await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, "rerank", "config.enc"), bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>打开时优先复用本地副本，保留用户对示例课的增量修改。</summary>
    public async Task<CourseManifestPayload> OpenSampleCourseAsync(CancellationToken cancellationToken = default)
    {
        var manifest = await CourseRepository.LoadManifestAsync(BuiltinSampleCourseFactory.SampleCourseId, cancellationToken)
            ?? await EnsureOrRestoreSampleCourseAsync(cancellationToken);
        if (!Onboarding.SampleCourseCopied)
            await SaveOnboardingAsync(Onboarding with { SampleCourseCopied = true }, cancellationToken);
        return manifest;
    }

    /// <summary>索引包内可用的原始资料。仅分享课程内容的包可以没有原始文件。</summary>
    public async Task IndexSourcesAsync(CourseManifestPayload manifest, CancellationToken cancellationToken = default)
    {
        var sources = new List<LearnFast.Contracts.Ingest.SourceManifestPayload>();
        foreach (var id in manifest.Citations.Values.Select(c => c.SourceId).Distinct(StringComparer.Ordinal))
        {
            if (await CourseRepository.LoadSourceAsync(manifest.Id, id, cancellationToken) is { } source) sources.Add(source);
        }
        if (sources.Count > 0) await RetrievalService.RebuildCourseIndexAsync(manifest.Id, sources, cancellationToken: cancellationToken);
    }

    public async Task<CourseManifestPayload> EnsureOrRestoreSampleCourseAsync(CancellationToken cancellationToken = default)
    {
        await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(CourseRepository, cancellationToken).ConfigureAwait(false);
        var manifest = await CourseRepository.LoadManifestAsync(BuiltinSampleCourseFactory.SampleCourseId, cancellationToken).ConfigureAwait(false);
        if (manifest is null) throw new InvalidOperationException("内置示例课写入后读取失败。");
        await IndexSourcesAsync(manifest, cancellationToken);
        return manifest;
    }

    public void Dispose()
    {
        _inProcessWorker?.Dispose();
        SpeechRecognizer.Dispose();
        VadService.Dispose();
        Tts.Dispose();
        Enhancers.Dispose();
        _embeddingClient.Dispose();
        _rerankService.Dispose();
        _sharedHttpClient.Dispose();
        if (_ownsMasterKeyProvider && _masterKeyProvider is IDisposable disposableKeyProvider)
        {
            disposableKeyProvider.Dispose();
        }
    }

    private EmbeddingRequestOptions BuildEffectiveEmbeddingOptions()
    {
        var cfg = EmbeddingConfig;
        var resolvedDir = string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase)
            ? LocalModelLocator.ResolveEmbeddingModelDir(cfg.LocalModelDir, DataDirectory)
            : cfg.LocalModelDir;
        return new EmbeddingRequestOptions
        {
            ProviderType = cfg.ProviderType,
            ProviderKey = cfg.ProviderKey,
            Endpoint = cfg.Endpoint,
            ApiKey = cfg.ApiKey,
            Model = cfg.Model,
            Dimensions = cfg.Dimensions,
            LocalModelDir = resolvedDir,
            MaxSequenceLength = cfg.MaxSequenceLength,
            Normalize = cfg.Normalize,
            QueryPrefix = cfg.QueryPrefix,
            OnlineConsent = cfg.OnlineConsent
        };
    }

    private RerankConfigPayload BuildEffectiveRerankConfig()
    {
        var cfg = RerankConfig;
        if (!string.Equals(cfg.Mode, "local", StringComparison.OrdinalIgnoreCase))
        {
            return cfg;
        }

        var resolvedDir = LocalModelLocator.ResolveRerankerModelDir(cfg.LocalModelDir, DataDirectory);
        return string.Equals(resolvedDir, cfg.LocalModelDir, StringComparison.Ordinal)
            ? cfg
            : cfg with { LocalModelDir = resolvedDir };
    }

    /// <summary>按当前配置创建运行实例。模拟模型也走相同的检索工具、审批和宿主校验。</summary>
    public CookOrchestrator CreateCookOrchestrator(IReadOnlyList<LearnFast.Contracts.Ingest.SourceManifestPayload> sources)
    {
        var first = sources.SelectMany(s => s.Pages.Select(p => (Source: s, Page: p)))
            .First(row => row.Page.Status == LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses.Confirmed);
        int.TryParse(Environment.GetEnvironmentVariable("LEARNFAST_FAKE_DELAY_MS"), out var delay);
        IChatClient CreateClient() => UseFakeAi
            ? new ScriptedCookFakeChatClient($"cit_{first.Source.SourceId}_p{first.Page.PageNumber}",
                first.Source.SourceId, first.Page.Text, TimeSpan.FromMilliseconds(Math.Clamp(delay, 0, 10000)))
            : new StandardChatCompletionClient(() => LlmConfig, _llmRuntimeMemory, _llmPacer, _sharedHttpClient);
        return new CookOrchestrator(CourseRepository, RetrievalService, new CookPipelineRoleRunner(CreateClient, Validator),
            Grading, GitHistory, EventBus, Validator);
    }

    /// <summary>用户主动检测时才发送工具探测请求。失败时保留上次可用配置。</summary>
    public async Task<bool> ConfigureModelAsync(LlmProviderConfigPayload config, bool probe, CancellationToken cancellationToken = default)
    {
        _ = LlmEndpoint.BuildUri(config.Endpoint, StandardChatCompletionClient.ParseProtocol(config.Protocol), config.Model);
        var supportsTools = config.SupportsTools;
        if (probe && !UseFakeAi)
        {
            using var client = new StandardChatCompletionClient(() => config, _llmRuntimeMemory, _llmPacer, _sharedHttpClient);
            supportsTools = await client.ProbeToolSupportAsync(cancellationToken);
        }
        await SaveLlmConfigAsync(config with { SupportsTools = supportsTools }, cancellationToken);
        return UseFakeAi || supportsTools;
    }

    private IChatClient CreateTutorChatClient() =>
        UseFakeAi
            ? new ScriptedTutorFakeChatClient(supportsTools: true)
            : new StandardChatCompletionClient(() => LlmConfig, _llmRuntimeMemory, _llmPacer, _sharedHttpClient);

    private static string ResolveDataDirectory(string configDir, string fallback)
    {
        var pointerPath = Path.Combine(configDir, "config.json");
        var pointer = LoadJsonSync(pointerPath, ContractsJsonContext.Default.DataDirPointerPayload);
        return !string.IsNullOrWhiteSpace(pointer?.DataDirectory) ? pointer.DataDirectory : fallback;
    }

    private static T? LoadJsonSync<T>(string path, JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return AtomicJsonStore.ReadAsync(path, typeInfo).GetAwaiter().GetResult().Value;
        }
        catch (SchemaVersionMismatchException)
        {
            throw;
        }
        catch
        {
            return default;
        }
    }

    private T? LoadEncryptedSync<T>(string path, JsonTypeInfo<T> typeInfo)
    {
        try
        {
            var bytes = _encryptedStore.LoadDecryptedAsync(path).GetAwaiter().GetResult();
            return bytes is { Length: > 0 } ? JsonSerializer.Deserialize(bytes, typeInfo) : default;
        }
        catch (SchemaVersionMismatchException)
        {
            throw;
        }
        catch
        {
            return default;
        }
    }
}
