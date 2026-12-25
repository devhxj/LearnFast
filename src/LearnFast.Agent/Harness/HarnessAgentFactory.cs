using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 构造符合 LearnFast 安全与预算边界的精简 <see cref="HarnessAgent"/> 实例。
/// </summary>
/// <remarks>
/// 做熟主流程必须关闭内置技能发现、网页搜索、文件记忆、待办、计划模式、自动审批、遥测与内置压缩：
/// 资料之外的内容无法溯源，且默认配置会在首轮引入额外提示词与工具 Schema 开销；上下文裁剪由宿主 <see cref="ContextTrimmer"/> 统一执行。
/// </remarks>
public static class HarnessAgentFactory
{
    public static HarnessAgent CreateCookRoleAgent(
        IChatClient chatClient,
        string name,
        string instructions,
        ChatOptions chatOptions,
        int maxIterations)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentNullException.ThrowIfNull(chatOptions);

        return new HarnessAgent(chatClient, new HarnessAgentOptions
        {
            Name = name,
            HarnessInstructions = instructions,
            ChatOptions = chatOptions,
            MaximumIterationsPerRequest = maxIterations,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableToolAutoApproval = true,
            DisableFileMemory = true,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableOpenTelemetry = true,
#pragma warning disable MAAI001 // MAF 1.29.0 将 DisableCompaction 标为实验性诊断；待 MAF 移除实验标记后删除此 pragma，保留显式关闭以防未来默认值变更。
            DisableCompaction = true
#pragma warning restore MAAI001
        });
    }
}
