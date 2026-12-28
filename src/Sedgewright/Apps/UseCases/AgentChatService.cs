using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.AI;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Executes agent chat turns and reads their persisted transcripts.
/// </summary>
public sealed class AgentChatService(
    IAgentDefinitionRepository agentRepository,
    IAgentSessionRepository agentSessionRepository,
    IAgentTranscriptRepository agentTranscriptRepository,
    IAgentSessionCoordinator agentSessionCoordinator,
    AgentChatTurnStrategy agentChatTurnStrategy) : IAgentChatService
{
    private readonly IAgentDefinitionRepository _agentRepository = agentRepository;
    private readonly IAgentSessionRepository _agentSessionRepository = agentSessionRepository;
    private readonly IAgentTranscriptRepository _agentTranscriptRepository = agentTranscriptRepository;
    private readonly IAgentSessionCoordinator _agentSessionCoordinator = agentSessionCoordinator;
    private readonly AgentChatTurnStrategy _agentChatTurnStrategy = agentChatTurnStrategy;

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> SendAsync(
        AgentDefinition selectedTarget,
        string prompt,
        Func<AgentChatEvent, Task>? onEvent = null,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
        CancellationToken cancellationToken = default)
    {
        AgentDefinition? resolvedTarget = await ResolveChatTargetAsync(selectedTarget, cancellationToken);
        if (resolvedTarget is null)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["Selected chat target is not an available agent."]));
        }

        return await _agentChatTurnStrategy.ExecuteAsync(
            resolvedTarget,
            prompt,
            onEvent,
            onApprovalRequired,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Result<List<AgentChatEvent>, IApplicationError>> GetSelectedAgentSessionTranscriptAsync(
        AgentDefinition selectedTarget,
        CancellationToken cancellationToken = default)
    {
        AgentDefinition? agentDefinition = await ResolveChatTargetAsync(selectedTarget, cancellationToken);
        if (agentDefinition is null)
        {
            return Result.Failure<List<AgentChatEvent>, IApplicationError>(
                new InvalidOperationError(["Selected chat target is no longer available."]));
        }

        if (!_agentSessionCoordinator.ActiveAgentRuntime.HasValue)
        {
            return Result.Failure<List<AgentChatEvent>, IApplicationError>(
                new InvalidOperationError(["Agent chat requires an active session."]));
        }

        AgentRuntime activeRuntime = _agentSessionCoordinator.ActiveAgentRuntime.Value;
        AgentSessionRecord? sessionRecord = await _agentSessionRepository
            .GetAsync(activeRuntime.AgentRecordId, cancellationToken)
            .ConfigureAwait(false);
        if (sessionRecord is null || sessionRecord.AgentDefinitionId != agentDefinition.Id)
        {
            return Result.Failure<List<AgentChatEvent>, IApplicationError>(
                new InvalidOperationError(["The active session does not belong to the selected agent."]));
        }

        List<AgentTranscriptEntry> entries = await _agentTranscriptRepository
            .GetByAgentSessionIdAsync(sessionRecord.Id, cancellationToken)
            .ConfigureAwait(false);
        if (entries.Count == 0)
        {
            Result<IReadOnlyCollection<ChatMessage>, IApplicationError> legacyMessagesResult = await activeRuntime
                .GetMessages(cancellationToken)
                .ConfigureAwait(false);
            if (legacyMessagesResult.IsFailure)
            {
                return Result.Failure<List<AgentChatEvent>, IApplicationError>(legacyMessagesResult.Error);
            }

            Guid legacyRunId = Guid.Empty;
            long legacySequenceNumber = 0;
            foreach (ChatMessage chatMessage in legacyMessagesResult.Value)
            {
                MessageModel message = ConvertChatMessage(chatMessage);
                _agentTranscriptRepository.Create(new AgentTranscriptEntry
                {
                    AgentSessionRecordId = sessionRecord.Id,
                    RunId = legacyRunId,
                    SequenceNumber = ++legacySequenceNumber,
                    EntryKind = AgentTranscriptEntryKind.Message,
                    TimestampUtc = message.Timestamp,
                    IsUser = message.IsUser,
                    Content = message.Content,
                    AuthorLabel = message.AuthorLabel,
                });
            }

            if (legacySequenceNumber > 0)
            {
                await _agentTranscriptRepository.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                entries = await _agentTranscriptRepository
                    .GetByAgentSessionIdAsync(sessionRecord.Id, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        List<AgentChatEvent> transcript = [];
        foreach (AgentTranscriptEntry entry in entries)
        {
            if (entry.EntryKind == AgentTranscriptEntryKind.Message)
            {
                transcript.Add(new AgentChatMessageEvent(
                    entry.AgentSessionRecordId,
                    entry.RunId,
                    entry.SequenceNumber,
                    entry.TimestampUtc,
                    entry.IsUser ?? false,
                    entry.Content ?? string.Empty,
                    entry.AuthorLabel,
                    IsError: entry.IsError,
                    ErrorDetails: entry.ErrorDetails));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.ActivityJson))
            {
                return Result.Failure<List<AgentChatEvent>, IApplicationError>(
                    new InvalidOperationError(["A saved transcript activity is missing its payload."]));
            }

            IntermediateUpdate? activity = JsonSerializer.Deserialize<IntermediateUpdate>(entry.ActivityJson);
            if (activity is null)
            {
                return Result.Failure<List<AgentChatEvent>, IApplicationError>(
                    new InvalidOperationError(["A saved transcript activity could not be read."]));
            }

            transcript.Add(new AgentChatActivityEvent(
                entry.AgentSessionRecordId,
                entry.RunId,
                entry.SequenceNumber,
                entry.TimestampUtc,
                activity));
        }

        return Result.Success<List<AgentChatEvent>, IApplicationError>(transcript);
    }

    /// <inheritdoc />
    public async Task<Result<List<MessageModel>, IApplicationError>> GetSelectedAgentSessionMessagesAsync(
        AgentDefinition selectedTarget,
        CancellationToken cancellationToken = default)
    {
        Result<List<AgentChatEvent>, IApplicationError> transcriptResult =
            await GetSelectedAgentSessionTranscriptAsync(selectedTarget, cancellationToken).ConfigureAwait(false);
        if (transcriptResult.IsFailure)
        {
            return Result.Failure<List<MessageModel>, IApplicationError>(transcriptResult.Error);
        }

        List<MessageModel> messages = [];
        foreach (AgentChatMessageEvent messageEvent in transcriptResult.Value.OfType<AgentChatMessageEvent>())
        {
            messages.Add(new MessageModel(
                messageEvent.IsUser,
                messageEvent.Content,
                messageEvent.TimestampUtc,
                messageEvent.AuthorLabel)
            {
                IsError = messageEvent.IsError,
                ErrorDetails = messageEvent.ErrorDetails,
            });
        }

        return Result.Success<List<MessageModel>, IApplicationError>(messages);
    }

    private Task<AgentDefinition?> ResolveChatTargetAsync(AgentDefinition selectedTarget, CancellationToken cancellationToken)
        => _agentRepository.GetAsync(selectedTarget.Id, cancellationToken);

    private static MessageModel ConvertChatMessage(ChatMessage message)
    {
        string roleText = GetPropertyTextOrNull(message, "Role");
        bool isUser = string.Equals(roleText, "User", StringComparison.OrdinalIgnoreCase);
        string content = ExtractMessageText(message);

        string? authorLabel = GetPropertyTextOrNull(message, "AuthorName");
        if (string.IsNullOrWhiteSpace(authorLabel))
        {
            authorLabel = string.IsNullOrWhiteSpace(roleText) ? null : roleText;
        }

        return new MessageModel(isUser, content, DateTime.UtcNow, authorLabel);
    }

    private static string ExtractMessageText(object message)
    {
        string text = GetPropertyTextOrNull(message, "Text");
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        text = GetPropertyTextOrNull(message, "Content");
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        object? contentsValue = GetPropertyValue(message, "Contents");
        if (contentsValue is System.Collections.IEnumerable contents)
        {
            List<string> contentParts = [];
            foreach (object? contentItem in contents)
            {
                string contentText = contentItem?.ToString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(contentText))
                {
                    contentParts.Add(contentText);
                }
            }

            if (contentParts.Count > 0)
            {
                return string.Join(Environment.NewLine, contentParts);
            }
        }

        return message.ToString() ?? string.Empty;
    }

    private static string GetPropertyTextOrNull(object instance, string propertyName)
        => GetPropertyValue(instance, propertyName)?.ToString() ?? string.Empty;

    private static object? GetPropertyValue(object instance, string propertyName)
        => instance.GetType().GetProperty(propertyName)?.GetValue(instance);
}
