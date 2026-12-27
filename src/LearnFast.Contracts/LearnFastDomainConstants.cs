namespace LearnFast.Contracts;

/// <summary>
/// 跨层共用的领域常量，统一定义内容块、题型、状态、结束原因与来源枚举。
/// </summary>
/// <remarks>
/// 所有持久化与跨阶段判定均应引用本类型中的稳定标识，避免根据界面显示文本或中文标签推断语义。
/// </remarks>
public static class LearnFastDomainConstants
{
    public const int CurrentCourseSchemaVersion = 1;
    public const int CurrentConfigSchemaVersion = 1;
    public const int CurrentMemorySchemaVersion = 1;

    /// <summary>界面支持的默认区域语言标识（BCP-47，中日韩英与跟随系统）。</summary>
    public static class UiLocales
    {
        public const string System = "system";
        public const string ZhHans = "zh-Hans";
        public const string Ja = "ja";
        public const string Ko = "ko";
        public const string En = "en";
    }

    /// <summary>课程包来源标记，用于区分本地生成与外部导入。</summary>
    public static class CourseOrigins
    {
        public const string Local = "local";
        public const string External = "external";
    }

    /// <summary>资料与外部内容的信任级别，用于驱动回合级权限提升。</summary>
    public static class TrustLevels
    {
        public const string TrustedLocal = "trusted_local";
        public const string ExternalUntrusted = "external_untrusted";
        public const string Other = "other";
    }

    /// <summary>轻量学习记忆的三层分类。</summary>
    public static class MemoryLayers
    {
        public const string Preference = "preference";
        public const string CourseNote = "course_note";
        public const string ShortTermFocus = "short_term_focus";
    }

    /// <summary>记忆挑选原因代码（预览与实际对话共用，仅展示稳定原因码）。</summary>
    public static class MemoryReasonCodes
    {
        public const string GlobalPreference = "global_preference";
        public const string CourseMatch = "course_match";
        public const string TopicMatch = "topic_match";
        public const string ActiveFocus = "active_focus";
        public const string Expired = "expired";
        public const string SensitivityBlocked = "sensitivity_blocked";
        public const string OtherCourse = "other_course";
        public const string BudgetTrimmed = "budget_trimmed";
        public const string UntrustedTurnDeferred = "untrusted_turn_deferred";
    }

    /// <summary>导师审批卡片操作类型。</summary>
    public static class TutorApprovalKinds
    {
        public const string SaveExercise = "save_exercise";
        public const string WriteMemory = "write_memory";
        public const string UpdateGoal = "update_goal";
        public const string BulkClearMemory = "bulk_clear_memory";
    }

    /// <summary>审批状态。</summary>
    public static class ApprovalStatuses
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
        public const string Expired = "expired";
    }

    /// <summary>导师会话模式。</summary>
    public static class TutorSessionModes
    {
        public const string Main = "main";
        public const string SideQuestion = "side_question";
    }

    /// <summary>增量改课单条操作类型。</summary>
    public static class CourseEditOperations
    {
        public const string AddExercise = "add_exercise";
        public const string AddCard = "add_card";
        public const string UpdateLesson = "update_lesson";
        public const string UpdateExercise = "update_exercise";
        public const string DeleteExercise = "delete_exercise";
        public const string UpdateManifest = "update_manifest";
    }

    /// <summary>增量改课计划生命周期状态。</summary>
    public static class CourseEditPlanStatuses
    {
        public const string AwaitingApproval = "awaiting_approval";
        public const string Applying = "applying";
        public const string Completed = "completed";
        public const string Partial = "partial";
        public const string Abandoned = "abandoned";
        public const string Undone = "undone";
    }

    /// <summary>增量改课撤销事务状态（支持崩溃恢复）。</summary>
    public static class UndoTransactionStatuses
    {
        public const string InProgress = "in_progress";
        public const string Completed = "completed";
        public const string CompletedWithConflicts = "completed_with_conflicts";
    }

    /// <summary>主题生命周期状态。</summary>
    public static class TopicStatuses
    {
        public const string Empty = "empty";
        public const string Draft = "draft";
        public const string Ready = "ready";
        public const string NeedsReview = "needs_review";
    }

    /// <summary>资料来源种类。</summary>
    public static class SourceKinds
    {
        public const string Pdf = "pdf";
        public const string Image = "image";
        public const string Pptx = "pptx";
        public const string Docx = "docx";
        public const string Audio = "audio";
        public const string Subtitle = "subtitle";
        public const string TopicSeed = "topic_seed";
        public const string Flashcards = "flashcards";
        public const string LmsFile = "lms_file";
    }

    /// <summary>三期 M3.1 支持的只读学习平台。</summary>
    public static class LmsPlatforms
    {
        public const string Moodle = "moodle";
        public const string Canvas = "canvas";
    }

    /// <summary>三期 M3.1 纯逻辑危险动作分类结论。</summary>
    public static class LmsActionVerdicts
    {
        public const string AllowRead = "allow_read";
        public const string BlockMutating = "block_mutating";
        public const string BlockAntiBotOrAuth = "block_anti_bot_or_auth";
        public const string BlockUnsafeUrl = "block_unsafe_url";
    }

    /// <summary>资料读取与确认状态。</summary>
    public static class SourcePageStatuses
    {
        public const string PendingCheck = "pending_check";
        public const string Confirmed = "confirmed";
        public const string Excluded = "excluded";
        public const string PendingOcr = "pending_ocr";
        public const string Failed = "failed";
    }

    /// <summary>本地判分五态结论。</summary>
    public static class GradingOutcomes
    {
        public const string Correct = "correct";
        public const string Incorrect = "incorrect";
        public const string Partial = "partial";
        public const string FormatError = "format_error";
        public const string WrongForm = "wrong_form";
    }

    /// <summary>做熟运行或单角色任务的结束原因（前四项不属于异常）。</summary>
    public static class RunEndReasons
    {
        public const string Completed = "completed";
        public const string MaxIterations = "max_iterations";
        public const string Timeout = "timeout";
        public const string Cancelled = "cancelled";
        public const string RateLimited = "rate_limited";
        public const string Failed = "failed";
    }

    /// <summary>模型单价来源分类。</summary>
    public static class PriceSources
    {
        public const string User = "user";
        public const string ProviderCatalog = "provider_catalog";
        public const string BuiltinTable = "builtin_table";
        public const string Unknown = "unknown";
    }

    /// <summary>素材来源分层：默认内置与封闭绘图原语，库外回退 SVG，增强接入位图。</summary>
    public static class AssetSourceKinds
    {
        public const string Builtin = "builtin";
        public const string Primitives = "primitives";
        public const string Svg = "svg";
        public const string Image = "image";
    }

    /// <summary>进程内事件总线频道名称。</summary>
    public static class EventChannels
    {
        public const string CookStarted = "cook:started";
        public const string CookStage = "cook:stage";
        public const string CookProgress = "cook:progress";
        public const string CookApprovalRequired = "cook:approval_required";
        public const string CookPaused = "cook:paused";
        public const string CookResumed = "cook:resumed";
        public const string CookCancelled = "cook:cancelled";
        public const string CookFailed = "cook:failed";
        public const string CookCompleted = "cook:completed";
        public const string IngestProgress = "ingest:progress";
        public const string IndexProgress = "index:progress";

        public static string CookAgent(string runKey) => $"cook:agent:{runKey}";
    }

    /// <summary>一期内容块类型。</summary>
    public static class BlockTypes
    {
        public const string Heading = "heading";
        public const string Text = "text";
        public const string Formula = "formula";
        public const string Diagram = "diagram";
        public const string FunctionPlot = "function_plot";
        public const string Callout = "callout";
        public const string Ask = "ask";
        public const string Film = "film";

        /// <summary>导入时原样保留更新版本的未知块，只有当前能解释的块进入教学内容校验。</summary>
        public static bool IsKnown(string type) => type is Heading or Text or Formula or Diagram or FunctionPlot or Callout or Ask or Film;
    }

    /// <summary>一期与二期练习题型。</summary>
    public static class ExerciseTypes
    {
        public const string SingleChoice = "single_choice";
        public const string MultiChoice = "multi_choice";
        public const string TrueFalse = "true_false";
        public const string ShortAnswer = "short_answer";
        public const string Numeric = "numeric";
        public const string Expression = "expression";
        public const string Ordering = "ordering";
        public const string Matching = "matching";
        public const string DiagramLabeling = "diagram_labeling";
        public const string CurvePrediction = "curve_prediction";
        public const string OpenEnded = "open_ended";
    }

    /// <summary>水彩动画动作词。</summary>
    public static class FilmActions
    {
        public const string Rise = "rise";
        public const string Fall = "fall";
        public const string Grow = "grow";
        public const string Spin = "spin";
        public const string Glow = "glow";
        public const string Flow = "flow";
        public const string Still = "still";
    }
}
