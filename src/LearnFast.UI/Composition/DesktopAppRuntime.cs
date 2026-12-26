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
        IPlatformMediaCaptureService? mediaCapture = null)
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

        UseFakeAi = string.Equals(Environment.GetEnvironmentVariable("LEARNFAST_FAKE_AI"), "1", StringComparison.Ordinal);

        EventBus = new InProcessEventBus(uiDispatcher);
        CourseRepository = new FileSystemCourseRepository(DataDirectory);
        GitHistory = historyService ?? DefaultHistoryServiceFactory();
        HistoryReader = GitHistory as ICourseHistoryReader ?? new FileSnapshotCourseHistoryService();
        Grading = new GradingEngine();
        Validator = new CourseValidator(Grading);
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

        // 启动时恢复已加密保存的文本模型、语音识别与增强模型配置，避免重启丢失 API 密钥与开关状态。
        AsrConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "asr", "config.enc"), ContractsJsonContext.Default.AsrConfigPayload)
            ?? new AsrConfigPayload();
        EnhancersConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "enhancers", "config.enc"), ContractsJsonContext.Default.EnhancersConfigPayload)
            ?? new EnhancersConfigPayload();
        LlmConfig = LoadEncryptedSync(Path.Combine(ConfigDirectory, "llm", "config.enc"), ContractsJsonContext.Default.LlmProviderConfigPayload)
            ?? new LlmProviderConfigPayload
            {
                ProviderKey = "deepseek",
                Protocol = "chat_completions",
                Endpoint = "https://api.deepseek.com",
                Model = "deepseek-chat"
            };

        Dictation = new DictationController(audioProbe ?? new WindowsAudioCaptureProbe(), () => AsrConfig);
        SpeechRecognizer = new HybridSpeechRecognizer(() => AsrConfig, _sharedHttpClient);

        MemoryStore = new FileSystemMemoryStoreRepository(DataDirectory);
        TutorConversations = new FileSystemTutorConversationRepository(CourseRepository);
        _embeddingClient = new HybridEmbeddingClient(httpClient: _sharedHttpClient);
        _rerankService = new RerankService(new RerankConfigPayload { Mode = "disabled" }, _sharedHttpClient);
        RetrievalService = new HybridRetrievalService(
            CourseRepository,
            _embeddingClient,
            new EmbeddingRequestOptions { ProviderType = "disabled" },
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
        Tts = new TtsService(() => EnhancersConfig.Tts, DataDirectory, httpClient: _sharedHttpClient);
        AudioTranscriber = new AudioIngestTranscriber(SpeechRecognizer, CourseRepository);
        Enhancers = new EnhancerClients(() => EnhancersConfig, _sharedHttpClient);
        Lfpack = new LfpackArchiveService(CourseRepository, RetrievalService);
        OpenEndedGrader = new OpenEndedGradingService(CreateTutorChatClient);
        LmsSync = new LmsReadOnlySyncService(CourseRepository);
        FileDialogs = fileDialogs ?? DefaultFileDialogFactory();
        MediaCapture = mediaCapture ?? new LearnFast.App.Platform.UnsupportedMediaCaptureService();
        Lifecycle = new AppLifecycleCoordinator(CourseRepository, uiDispatcher);
        Lifecycle.RegisterLowMemoryCacheCleaner(BuiltinWatercolorObjects.ClearCaches);
        Lifecycle.RegisterLowMemoryCacheCleaner(LearnFast.App.UI.Illustrations.WatercolorIllustrations.ClearCaches);
    }

    public IPlatformFileDialogService FileDialogs { get; }
    public IPlatformMediaCaptureService MediaCapture { get; }
    public AppLifecycleCoordinator Lifecycle { get; }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public bool UseFakeAi { get; }
    public InProcessEventBus EventBus { get; }
    public FileSystemCourseRepository CourseRepository { get; }
    public ICourseGitService GitHistory { get; }
    public ICourseHistoryReader HistoryReader { get; }
    public GradingEngine Grading { get; }
    public CourseValidator Validator { get; }
    public Fsrs6Scheduler Fsrs { get; }
    public BetaMasteryCalculator Mastery { get; }
    public DailyPlanScheduler DailyPlan { get; }
    public DictationController Dictation { get; }
    public HybridSpeechRecognizer SpeechRecognizer { get; }
    public FileSystemMemoryStoreRepository MemoryStore { get; }
    public FileSystemTutorConversationRepository TutorConversations { get; }
    public HybridRetrievalService RetrievalService { get; }
    public TutorService TutorService { get; }
    public CourseEditService CourseEdits { get; }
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
    public LlmProviderConfigPayload LlmConfig { get; private set; }

    public CapabilityProfile BuildCapabilitySnapshot() => new()
    {
        SupportsTools = UseFakeAi || LlmConfig.SupportsTools,
        SupportsStructuredOutput = LlmConfig.SupportsStructuredOutput,
        SupportsReasoningEffort = LlmConfig.SupportsReasoningEffort,
        ContextWindowTokens = LlmConfig.ContextWindowTokens,
        LocalAsrAvailable = SherpaOnnxRuntimeProbe.Probe(AsrConfig.LocalModelDir).IsReady,
        OnlineAsrAvailable = string.Equals(AsrConfig.ProviderType, "online", StringComparison.OrdinalIgnoreCase) && AsrConfig.OnlineConsent,
        VisionAvailable = EnhancerClients.IsCardReady(EnhancersConfig.Vision),
        ImageGenerationAvailable = EnhancerClients.IsCardReady(EnhancersConfig.ImageGeneration),
        LocalTtsAvailable = EnhancersConfig.Tts.Enabled && string.Equals(EnhancersConfig.Tts.ProviderType, "local", StringComparison.OrdinalIgnoreCase),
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

    public async Task<CourseManifestPayload> EnsureOrRestoreSampleCourseAsync(CancellationToken cancellationToken = default)
    {
        await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(CourseRepository, cancellationToken).ConfigureAwait(false);
        var manifest = await CourseRepository.LoadManifestAsync(BuiltinSampleCourseFactory.SampleCourseId, cancellationToken).ConfigureAwait(false);
        return manifest ?? throw new InvalidOperationException("内置示例课写入后读取失败。");
    }

    public void Dispose()
    {
        SpeechRecognizer.Dispose();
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
