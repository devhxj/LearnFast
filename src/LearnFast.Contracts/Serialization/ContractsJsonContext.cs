using System.Text.Json.Serialization;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Contracts.Tutor;

namespace LearnFast.Contracts.Serialization;

/// <summary>
/// 契约层源生成 JSON 上下文，统一使用 <c>snake_case</c> 字段命名，避免 NativeAOT 反射序列化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CourseManifestPayload))]
[JsonSerializable(typeof(CourseEditOptions))]
[JsonSerializable(typeof(TopicSummaryPayload))]
[JsonSerializable(typeof(TopicFilePayload))]
[JsonSerializable(typeof(LessonPayload))]
[JsonSerializable(typeof(ContentBlockPayload))]
[JsonSerializable(typeof(FilmScenePayload))]
[JsonSerializable(typeof(ExercisePayload))]
[JsonSerializable(typeof(VariableDomainPayload))]
[JsonSerializable(typeof(ExerciseReviewPayload))]
[JsonSerializable(typeof(CardPayload))]
[JsonSerializable(typeof(IReadOnlyList<ClozePartPayload>))]
[JsonSerializable(typeof(CardMediaPayload))]
[JsonSerializable(typeof(ExerciseTemplatePayload))]
[JsonSerializable(typeof(CitationPayload))]
[JsonSerializable(typeof(SourceLocatorPayload))]
[JsonSerializable(typeof(GlossaryEntryPayload))]
[JsonSerializable(typeof(FormulaSheetEntryPayload))]
[JsonSerializable(typeof(ExamTemplatePayload))]
[JsonSerializable(typeof(ExamSectionBlueprintPayload))]
[JsonSerializable(typeof(SourceManifestPayload))]
[JsonSerializable(typeof(SourcePagePayload))]
[JsonSerializable(typeof(OcrLinePayload))]
[JsonSerializable(typeof(FormulaRegionPayload))]
[JsonSerializable(typeof(FigureRegionPayload))]
[JsonSerializable(typeof(ProgressPayload))]
[JsonSerializable(typeof(ConceptStatePayload))]
[JsonSerializable(typeof(TopicMasteryPayload))]
[JsonSerializable(typeof(MistakeEntryPayload))]
[JsonSerializable(typeof(ReviewsSnapshotPayload))]
[JsonSerializable(typeof(FsrsCardStatePayload))]
[JsonSerializable(typeof(ReviewLogEntryPayload))]
[JsonSerializable(typeof(ExamInstancePayload))]
[JsonSerializable(typeof(DailyPlanPayload))]
[JsonSerializable(typeof(DailyPlanItemPayload))]
[JsonSerializable(typeof(DataDirPointerPayload))]
[JsonSerializable(typeof(AppSettingsPayload))]
[JsonSerializable(typeof(UiThemePayload))]
[JsonSerializable(typeof(EmbeddingConfigPayload))]
[JsonSerializable(typeof(RerankConfigPayload))]
[JsonSerializable(typeof(AsrConfigPayload))]
[JsonSerializable(typeof(OnboardingStatePayload))]
[JsonSerializable(typeof(LibraryIndexPayload))]
[JsonSerializable(typeof(CourseLibraryEntryPayload))]
[JsonSerializable(typeof(CookStageEventPayload))]
[JsonSerializable(typeof(CookProgressEventPayload))]
[JsonSerializable(typeof(CookAgentEventPayload))]
[JsonSerializable(typeof(AgentRunOutcome))]
[JsonSerializable(typeof(CookWorkflowCheckpointPayload))]
[JsonSerializable(typeof(LlmProviderConfigPayload))]
[JsonSerializable(typeof(TutorModelSelection))]
[JsonSerializable(typeof(CookOutlineTopicPayload))]
[JsonSerializable(typeof(CookOutlinePayload))]
[JsonSerializable(typeof(CookDraftLessonPayload))]
[JsonSerializable(typeof(CookDraftExercisesPayload))]
[JsonSerializable(typeof(CookDraftCardsPayload))]
[JsonSerializable(typeof(CookDraftAnswerPayload))]
[JsonSerializable(typeof(CookDraftVerdictPayload))]
[JsonSerializable(typeof(CookRunRecordPayload))]
[JsonSerializable(typeof(CookDraftCheckpoint))]
[JsonSerializable(typeof(CookRoleUsagePayload))]
[JsonSerializable(typeof(CookUsageSummaryPayload))]
[JsonSerializable(typeof(CookEventLogEntryPayload))]
[JsonSerializable(typeof(MemoryEntryPayload))]
[JsonSerializable(typeof(MemoryStorePayload))]
[JsonSerializable(typeof(MemorySelectionItemPayload))]
[JsonSerializable(typeof(MemorySelectionPreviewPayload))]
[JsonSerializable(typeof(TutorCitationPayload))]
[JsonSerializable(typeof(TutorApprovalRequestPayload))]
[JsonSerializable(typeof(TutorMessagePayload))]
[JsonSerializable(typeof(TutorWebSourcePayload))]
[JsonSerializable(typeof(TutorConversationPayload))]
[JsonSerializable(typeof(TutorTurnRequestPayload))]
[JsonSerializable(typeof(TutorTurnResultPayload))]
[JsonSerializable(typeof(CourseEditItemPayload))]
[JsonSerializable(typeof(CourseEditPlanPayload))]
[JsonSerializable(typeof(MergeConflictPayload))]
[JsonSerializable(typeof(CourseEditUndoRecordPayload))]
[JsonSerializable(typeof(CourseUndoFileEntryPayload))]
[JsonSerializable(typeof(CourseCommitSummaryPayload))]
[JsonSerializable(typeof(CourseCommitDiffPayload))]
[JsonSerializable(typeof(RubricCriterionPayload))]
[JsonSerializable(typeof(DiagramLabelTargetPayload))]
[JsonSerializable(typeof(TemplateParameterSpecPayload))]
[JsonSerializable(typeof(MistakeBookViewItemPayload))]
[JsonSerializable(typeof(StudyHeatmapDayPayload))]
[JsonSerializable(typeof(TopicMasteryStatPayload))]
[JsonSerializable(typeof(LearningStatsPayload))]
[JsonSerializable(typeof(OpenEndedGradePayload))]
[JsonSerializable(typeof(EnhancerProviderCardPayload))]
[JsonSerializable(typeof(EnhancersConfigPayload))]
[JsonSerializable(typeof(LfpackEntryPayload))]
[JsonSerializable(typeof(LfpackManifestPayload))]
[JsonSerializable(typeof(LmsActionClassificationPayload))]
[JsonSerializable(typeof(LmsCourseFileItemPayload))]
[JsonSerializable(typeof(LmsSyncResultPayload))]
[JsonSerializable(typeof(CalendarEventPayload))]
[JsonSerializable(typeof(FsrsFitResultPayload))]
[JsonSerializable(typeof(ExportResultPayload))]
public sealed partial class ContractsJsonContext : JsonSerializerContext
{
}
