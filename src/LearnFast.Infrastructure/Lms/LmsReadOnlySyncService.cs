using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Lms;

/// <summary>
/// 三期 M3.1 Moodle/Canvas 只读课件同步服务。
/// </summary>
/// <remarks>
/// 严格执行三层只读与安全边界：
/// 1) 每次请求与每一跳重定向均经过 <see cref="LmsActionSafetyClassifier"/>；
/// 2) 遇验证码/反爬拦截墙立即停机并报告，绝不绕过；
/// 3) 授权超时默认拒绝；
/// 4) 同步产物落盘为 <c>source_kind: "lms_file"</c>、<c>trust_level: "external_untrusted"</c>、<c>status: "pending_check"</c>（不变量 3）。
/// </remarks>
public sealed class LmsReadOnlySyncService
{
    private readonly ICourseRepository _repository;

    public LmsReadOnlySyncService(ICourseRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    public async Task<LmsSyncResultPayload> SyncFilesAsync(
        string courseId,
        string platform,
        string allowedOrigin,
        DateTimeOffset authorizationGrantedAtUtc,
        DateTimeOffset utcNow,
        IReadOnlyList<LmsCourseFileItemPayload> candidateFiles,
        bool detectedAntiBotWall = false,
        TimeSpan? authTimeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!LmsActionSafetyClassifier.IsAuthorizationActive(authorizationGrantedAtUtc, utcNow, authTimeout))
        {
            return new LmsSyncResultPayload(
                false,
                platform,
                "auth_expired_denied",
                0,
                candidateFiles.Count,
                [],
                "授权已超时，默认拒绝同步请求。");
        }

        if (detectedAntiBotWall)
        {
            return new LmsSyncResultPayload(
                false,
                platform,
                LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth,
                0,
                candidateFiles.Count,
                [],
                "检测到验证码或反爬拦截墙，已停止自动同步；请在可见界面手动登录后重试。");
        }

        var syncedIds = new List<string>();
        var blockedCount = 0;

        foreach (var file in candidateFiles)
        {
            var verdict = LmsActionSafetyClassifier.Classify("GET", file.DownloadUrl, allowedOrigin, actionLabel: file.Title);
            if (verdict.Verdict == LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth)
            {
                return new LmsSyncResultPayload(
                    false,
                    platform,
                    verdict.Verdict,
                    syncedIds.Count,
                    blockedCount + 1,
                    syncedIds,
                    verdict.Message);
            }

            if (verdict.Verdict != LearnFastDomainConstants.LmsActionVerdicts.AllowRead)
            {
                blockedCount++;
                continue;
            }

            var sourceId = $"lms_{platform}_{file.FileId}";
            PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
            var rawBytes = System.Text.Encoding.UTF8.GetBytes(file.ContentText ?? string.Empty);
            var source = new SourceManifestPayload
            {
                SourceId = sourceId,
                Title = file.Title,
                SourceKind = LearnFastDomainConstants.SourceKinds.LmsFile,
                TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted,
                RawSha256 = AtomicJsonStore.ComputeNormalizedSha256(rawBytes),
                RawFileName = $"{file.FileId}.txt",
                Pages =
                [
                    new SourcePagePayload
                    {
                        PageNumber = 1,
                        Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                        Text = file.ContentText ?? string.Empty
                    }
                ]
            };

            await _repository.SaveSourceAsync(courseId, source, cancellationToken).ConfigureAwait(false);
            syncedIds.Add(sourceId);
        }

        return new LmsSyncResultPayload(
            true,
            platform,
            "synced",
            syncedIds.Count,
            blockedCount,
            syncedIds,
            $"已只读同步 {syncedIds.Count} 份课件（已标记 external_untrusted 待检查），拦截危险或越界项 {blockedCount} 条。");
    }
}
