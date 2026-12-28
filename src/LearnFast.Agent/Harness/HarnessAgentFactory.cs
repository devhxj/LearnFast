using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 构造符合 LearnFast 安全与预算边界的精简 <see cref="HarnessAgent"/> 实例。
/// </summary>
/// <remarks>
/// 课程生成主流程必须关闭内置技能发现、网页搜索、文件记忆、待办、计划模式、自动审批、遥测与内置压缩：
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

    /// <summary>
    /// 构造导师主对话或临时旁问的隔离 <see cref="HarnessAgent"/> 实例。
    /// </summary>
    /// <remarks>
    /// 同样关闭内置文件记忆、网页搜索、自动审批与遥测：记忆与状态变更完全由宿主 <c>MemorySelectionPolicy</c> 与审批卡片统一管理；
    /// 旁问模式传空工具集合且不注入记忆，确保不产生副作用也不污染主对话历史。
    /// </remarks>
    public static HarnessAgent CreateTutorAgent(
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
#pragma warning disable MAAI001 // 同 CreateCookRoleAgent：MAF 1.29.0 实验标记移除后删除 pragma。
            DisableCompaction = true
#pragma warning restore MAAI001
        });
    }

    /// <summary>
    /// 构造二期 M2.2 增量改课 <see cref="HarnessAgent"/> 实例。
    /// </summary>
    /// <remarks>
    /// 遵循 04 约定：与课程生成精简配置不同，增量改课开启计划模式（<c>AgentModeProvider</c>）与待办（<c>TodoProvider</c>），
    /// 同时继续禁用网页搜索、自动审批、内置文件记忆与遥测，写入始终经宿主审批协调器与路径白名单守卫。
    /// </remarks>
    public static HarnessAgent CreateIncrementalEditAgent(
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
            DisableTodoProvider = false,
            DisableAgentModeProvider = false,
            DisableOpenTelemetry = true,
#pragma warning disable MAAI001 // 同 CreateCookRoleAgent：MAF 1.29.0 实验标记移除后删除 pragma。
            DisableCompaction = true
#pragma warning restore MAAI001
        });
    }
}
