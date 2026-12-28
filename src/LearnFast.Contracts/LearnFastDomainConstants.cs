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

    /// <summary>本地 OCR 模式。照片展平会改变几何形状，只有用户显式选择该模式才执行。</summary>
    public static class OcrModes
    {
        public const string Fast = "fast";
        public const string Document = "document";
        public const string Photo = "photo";
    }

    /// <summary>课程生成任务清单和大纲规划协议使用的规模标识。</summary>
    public static class CourseScales
    {
        public const string Compact = "compact";
        public const string Standard = "standard";
        public const string Deep = "deep";
    }

    /// <summary>有分歧的题目留在题库中等待裁决，不能被练习或考试抽中。</summary>
    public static class ExerciseReviewStatuses
    {
        public const string Verified = "verified";
        public const string Corrected = "corrected";
        public const string Disputed = "disputed";
        public const string RubricValidated = "rubric_validated";
    }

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

    /// <summary>试卷的持久化状态。交卷后只可查看，评分中的开放题仍可继续评阅。</summary>
    public static class ExamStatuses
    {
        public const string InProgress = "in_progress";
        public const string Grading = "grading";
        public const string Submitted = "submitted";
        public const string Abandoned = "abandoned";
        public static bool CanResume(string status) => status is InProgress or Grading;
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
        public const string Text = "text";
        public const string Web = "web";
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

    /// <summary>课程生成阶段。按当前波次的最高优先级工作推进，主题并行时可以从装配回到写作。</summary>
    public static class CookStages
    {
        public const string Plan = "plan";
        public const string Write = "write";
        public const string Review = "review";
        public const string Assemble = "assemble";
        public const string FinalizeCourse = "finalize";
        public const string Completed = "completed";
    }

    /// <summary>课程生成任务或单角色任务的结束原因。</summary>
    public static class RunEndReasons
    {
        public const string Running = "running";
        public const string Completed = "completed";
        /// <summary>资料已读入本机，尚未启动规划。恢复只打开读取检查。</summary>
        public const string AwaitingSourceReview = "awaiting_source_review";
        public const string AwaitingOutlineApproval = "awaiting_outline_approval";
        public const string Paused = "paused";
        public const string MaxIterations = "max_iterations";
        public const string Timeout = "timeout";
        public const string Cancelled = "cancelled";
        public const string RateLimited = "rate_limited";
        public const string Failed = "failed";

        /// <summary>已定稿或用户明确取消的运行不显示续跑入口。异常退出留下的 running 记录仍可恢复。</summary>
        public static bool IsTerminal(string? reason) => reason is Completed or Cancelled;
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
        public const string Mermaid = "mermaid";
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
        /// <summary>使用 CookStageEventPayload 的频道。实时订阅和历史回放应消费同一集合。</summary>
        public static IReadOnlyList<string> CookStageChannels { get; } = Array.AsReadOnly<string>(
            [CookStarted, CookResumed, CookStage, CookApprovalRequired, CookPaused, CookCancelled, CookFailed, CookCompleted]);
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

        /// <summary>题型协议的可选值，供样卷结构约束、工具提示和题型选择共用。</summary>
        public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
        {
            SingleChoice, MultiChoice, TrueFalse, ShortAnswer, Numeric, Expression,
            Ordering, Matching, DiagramLabeling, CurvePrediction, OpenEnded
        });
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
        public static bool IsKnown(string action) => action is Rise or Fall or Grow or Spin or Glow or Flow or Still;
    }
}
