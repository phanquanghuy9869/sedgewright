using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.AI;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Models;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Runs an agent chat turn and persists its sequenced transcript events.
/// </summary>
public sealed class AgentChatTurnStrategy(
    IAgentSessionRepository agentSessionRepository,
    IAgentTranscriptRepository agentTranscriptRepository,
    IAgentSessionCoordinator agentSessionCoordinator,
    AgentChatUseCases agentChatUseCases)
{
    private readonly IAgentSessionRepository _agentSessionRepository = agentSessionRepository;
    private readonly IAgentTranscriptRepository _agentTranscriptRepository = agentTranscriptRepository;
    private readonly IAgentSessionCoordinator _agentSessionCoordinator = agentSessionCoordinator;
    private readonly AgentChatUseCases _agentChatUseCases = agentChatUseCases;

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> ExecuteAsync(
        AgentDefinition selectedAgent,
        string prompt,
        Func<AgentChatEvent, Task>? onEvent,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired,
        CancellationToken cancellationToken)
    {
        if (!_agentSessionCoordinator.ActiveAgentRuntime.HasValue)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["Agent chat requires an active session."]));
        }

        AgentRuntime activeRuntime = _agentSessionCoordinator.ActiveAgentRuntime.Value;
        if (activeRuntime.AgentRecordId <= 0)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["The active agent session has not been saved."]));
        }

        AgentSessionRecord? sessionRecord = await _agentSessionRepository.GetAsync(
            activeRuntime.AgentRecordId,
            cancellationToken).ConfigureAwait(false);
        if (sessionRecord is null || sessionRecord.AgentDefinitionId != selectedAgent.Id)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["The active session does not belong to the selected agent."]));
        }

        int agentSessionId = sessionRecord.Id;
        Guid runId = Guid.CreateVersion7();
        long sequenceNumber = 0;
        AgentTranscriptEntry? streamedAssistantEntry = null;
        long lastTextPersistTimestamp = 0;

        async Task FlushAssistantTranscriptAsync(CancellationToken persistToken)
        {
            if (streamedAssistantEntry is null)
            {
                return;
            }

            _agentTranscriptRepository.Update(streamedAssistantEntry);
            await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
            lastTextPersistTimestamp = Stopwatch.GetTimestamp();
        }

        async Task PublishEventAsync(AgentChatEvent runEvent, CancellationToken persistToken)
        {
            AgentChatEvent sequencedEvent = runEvent switch
            {
                AgentChatMessageEvent messageEvent => messageEvent with { SequenceNumber = ++sequenceNumber },
                AgentChatActivityEvent activityEvent => activityEvent with { SequenceNumber = ++sequenceNumber },
                _ => throw new InvalidOperationException("Unknown agent chat event type."),
            };

            switch (sequencedEvent)
            {
                case AgentChatMessageEvent { IsUser: true } userMessage:
                    _agentTranscriptRepository.Create(new AgentTranscriptEntry
                    {
                        AgentSessionRecordId = agentSessionId,
                        RunId = runId,
                        SequenceNumber = userMessage.SequenceNumber,
                        EntryKind = AgentTranscriptEntryKind.Message,
                        TimestampUtc = userMessage.TimestampUtc,
                        IsUser = true,
                        Content = userMessage.Content,
                    });
                    await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
                    break;

                case AgentChatMessageEvent { IsUser: false, IsError: true } errorMessage:
                    _agentTranscriptRepository.Create(new AgentTranscriptEntry
                    {
                        AgentSessionRecordId = agentSessionId,
                        RunId = runId,
                        SequenceNumber = errorMessage.SequenceNumber,
                        EntryKind = AgentTranscriptEntryKind.Message,
                        TimestampUtc = errorMessage.TimestampUtc,
                        IsUser = false,
                        Content = errorMessage.Content,
                        AuthorLabel = errorMessage.AuthorLabel,
                        IsError = true,
                        ErrorDetails = errorMessage.ErrorDetails,
                    });
                    await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
                    break;

                case AgentChatMessageEvent assistantMessage:
                    if (streamedAssistantEntry is null)
                    {
                        streamedAssistantEntry = new AgentTranscriptEntry
                        {
                            AgentSessionRecordId = agentSessionId,
                            RunId = runId,
                            SequenceNumber = assistantMessage.SequenceNumber,
                            EntryKind = AgentTranscriptEntryKind.Message,
                            TimestampUtc = assistantMessage.TimestampUtc,
                            IsUser = false,
                            Content = assistantMessage.Content,
                            AuthorLabel = assistantMessage.AuthorLabel,
                        };
                        _agentTranscriptRepository.Create(streamedAssistantEntry);
                    }
                    else
                    {
                        streamedAssistantEntry.Content = assistantMessage.Content;
                        streamedAssistantEntry.TimestampUtc = assistantMessage.TimestampUtc;
                        streamedAssistantEntry.AuthorLabel = assistantMessage.AuthorLabel;
                        _agentTranscriptRepository.Update(streamedAssistantEntry);
                    }

                    await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
                    lastTextPersistTimestamp = Stopwatch.GetTimestamp();
                    break;

                case AgentChatActivityEvent { Activity.Kind: IntermediateUpdateKind.Text } textEvent
                    when !string.IsNullOrEmpty(textEvent.Activity.Update):
                    if (streamedAssistantEntry is null)
                    {
                        streamedAssistantEntry = new AgentTranscriptEntry
                        {
                            AgentSessionRecordId = agentSessionId,
                            RunId = runId,
                            SequenceNumber = textEvent.SequenceNumber,
                            EntryKind = AgentTranscriptEntryKind.Message,
                            TimestampUtc = textEvent.TimestampUtc,
                            IsUser = false,
                            Content = textEvent.Activity.Update,
                            AuthorLabel = textEvent.Activity.Source,
                        };
                        _agentTranscriptRepository.Create(streamedAssistantEntry);
                    }
                    else
                    {
                        streamedAssistantEntry.Content = string.Concat(
                            streamedAssistantEntry.Content,
                            textEvent.Activity.Update);
                        streamedAssistantEntry.TimestampUtc = textEvent.TimestampUtc;
                        _agentTranscriptRepository.Update(streamedAssistantEntry);
                    }

                    if (lastTextPersistTimestamp == 0
                        || Stopwatch.GetElapsedTime(lastTextPersistTimestamp) >= TimeSpan.FromMilliseconds(250))
                    {
                        await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
                        lastTextPersistTimestamp = Stopwatch.GetTimestamp();
                    }

                    break;

                case AgentChatActivityEvent activityEvent when IsPersistableActivity(activityEvent.Activity):
                    _agentTranscriptRepository.Create(new AgentTranscriptEntry
                    {
                        AgentSessionRecordId = agentSessionId,
                        RunId = runId,
                        SequenceNumber = activityEvent.SequenceNumber,
                        EntryKind = AgentTranscriptEntryKind.Activity,
                        TimestampUtc = activityEvent.TimestampUtc,
                        ActivityJson = JsonSerializer.Serialize(activityEvent.Activity),
                    });
                    await _agentTranscriptRepository.SaveChangesAsync(persistToken).ConfigureAwait(false);
                    break;
            }

            if (onEvent is not null)
            {
                await onEvent(sequencedEvent).ConfigureAwait(false);
            }
        }

        string agentName = activeRuntime.Agent.Name ?? selectedAgent.Name;
        try
        {
            await PublishEventAsync(
                new AgentChatMessageEvent(agentSessionId, runId, 0, DateTime.UtcNow, true, prompt, null),
                cancellationToken).ConfigureAwait(false);
            await PublishEventAsync(
                new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate(agentName, "Turn started.", false, IntermediateUpdateKind.RunStarted)),
                cancellationToken).ConfigureAwait(false);

            UnitResult<IApplicationError> result = await _agentChatUseCases.Execute(
                activeRuntime.Agent,
                activeRuntime.AgentSession,
                agentSessionId,
                runId,
                [new ChatMessage(ChatRole.User, prompt)],
                runEvent => PublishEventAsync(runEvent, cancellationToken),
                onApprovalRequired,
                cancellationToken).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                result = await _agentSessionCoordinator
                    .PersistActiveAgentSessionAsync(activeRuntime, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (result.IsFailure)
            {
                await FlushAssistantTranscriptAsync(cancellationToken).ConfigureAwait(false);
                await PublishEventAsync(
                    new AgentChatActivityEvent(
                        agentSessionId,
                        runId,
                        0,
                        DateTime.UtcNow,
                        new IntermediateUpdate(
                            agentName,
                            "The chat turn failed.",
                            true,
                            IntermediateUpdateKind.RunFailed)),
                    cancellationToken).ConfigureAwait(false);

                string failureText = result.Error.Messages.Length > 0
                    ? string.Join(" | ", result.Error.Messages)
                    : "The chat turn failed.";
                string? failureDetails = result.Error switch
                {
                    ExceptionError exceptionError => exceptionError.Exception.ToString(),
                    InvalidOperationError { Details: string details } when !string.IsNullOrWhiteSpace(details) => details,
                    _ => null,
                };
                await PublishEventAsync(
                    new AgentChatMessageEvent(
                        agentSessionId,
                        runId,
                        0,
                        DateTime.UtcNow,
                        false,
                        failureDetails is null ? failureText : "The chat turn failed.",
                        agentName,
                        IsError: failureDetails is not null,
                        ErrorDetails: failureDetails),
                    cancellationToken).ConfigureAwait(false);
                return result;
            }

            await PublishEventAsync(
                new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate(agentName, "Turn completed.", false, IntermediateUpdateKind.RunCompleted)),
                cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            await FlushAssistantTranscriptAsync(CancellationToken.None).ConfigureAwait(false);
            await PublishEventAsync(
                new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate(agentName, "Turn canceled.", false, IntermediateUpdateKind.RunCanceled)),
                CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsPersistableActivity(IntermediateUpdate activity)
        => activity.Kind is not IntermediateUpdateKind.Text
            and not IntermediateUpdateKind.Reasoning
            and not IntermediateUpdateKind.Usage
            and not IntermediateUpdateKind.ApprovalRequested
            and not IntermediateUpdateKind.ApprovalDecided
            and not IntermediateUpdateKind.ApprovalAutoApproved
            and not IntermediateUpdateKind.PlanAutoApproved;

}
