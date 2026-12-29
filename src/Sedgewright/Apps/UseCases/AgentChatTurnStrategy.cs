using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Runs chat turns for agent targets.
/// </summary>
public sealed class AgentChatTurnStrategy(
    IAgentChatService agentChatService,
    IAgentSessionCoordinator agentSessionCoordinator) : IChatTurnStrategy
{
    private readonly IAgentChatService _agentChatService = agentChatService;
    private readonly IAgentSessionCoordinator _agentSessionCoordinator = agentSessionCoordinator;

    /// <inheritdoc />
    public bool CanRun(IChatTarget target) => target is AgentDefinition;

    /// <inheritdoc />
    public Task<UnitResult<IApplicationError>> RunAsync(
        IChatTarget target,
        string targetLabel,
        string prompt,
        IChatTurnCallbacks callbacks,
        CancellationToken cancellationToken = default)
        => target is AgentDefinition agentDefinition
            ? _agentChatService.SendAsync(
                agentDefinition,
                prompt,
                onEvent: runEvent => ReportAsync(runEvent, callbacks),
                onApprovalRequired: callbacks.RequestApprovalAsync,
                cancellationToken: cancellationToken)
            : Task.FromResult(UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["Unsupported chat target."])));

    private Task ReportAsync(AgentChatEvent runEvent, IChatTurnCallbacks callbacks)
    {
        // Ignore events from a session that is no longer active.
        if (_agentSessionCoordinator.ActiveAgentRuntime.HasValue
            && _agentSessionCoordinator.ActiveAgentRuntime.Value.AgentRecordId != runEvent.AgentSessionId)
        {
            return Task.CompletedTask;
        }

        return runEvent switch
        {
            AgentChatActivityEvent activityEvent => callbacks.ApplyUpdateAsync(activityEvent.Activity),
            AgentChatMessageEvent { IsUser: true } userMessage => callbacks.AddUserMessageAsync(
                new MessageModel(true, userMessage.Content, userMessage.TimestampUtc)),
            AgentChatMessageEvent reply => callbacks.ApplyRepliesAsync(
            [
                new MessageModel(false, reply.Content, reply.TimestampUtc, reply.AuthorLabel)
                {
                    IsError = reply.IsError,
                    ErrorDetails = reply.ErrorDetails,
                },
            ]),
            _ => Task.CompletedTask,
        };
    }
}
