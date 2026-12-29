#pragma warning disable MAAIW001
using System.Runtime.CompilerServices;
using System.Text.Json;
using GitHub.Copilot;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Sedgewright.Infras.MAF;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sedgewright.Tests.Infras.MAF;

[TestFixture]
public sealed class WorkflowActivityTests
{
    [Test]
    public async Task SequentialRun_ReportsOneStepPerAgentWithToolsAndReasoning()
    {
        AgentRuntime writer = await CreateRuntimeAsync(CreateChatAgent("Writer"));
        AgentRuntime editor = await CreateRuntimeAsync(CreateChatAgent("Editor"));
        Workflow workflow = AgentWorkflowBuilder.BuildSequential([writer.Agent, editor.Agent]);
        WorkflowRuntime runtime = new(workflow, [writer, editor], "Draft", null, OrchestrationKind.Sequential);
        List<IntermediateUpdate> updates = [];

        await runtime.ExecuteSequentialAsync("weather?", Collect(updates));

        string[] activities = [.. updates
            .Where(update => update.Kind != IntermediateUpdateKind.Text)
            .Select(update => $"{update.Source}:{update.Kind}")];
        Assert.That(activities, Is.EqualTo(new[]
        {
            "Writer:ExecutorStarted", "Writer:Reasoning", "Writer:ToolCall", "Writer:ToolResult", "Writer:ExecutorCompleted",
            "Editor:ExecutorStarted", "Editor:Reasoning", "Editor:ToolCall", "Editor:ToolResult", "Editor:ExecutorCompleted",
        }));
    }

    [Test]
    public async Task ResponseUpdate_ForwardsTypedUsageToTheLiveWorkflowCallback()
    {
        List<IntermediateUpdate> updates = [];
        WorkflowActivityPublisher publisher = new(Collect(updates));
        AgentResponseUpdate response = new(ChatRole.Assistant,
        [
            new UsageContent(new UsageDetails { InputTokenCount = 13, OutputTokenCount = 7 }),
        ])
        {
            ResponseId = "response-1",
        };

        await publisher.TryPublishAsync(new AgentResponseUpdateEvent("executor-1", response));

        IntermediateUpdate usage = updates.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(usage.Kind, Is.EqualTo(IntermediateUpdateKind.Usage));
            Assert.That(usage.ReportedTokenCount, Is.EqualTo(20));
            Assert.That(usage.ExecutorId, Is.EqualTo("executor-1"));
            Assert.That(usage.ResponseId, Is.EqualTo("response-1"));
        }
    }

    [Test]
    public async Task HandoffRun_ReportsSourceTargetAndReason()
    {
        AgentRuntime triage = await CreateRuntimeAsync(CreateChatAgent("Triage"));
        AgentRuntime billing = await CreateRuntimeAsync(CreateChatAgent("Billing Team"));
        List<IntermediateUpdate> updates = await RunHandoffAsync(triage, billing);

        IntermediateUpdate handoff = updates.Single(update => update.Kind == IntermediateUpdateKind.Handoff);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(handoff.ActivitySummary, Is.EqualTo("Triage handed off to Billing Team: billing question"));
            Assert.That(updates.Count(update => update.Kind == IntermediateUpdateKind.ToolCall), Is.EqualTo(2), "Only weather calls are tool activity.");
            Assert.That(updates.Count(update => update.Kind == IntermediateUpdateKind.ToolResult), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task HandoffRun_WithAgentThatIgnoresRunOptions_ReachesTheTarget()
    {
        AgentRuntime triage = await CreateRuntimeAsync(new HandoffToolAgent(
            new OptionIgnoringAgent("Triage", []),
            (tools, _) => new OptionIgnoringAgent("Triage", tools)));
        AgentRuntime billing = await CreateRuntimeAsync(new OptionIgnoringAgent("Billing", []));

        List<IntermediateUpdate> updates = await RunHandoffAsync(triage, billing);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(updates.Count(update => update.Kind == IntermediateUpdateKind.Handoff), Is.EqualTo(1));
            Assert.That(updates, Has.Some.Matches<IntermediateUpdate>(update => update.Update == "done by Billing"));
            Assert.That(updates, Has.None.Matches<IntermediateUpdate>(update => update.Kind == IntermediateUpdateKind.ToolResult));
        }
    }

    [Test]
    public void ToActivityUpdate_MapsCopilotSubagentAndReasoningEvents()
    {
        IntermediateUpdate? failure = ToActivity(
            """{"type":"subagent.failed","id":"6f1c1f0e-0000-4000-8000-000000000001","timestamp":"2026-01-01T00:00:00Z","parentId":null,"data":{"toolCallId":"call-1","agentName":"explore","agentDisplayName":"Explorer","error":"boom"}}""");
        IntermediateUpdate? reasoning = ToActivity(
            """{"type":"assistant.reasoning_delta","id":"6f1c1f0e-0000-4000-8000-000000000002","timestamp":"2026-01-01T00:00:00Z","parentId":null,"data":{"reasoningId":"r-1","deltaContent":"Thinking"}}""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failure?.Kind, Is.EqualTo(IntermediateUpdateKind.SubagentFailed));
            Assert.That(failure?.Update, Is.EqualTo("Explorer failed."));
            Assert.That(failure?.IsError, Is.True);
            Assert.That(reasoning?.Kind, Is.EqualTo(IntermediateUpdateKind.Reasoning));
            Assert.That(reasoning?.Update, Is.EqualTo("Thinking"));
            Assert.That(reasoning?.MessageId, Is.EqualTo("r-1"));
        }

        static IntermediateUpdate? ToActivity(string json)
            => new AIContent { RawRepresentation = SessionEvent.FromJson(json) }.ToActivityUpdate("Agent");
    }

    private static async Task<List<IntermediateUpdate>> RunHandoffAsync(AgentRuntime start, AgentRuntime target)
    {
        Workflow workflow = AgentWorkflowBuilder
            .CreateHandoffBuilderWith(start.Agent)
            .WithHandoffs(start.Agent, [target.Agent])
            .Build();
        WorkflowRuntime runtime = new(workflow, [start, target], "Support", null, OrchestrationKind.Handoff);
        List<IntermediateUpdate> updates = [];
        await runtime.ExecuteHandoffAsync("weather?", Collect(updates));
        return updates;
    }

    private static Func<IntermediateUpdate, Task> Collect(List<IntermediateUpdate> updates)
        => update =>
        {
            updates.Add(update);
            return Task.CompletedTask;
        };

    private static async Task<AgentRuntime> CreateRuntimeAsync(AIAgent agent)
        => new(agent, await agent.CreateSessionAsync(), null, null);

    private static AIAgent CreateChatAgent(string name)
        => new ToolCallingChatClient(name).AsAIAgent(new ChatClientAgentOptions
        {
            Name = name,
            ChatOptions = new() { Tools = [AIFunctionFactory.Create((string city) => $"sunny in {city}", "get_weather")] },
        });

    /// <summary>Calls its weather tool, then hands off when offered a handoff tool, otherwise answers.</summary>
    private sealed class ToolCallingChatClient(string name) : IChatClient
    {
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            string callId = $"{name}-weather";
            bool hasResult = messages.Any(message => message.Contents.OfType<FunctionResultContent>().Any(result => result.CallId == callId));
            string? handoff = options?.Tools?.OfType<AIFunctionDeclaration>()
                .FirstOrDefault(tool => tool.Name.StartsWith("handoff_to_", StringComparison.Ordinal))?.Name;
            string id = Guid.NewGuid().ToString("N");
            List<AIContent> contents = !hasResult
                ? [new TextReasoningContent("thinking"), new FunctionCallContent(callId, "get_weather", new Dictionary<string, object?> { ["city"] = "Hue" })]
                : handoff is not null
                    ? [new FunctionCallContent($"{name}-handoff", handoff, new Dictionary<string, object?> { ["reasonForHandoff"] = "billing question" })]
                    : [new TextContent($"done by {name}")];
            yield return new ChatResponseUpdate(ChatRole.Assistant, contents) { MessageId = id, ResponseId = id };
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Mirrors the Copilot adapter: run options are ignored, only construction-time tools exist, and tool
    /// activity is streamed without message identifiers.
    /// </summary>
    private sealed class OptionIgnoringAgent(string name, IReadOnlyList<AIFunction> tools) : AIAgent
    {
        protected override string? IdCore => $"agent-{name}";

        public override string? Name => name;

        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default)
            => new(new StubSession());

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
            => RunCoreStreamingAsync(messages, session, options, cancellationToken).ToAgentResponseAsync(cancellationToken);

        protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (tools.Count > 0)
            {
                Dictionary<string, object?> arguments = new() { ["reasonForHandoff"] = "billing question" };
                yield return Update(ChatRole.Assistant, new FunctionCallContent("call-1", tools[0].Name, arguments));
                object? result = await tools[0].InvokeAsync(new AIFunctionArguments(arguments), cancellationToken);
                yield return Update(ChatRole.Tool, new FunctionResultContent("call-1", result));
                yield break;
            }

            yield return Update(ChatRole.Assistant, new TextContent($"done by {name}"));
        }

        private AgentResponseUpdate Update(ChatRole role, AIContent content)
            => new(role, [content]) { AgentId = Id };

        private sealed class StubSession : AgentSession;
    }
}
