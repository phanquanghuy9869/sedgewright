using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Apps.UseCases;
using Sedgewright.Entities;
using Sedgewright.Infras.Storage;
using Sedgewright.Models;

namespace Sedgewright.Tests.Apps.UseCases;

[TestFixture]
public sealed class AgentChatServiceTranscriptTests
{
    [Test]
    public async Task SendAsync_PersistsAndReturnsOrderedVisibleTranscriptEvents()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        DbContextOptions<SedgewrightDbContext> options = new DbContextOptionsBuilder<SedgewrightDbContext>()
            .UseSqlite(connection)
            .Options;
        await using SedgewrightDbContext dbContext = new(options);
        await dbContext.Database.EnsureCreatedAsync();

        LLMProvider provider = new()
        {
            ProviderKind = LlmProviderKind.OpenAI,
            DisplayName = "OpenAI",
            BaseUrl = "https://example.invalid",
            ApiKey = "test-key",
            EnabledModelsJson = "[]",
        };
        AgentDefinition agentDefinition = new()
        {
            Name = "Transcript agent",
            Description = "Test agent",
            Model = "test-model",
            Provider = provider,
        };
        AgentSessionRecord sessionRecord = new()
        {
            AgentDefinition = agentDefinition,
            Summary = "Test transcript",
            SerializedSessionJson = "{}",
            CreatedAtUtc = DateTime.UtcNow,
            LastUsedAtUtc = DateTime.UtcNow,
        };
        dbContext.AddRange(provider, agentDefinition, sessionRecord);
        await dbContext.SaveChangesAsync();

        await using AgentRuntime runtime = new(new NoopAgent(), new TestAgentSession(), null);
        runtime.SetAgentRecordId(sessionRecord.Id);
        FakeAgentSessionCoordinator coordinator = new(runtime);
        AgentTranscriptRepository transcriptRepository = new(dbContext);
        AgentSessionRepository sessionRepository = new(dbContext);
        AgentChatService chatService = new(
            new AgentDefinitionRepository(dbContext),
            sessionRepository,
            transcriptRepository,
            coordinator,
            new AgentChatTurnStrategy(
                sessionRepository,
                transcriptRepository,
                coordinator,
                new AgentChatUseCases(new ScriptedExecutionStrategy())));
        List<AgentChatEvent> streamedEvents = [];

        UnitResult<IApplicationError> result = await chatService.SendAsync(
            agentDefinition,
            "Question",
            runEvent =>
            {
                streamedEvents.Add(runEvent);
                return Task.CompletedTask;
            });
        Result<List<AgentChatEvent>, IApplicationError> historyResult =
            await chatService.GetSelectedAgentSessionTranscriptAsync(agentDefinition);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(historyResult.IsSuccess, Is.True);
        Assert.That(streamedEvents.Select(runEvent => runEvent.SequenceNumber), Is.Ordered);
        IntermediateUpdate liveTool = streamedEvents.OfType<AgentChatActivityEvent>()
            .Single(activity => activity.Activity.Kind == IntermediateUpdateKind.ToolCall).Activity;
        IntermediateUpdate storedTool = historyResult.Value.OfType<AgentChatActivityEvent>()
            .Single(activity => activity.Activity.Kind == IntermediateUpdateKind.ToolCall).Activity;

        List<AgentChatEvent> history = historyResult.Value;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(history.Select(runEvent => runEvent.SequenceNumber), Is.Ordered);
            Assert.That(history.OfType<AgentChatMessageEvent>().Select(message => message.Content),
                Is.EqualTo(["Question", "Hello world"]));
            Assert.That(history.OfType<AgentChatActivityEvent>().Select(activity => activity.Activity.Kind),
                Is.EqualTo([
                    IntermediateUpdateKind.RunStarted,
                    IntermediateUpdateKind.ToolCall,
                    IntermediateUpdateKind.RunCompleted,
                ]));
            Assert.That(history.OfType<AgentChatActivityEvent>().Any(
                activity => activity.Activity.Kind == IntermediateUpdateKind.Reasoning), Is.False);
            Assert.That(liveTool.ToolName, Is.EqualTo("search"));
            Assert.That(storedTool.ToolName, Is.Null);
            Assert.That(storedTool.Details, Is.EqualTo(liveTool.Details));
        }
    }

    private sealed class ScriptedExecutionStrategy : IAgentChatExecutionStrategy
    {
        public async Task<UnitResult<IApplicationError>> Execute(
            AIAgent agent,
            AgentSession session,
            int agentSessionId,
            Guid runId,
            List<ChatMessage> messages,
            Func<AgentChatEvent, Task>? onEvent = null,
            Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
            CancellationToken cancellationToken = default)
        {
            if (onEvent is not null)
            {
                await onEvent(new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate("Writer", "Hello ", false)));
                await onEvent(new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate("Writer", "Tool used.", false, IntermediateUpdateKind.ToolCall, Details: "Stored details")
                    {
                        ToolName = "search",
                    }));
                await onEvent(new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate("Writer", "Private reasoning.", false, IntermediateUpdateKind.Reasoning)));
                await onEvent(new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate("Writer", "world", false)));
                await onEvent(new AgentChatMessageEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    false,
                    "Hello world",
                    "Writer"));
            }

            return UnitResult.Success<IApplicationError>();
        }
    }

    private sealed class FakeAgentSessionCoordinator(AgentRuntime runtime) : IAgentSessionCoordinator
    {
        public Maybe<AgentRuntime> ActiveAgentRuntime => runtime;

        public Task<UnitResult<IApplicationError>> CreateNewAgentSessionAsync(
            AgentDefinition agentDefinition,
            CancellationToken cancellationToken = default)
            => Task.FromResult(UnitResult.Success<IApplicationError>());

        public Task<Result<AgentRuntime, IApplicationError>> RestoreAgentSessionAsync(
            int sessionId,
            int agentDefinitionId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<AgentRuntime, IApplicationError>(runtime));

        public Task<UnitResult<IApplicationError>> PersistActiveAgentSessionAsync(
            AgentRuntime activeRuntime,
            CancellationToken cancellationToken = default)
            => Task.FromResult(UnitResult.Success<IApplicationError>());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestAgentSession : AgentSession;

    private sealed class NoopAgent : AIAgent
    {
        public override string? Name => "Transcript agent";

        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<AgentSession>(new TestAgentSession());

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
            AgentSession session,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(JsonDocument.Parse("{}").RootElement.Clone());

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
            JsonElement serializedState,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult<AgentSession>(new TestAgentSession());

        protected override Task<AgentResponse> RunCoreAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new System.NotSupportedException();

        protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new System.NotSupportedException();
    }
}
