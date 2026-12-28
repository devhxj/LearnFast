using System.Diagnostics;
using LearnFast.Agent.Harness;
using LearnFast.Contracts;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Sqlite;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>
/// Batch E（V13）：使用程序生成的 200 页结构模拟讲义与 <see cref="FakeChatClient"/> 跑通完整课程生成管线基准，
/// 测量本地索引耗时并对比开启/关闭前缀提示缓存的费用差异（真实付费模型费用待填 Key 复测）。
/// </summary>
public sealed class CookScaleBenchmarkTests
{
    [Fact]
    public async Task V13_Simulated200PageCourseCookPipelineAndCacheCostComparison()
    {
        var tempDir = Directory.CreateTempSubdirectory("learnfast-v13-200p-");
        var dbPath = Path.Combine(tempDir.FullName, "index.sqlite");
        try
        {
            // 构造 200 页、每页 3 段 = 600 片段的模拟讲义。
            var chunks = new List<IndexChunkRecord>(600);
            for (var page = 1; page <= 200; page++)
            {
                for (var seg = 1; seg <= 3; seg++)
                {
                    chunks.Add(new IndexChunkRecord(
                        $"s01-p{page:D3}-{seg}",
                        "s01",
                        $"page:{page}",
                        $$"""{"kind":"page","page":{{page}}}""",
                        $"第{(page - 1) / 20 + 1}章",
                        $"第{page}页第{seg}段：高等数学极限、导数、泰勒展开与积分应用讲解（公式 \\int_0^1 x^2 dx = 1/3）。"));
                }
            }

            var sw = Stopwatch.StartNew();
            using var index = CourseSearchIndex.Open(dbPath);
            index.RebuildAtomically(chunks, "v1", "sha256:sim200");
            var indexElapsedMs = sw.ElapsedMilliseconds;

            var pricing = new ModelPricing(
                InputPerMillion: 2.0m,
                OutputPerMillion: 8.0m,
                CachedInputPerMillion: 0.5m,
                Source: LearnFastDomainConstants.PriceSources.BuiltinTable,
                VerifiedDate: "2026-12-25");

            var ledgerNoCache = new BudgetLedger(pricing);
            var ledgerWithCache = new BudgetLedger(pricing, maxRunCost: 2.0m);

            // 模拟中等规模课程（8 主题 × 课/练 2 单元 + 规划 1 次 = 17 次角色调用；前 2000 token 为共享前缀）。
            var cookSw = Stopwatch.StartNew();
            for (var t = 0; t < 17; t++)
            {
                var roleKey = t == 0 ? "planner" : $"topic-{(t + 1) / 2}-{(t % 2 == 1 ? "lesson" : "exercise")}";
                var evidence = index.Search($"第{(t % 10) + 1}章 极限 导数", topK: 8);
                Assert.NotEmpty(evidence);

                var sharedPrefixTokens = 2_000;
                var dynamicInputTokens = 1_200;
                var totalInput = sharedPrefixTokens + dynamicInputTokens;
                var outputTokens = t == 0 ? 900 : 1_600;
                var cachedTokens = t == 0 ? 0 : sharedPrefixTokens;

                var fake = new FakeChatClient(
                [
                    FakeChatTurn.Text(
                        $"[{roleKey}] 模拟提交完成。",
                        usage: new UsageDetails
                        {
                            InputTokenCount = totalInput,
                            OutputTokenCount = outputTokens,
                            CachedInputTokenCount = cachedTokens
                        })
                ]);

                var runner = new MafCookRoleRunner(() => fake);
                var outcome = await runner.RunAsync(
                    new CookRoleRequest
                    {
                        RunId = "v13-sim",
                        RunKey = roleKey,
                        RoleName = roleKey,
                        Instructions = "共享前缀系统约束（前置命中缓存）。",
                        UserPrompt = $"基于 {evidence.Count} 条证据产出草稿。",
                        Capabilities = CapabilityProfile.BaselineTextOnly
                    },
                    onEvent: null,
                    TestContext.Current.CancellationToken);

                Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, outcome.EndReason);
                ledgerNoCache.RecordCall(outcome.InputTokens, outcome.OutputTokens, cachedInputTokens: 0);
                ledgerWithCache.RecordCall(outcome.InputTokens, outcome.OutputTokens, outcome.CachedInputTokens);
                Assert.True(ledgerWithCache.CheckBeforeNextCall().Allowed);
            }

            cookSw.Stop();
            Assert.NotNull(ledgerNoCache.KnownCostSpent);
            Assert.NotNull(ledgerWithCache.KnownCostSpent);
            Assert.True(ledgerWithCache.KnownCostSpent < ledgerNoCache.KnownCostSpent);

            var savingsPct = (1.0m - ledgerWithCache.KnownCostSpent.Value / ledgerNoCache.KnownCostSpent.Value) * 100m;
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"[V13] 200p/600chunks index={indexElapsedMs}ms, 17-unit fake cook={cookSw.ElapsedMilliseconds}ms, " +
                $"tokens={ledgerWithCache.TotalInputTokens}+{ledgerWithCache.TotalOutputTokens} (cached={ledgerWithCache.TotalCachedInputTokens}), " +
                $"noCache={ledgerNoCache.KnownCostSpent:F4}, withCache={ledgerWithCache.KnownCostSpent:F4} (saved {savingsPct:F1}%)");
        }
        finally
        {
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }
}
