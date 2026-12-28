using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LearnFast.Agent.Runners;
using LearnFast.App.State;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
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
using LearnFast.Infrastructure.LocalModels;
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
public sealed partial class DesktopAppRuntime : IDisposable
{
    /// <summary>桌面宿主先锁定这个目录，再读取配置指针，避免另一实例同时切换工作区。</summary>
    public static string DefaultConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LearnFast");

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
        bool? useFakeAi = null,
        ITutorWebSearch? webSearch = null)
    {
        ConfigDirectory = configDirectory ?? DefaultConfigDirectory;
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
        GitHistory = historyService ?? DefaultHistoryServiceFactory();
        HistoryReader = GitHistory as ICourseHistoryReader ?? new FileSnapshotCourseHistoryService();
        Grading = new GradingEngine();
        Validator = new CourseValidator(Grading, formulaCheck: OperatingSystem.IsAndroid() ? null : UI.Components.FormulaView.CanRender,
            mermaidCheck: source => BuiltinWatercolorObjects.TryRenderMermaidOrFallback(source).Ok);
        Fsrs = new Fsrs6Scheduler();
        Mastery = new BetaMasteryCalculator();
        DailyPlan = new DailyPlanScheduler(Mastery);

        Settings = LoadJsonSync(Path.Combine(ConfigDirectory, "app_settings.json"), ContractsJsonContext.Default.AppSettingsPayload)
            ?? new AppSettingsPayload();
        Ingest = new FileSystemIngestService(CourseRepository, ingestWorker, ocr: () =>
        {
            var settings = Settings;
            return (settings.OcrMode, OcrEngineProfile.Resolve(settings.OcrEngine));
        });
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
            ?? DefaultLlm;
        TutorModel = LoadEncryptedSync(Path.Combine(ConfigDirectory, "tutor_model", "config.enc"),
            ContractsJsonContext.Default.TutorModelSelection) ?? new();

        Dictation = new DictationController(audioProbe ?? DesktopAudio.CreateProbe(), () => AsrConfig, DataDirectory);
        VadService = new SileroVadService(() => DetectedLocalVadModelPath);
        SpeechRecognizer = new HybridSpeechRecognizer(() => AsrConfig, _sharedHttpClient, DataDirectory, EffectiveFileAsr, VadService);

        MemoryStore = new FileSystemMemoryStoreRepository(DataDirectory);
        TutorConversations = new FileSystemTutorConversationRepository(CourseRepository);
        _embeddingClient = new HybridEmbeddingClient(httpClient: _sharedHttpClient);
        _rerankService = new RerankService(BuildEffectiveRerankConfig, _sharedHttpClient);
        RetrievalService = new HybridRetrievalService(
            CourseRepository,
            _embeddingClient,
            BuildEffectiveEmbeddingOptions,
            _rerankService);
        LibrarySearch = new LibrarySearchService(CourseRepository, RetrievalService);
        var tutorRoleRunner = new TutorRoleRunner(CreateTutorChatClient, Grading);
        CourseEdits = new CourseEditService(CourseRepository, Grading, GitHistory,
            () => UseLocalEditRules ? null : CreatePrimaryChatClient(), Validator, RecheckExerciseAsync);
        TutorService = new TutorService(
            CourseRepository,
            RetrievalService,
            MemoryStore,
            TutorConversations,
            tutorRoleRunner,
            Grading,
            BuildTutorCapabilities,
            GitHistory, edits: CourseEdits);
        LocalSpeech = new LocalSpeechWorker(() => EnhancersConfig.Tts.LocalModelDir, DataDirectory);
        Tts = new TtsService(() => EnhancersConfig.Tts, DataDirectory, LocalSpeech, _sharedHttpClient);
        AudioTranscriber = new AudioIngestTranscriber(SpeechRecognizer, CourseRepository);
        Materials = new MaterialBatchReader(Ingest, AudioTranscriber);
        TextMaterials = new TextMaterialReader(CourseRepository);
        WebMaterials = new WebMaterialReader(TextMaterials, _sharedHttpClient);
        Enhancers = new EnhancerClients(() => EnhancersConfig, _sharedHttpClient);
        Exports = new ExportFileStore(CourseRepository, ConfigDirectory);
        LearningData = new LearningDataStore(DataDirectory, ConfigDirectory, Exports);
        LocalModels = new LocalModelInstaller(DataDirectory, _sharedHttpClient);
        WebSearch = webSearch ?? new CrossrefWebSearch(_sharedHttpClient);
        Lfpack = new LfpackArchiveService(CourseRepository, RetrievalService, Exports, Validator);
        OcrCorrection = new OcrCorrectionService(() => UseFakeAi
            ? new FakeChatClient([FakeChatTurn.Text("[]")]) : CreatePrimaryChatClient());
        Annotations = new AnnotationRecognizer(Ingest, Enhancers, (context, kind) => UseFakeAi
            ? context.CreateOfflineClient(kind) : CreatePrimaryChatClient());
        DictationProofreader = new DictationProofreader(() => UseFakeAi
            ? new FakeChatClient([FakeChatTurn.Text("[]")]) : CreatePrimaryChatClient());
        OpenEndedGrader = new OpenEndedGradingService(() => UseFakeAi
            ? new FakeChatClient([FakeChatTurn.Text("""{"score":0.5,"feedback":"Fake AI · 50%"}""")])
            : CreatePrimaryChatClient());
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
    /// <summary>预览界面与计划生成器共享同一选择，避免把离线的结构化修改描述成自然语言改写。</summary>
    public bool UseLocalEditRules => UseFakeAi || !HasTextModel;
    /// <summary>文本模型操作在离线演示中使用脚本客户端，日常使用需配置主模型。</summary>
    public bool HasTextModel => UseFakeAi || !string.IsNullOrWhiteSpace(LlmConfig.ApiKey);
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
    public LibrarySearchService LibrarySearch { get; }
    public TutorService TutorService { get; }
    public CourseEditService CourseEdits { get; }
    public LocalSpeechWorker LocalSpeech { get; }
    /// <summary>文件转写和麦克风口述各自授权，绝不沿用另一个入口的凭据或启用状态。</summary>
    private AsrConfigPayload EffectiveFileAsr()
    {
        var card = EnhancersConfig.OnlineAsr;
        var config = new AsrConfigPayload { Language = AsrConfig.Language, OfflineModelDir = AsrConfig.OfflineModelDir };
        if (!card.Enabled) return config;
        return config with { ProviderType = "online", Endpoint = card.Endpoint, Model = card.Model,
            ApiKey = card.ApiKey, OnlineConsent = EnhancerClients.IsCardReady(card) };
    }

    public TtsService Tts { get; }
    public AudioIngestTranscriber AudioTranscriber { get; }
    public MaterialBatchReader Materials { get; }
    public TextMaterialReader TextMaterials { get; }
    public WebMaterialReader WebMaterials { get; }
    public EnhancerClients Enhancers { get; }
    public ExportFileStore Exports { get; }
    public LearningDataStore LearningData { get; }
    public LocalModelInstaller LocalModels { get; }
    public ITutorWebSearch WebSearch { get; }
    public LfpackArchiveService Lfpack { get; }
    public OcrCorrectionService OcrCorrection { get; }
    public AnnotationRecognizer Annotations { get; }
    public DictationProofreader DictationProofreader { get; }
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

    public CapabilityProfile BuildCapabilitySnapshot() => BuildCapabilities(LlmConfig);

    public CapabilityProfile BuildTutorCapabilities() => BuildCapabilities(EffectiveTutorModel);

    /// <summary>供页图和封面操作使用的视觉能力。两个开关取自同一次已保存的配置，不访问模型目录。</summary>
    /// <remarks>页面构建在界面线程上，不能因校对文字探测本地语音或检索文件。生成任务仍须获取完整快照。</remarks>
    public CapabilityProfile BuildVisualCapabilities()
    {
        var cards = EnhancersConfig;
        return new()
        {
            VisionAvailable = EnhancerClients.IsCardReady(cards.Vision),
            ImageGenerationAvailable = EnhancerClients.IsCardReady(cards.ImageGeneration)
        };
    }

    private CapabilityProfile BuildCapabilities(LlmProviderConfigPayload config) => BuildVisualCapabilities() with
    {
        SupportsTools = UseFakeAi || config.SupportsTools,
        SupportsStructuredOutput = config.SupportsStructuredOutput,
        SupportsReasoningEffort = config.SupportsReasoningEffort,
        ContextWindowTokens = config.ContextWindowTokens,
        EmbeddingAvailable = IsEmbeddingActive,
        RerankAvailable = IsRerankActive,
        LocalOcrAvailable = true, // 桌面发行包随附文字模型，按需在读取进程中加载。
        LocalAsrAvailable = SherpaOnnxRuntimeProbe.Probe(AsrConfig, DataDirectory).IsReady,
        OnlineAsrAvailable = EffectiveFileAsr() is { ProviderType: "online", OnlineConsent: true },
        LocalTtsAvailable = EnhancersConfig.Tts.Enabled && string.Equals(EnhancersConfig.Tts.ProviderType, "local", StringComparison.OrdinalIgnoreCase) && LocalSpeech.IsReady,
        OnlineTtsAvailable = EnhancerClients.IsCardReady(EnhancersConfig.Tts) && string.Equals(EnhancersConfig.Tts.ProviderType, "online", StringComparison.OrdinalIgnoreCase)
    };

    public string PreviewLlmRequestUri() => LlmEndpoint.Preview(LlmConfig.Endpoint, LlmConfig.Protocol, LlmConfig.Model) ?? "";

    /// <summary>持久化跨课程的每日时间预算，保留现有模型与审批配置。</summary>
    public Task SaveBudgetAsync(int minutes) =>
        SaveSettingsAsync(Settings with { DailyStudyBudgetMinutes = Math.Max(5, minutes) });

    /// <summary>模式只影响之后的导入，不能在用户校正后变更既有页图的坐标系。</summary>
    public Task SaveOcrModeAsync(string mode) => SaveSettingsAsync(Settings with { OcrMode = mode });

    /// <summary>模型切换影响后续导入与明确发起的区域重识别，不改动已经确认的文字。</summary>
    public Task SaveOcrEngineAsync(OcrEngineProfile engine) =>
        SaveSettingsAsync(Settings with { OcrEngine = OcrEngineProfile.Resolve(engine) });

    private async Task SaveSettingsAsync(AppSettingsPayload settings)
    {
        Settings = settings;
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
        await SaveProviderAsync("llm", config, ContractsJsonContext.Default.LlmProviderConfigPayload, saved => LlmConfig = saved, cancellationToken).ConfigureAwait(false);
    }

    private readonly SemaphoreSlim _enhancerChanges = new(1, 1);

    /// <summary>基于最近成功落盘的配置更新单张卡片，同时点击多个开关不会丢掉先前的变更。</summary>
    public async Task UpdateEnhancerAsync(string id, Func<EnhancerProviderCardPayload, EnhancerProviderCardPayload> update,
        CancellationToken cancellationToken = default)
    {
        await _enhancerChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = EnhancersConfig;
            await SaveEnhancersConfigAsync(current.WithCard(id, update(current.Card(id))), cancellationToken).ConfigureAwait(false);
        }
        finally { _enhancerChanges.Release(); }
    }

    public Task SaveAsrConfigAsync(AsrConfigPayload config, CancellationToken cancellationToken = default) =>
        SaveProviderAsync("asr", config, ContractsJsonContext.Default.AsrConfigPayload, saved => AsrConfig = saved, cancellationToken);

    public Task SaveEnhancersConfigAsync(EnhancersConfigPayload config, CancellationToken cancellationToken = default) =>
        SaveProviderAsync("enhancers", config, ContractsJsonContext.Default.EnhancersConfigPayload, saved => EnhancersConfig = saved, cancellationToken);

    public async Task SaveEmbeddingConfigAsync(EmbeddingConfigPayload config, CancellationToken cancellationToken = default)
    {
        await SaveProviderAsync("embedding", config, ContractsJsonContext.Default.EmbeddingConfigPayload, saved =>
        {
            EmbeddingConfig = saved;
            if (saved.ProviderType != "local") _embeddingClient.ReleaseSession();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveRerankConfigAsync(RerankConfigPayload config, CancellationToken cancellationToken = default)
    {
        await SaveProviderAsync("rerank", config, ContractsJsonContext.Default.RerankConfigPayload, saved =>
        {
            RerankConfig = saved;
            if (saved.Mode != "local") _rerankService.ReleaseSession();
        }, cancellationToken).ConfigureAwait(false);
    }

    private readonly SemaphoreSlim _providerWrites = new(1, 1);

    // 先落盘再切换运行时配置。密钥环拒绝或磁盘写入失败时，查询仍使用上次保存的服务和授权。
    private async Task SaveProviderAsync<T>(string name, T config, JsonTypeInfo<T> type, Action<T> apply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(config);
        await _providerWrites.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(config, type);
            try { await _encryptedStore.SaveEncryptedAsync(Path.Combine(ConfigDirectory, name, "config.enc"), bytes, ct).ConfigureAwait(false); }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            apply(config);
        }
        finally { _providerWrites.Release(); }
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
    public async Task<int> IndexSourcesAsync(CourseManifestPayload manifest, CancellationToken cancellationToken = default)
    {
        var sources = new List<LearnFast.Contracts.Ingest.SourceManifestPayload>();
        foreach (var id in CourseRepository.ListSourceIds(manifest.Id))
        {
            if (await CourseRepository.LoadSourceAsync(manifest.Id, id, cancellationToken) is { } source) sources.Add(source);
        }
        // 所有原件都已移除时也要提交空索引，不能继续返回先前的资料片段。
        return await RetrievalService.RebuildCourseIndexAsync(manifest.Id, sources, cancellationToken: cancellationToken);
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

    private EmbeddingRequestOptions BuildEffectiveEmbeddingOptions() => BuildEffectiveEmbeddingOptions(EmbeddingConfig);

    private EmbeddingRequestOptions BuildEffectiveEmbeddingOptions(EmbeddingConfigPayload cfg)
    {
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

    private RerankConfigPayload BuildEffectiveRerankConfig() => BuildEffectiveRerankConfig(RerankConfig);

    private RerankConfigPayload BuildEffectiveRerankConfig(RerankConfigPayload cfg)
    {
        if (!string.Equals(cfg.Mode, "local", StringComparison.OrdinalIgnoreCase))
        {
            return cfg;
        }

        var resolvedDir = LocalModelLocator.ResolveRerankerModelDir(cfg.LocalModelDir, DataDirectory);
        return string.Equals(resolvedDir, cfg.LocalModelDir, StringComparison.Ordinal)
            ? cfg
            : cfg with { LocalModelDir = resolvedDir };
    }

    /// <summary>按启动配置创建运行实例。角色间模型配置变化时停止后续请求，模拟模型也走真实检索、审批和校验。</summary>
    public CookOrchestrator CreateCookOrchestrator(IReadOnlyList<LearnFast.Contracts.Ingest.SourceManifestPayload> sources,
        LlmProviderConfigPayload? initialModel = null)
    {
        var snapshot = initialModel ?? LlmConfig;
        int.TryParse(Environment.GetEnvironmentVariable("LEARNFAST_FAKE_DELAY_MS"), out var delay);
        IChatClient CreateClient() => UseFakeAi
            ? new ScriptedCookFakeChatClient(TimeSpan.FromMilliseconds(Math.Clamp(delay, 0, 10000)))
            : new StandardChatCompletionClient(() => LlmConfig, _llmRuntimeMemory, _llmPacer, _sharedHttpClient, snapshot);
        return new CookOrchestrator(CourseRepository, RetrievalService, new CookPipelineRoleRunner(CreateClient, Validator),
            Grading, GitHistory, EventBus, Validator, Ingest);
    }

    private async Task<ExercisePayload?> RecheckExerciseAsync(string courseId, ExercisePayload exercise, CancellationToken ct)
    {
        if (!HasTextModel) throw new InvalidOperationException("请先配置文本模型。");
        var config = LlmConfig;
        var runId = $"review-{Guid.NewGuid():N}";
        var ledger = await BudgetLedger.OpenAsync(CourseRepository, config, courseId, runId,
            CourseWorkspace.LocalDate(DateTimeOffset.UtcNow), ct: ct).ConfigureAwait(false);
        var manifest = await CourseRepository.LoadManifestAsync(courseId, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("课程已移除。");
        var sources = new List<SourceManifestPayload>();
        // 只供裁判核对该题引用的资料。盲审会话拿不到资料、原答案或解析。
        foreach (var id in exercise.Refs.Select(key => manifest.Citations.GetValueOrDefault(key)?.SourceId)
            .OfType<string>().Distinct(StringComparer.Ordinal))
            if (await CourseRepository.LoadSourceAsync(courseId, id, ct).ConfigureAwait(false) is { } source)
                sources.Add(source);
        var runner = CreateCookOrchestrator(sources, config);
        return await runner.RecheckAsync(new()
        {
            CourseId = courseId, RunId = runId, Sources = sources, CapabilitiesProvider = BuildCapabilitySnapshot,
            MaxOutputTokens = config.MaxOutputTokens, Budget = ledger
        }, exercise, ct).ConfigureAwait(false);
    }

    private IChatClient CreatePrimaryChatClient() =>
        new StandardChatCompletionClient(() => LlmConfig, _llmRuntimeMemory, _llmPacer, _sharedHttpClient);

    private IChatClient CreateTutorChatClient() =>
        UseFakeAi
            ? new ScriptedTutorFakeChatClient(supportsTools: true)
            : new StandardChatCompletionClient(() => EffectiveTutorModel, _llmRuntimeMemory, _llmPacer, _sharedHttpClient);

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
