using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Coordinates persisted chat selection and agent-session lifecycle operations.
/// </summary>
public sealed class ChatSessionService(
    ISharedState sharedState,
    IChatTargetCatalogService targetCatalogService,
    IAgentSessionCoordinator agentSessionCoordinator,
    IAgentSessionRepository agentSessionRepository) : IChatSessionService
{
    private readonly ISharedState _sharedState = sharedState;
    private readonly IChatTargetCatalogService _targetCatalogService = targetCatalogService;
    private readonly IAgentSessionCoordinator _agentSessionCoordinator = agentSessionCoordinator;
    private readonly IAgentSessionRepository _agentSessionRepository = agentSessionRepository;

    /// <inheritdoc />
    public async Task<Result<IChatTarget?, IApplicationError>> RestoreLastTargetAsync(
        CancellationToken cancellationToken = default)
    {
        ApplicationSettings? settings = _sharedState.ApplicationSettings;
        if (settings is null)
        {
            return Result.Failure<IChatTarget?, IApplicationError>(
                new InvalidOperationError(["Application settings have not been loaded."]));
        }

        if (settings.LastChatTargetType is null && settings.LastChatTargetId is null)
        {
            return Result.Success<IChatTarget?, IApplicationError>(null);
        }

        if (settings.LastChatTargetType is null || settings.LastChatTargetId is null)
        {
            return Result.Failure<IChatTarget?, IApplicationError>(
                new InvalidOperationError(["The saved chat target identity is incomplete."]));
        }

        ChatTargetIdentity savedIdentity = new(settings.LastChatTargetType.Value, settings.LastChatTargetId.Value);
        System.Collections.Generic.IReadOnlyList<IChatTarget> targets = await _targetCatalogService
            .GetTargetsAsync(cancellationToken);
        IChatTarget? target = targets.FirstOrDefault(savedIdentity.Matches);
        if (target is null)
        {
            return Result.Failure<IChatTarget?, IApplicationError>(
                new InvalidOperationError(["The previously selected chat target is no longer available."]));
        }

        if (target is AgentDefinition agentDefinition)
        {
            if (settings.LastAgentSessionId is not int sessionId)
            {
                return Result.Failure<IChatTarget?, IApplicationError>(
                    new InvalidOperationError(["The previously selected agent has no saved session to resume."]));
            }

            Result<AgentRuntime, IApplicationError> restoreResult = await _agentSessionCoordinator.RestoreAgentSessionAsync(
                sessionId,
                agentDefinition.Id,
                cancellationToken);
            if (restoreResult.IsFailure)
            {
                return Result.Failure<IChatTarget?, IApplicationError>(restoreResult.Error);
            }
        }

        return Result.Success<IChatTarget?, IApplicationError>(target);
    }

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> SaveLastTargetAsync(
        IChatTarget? target,
        CancellationToken cancellationToken = default)
    {
        ApplicationSettings? currentSettings = _sharedState.ApplicationSettings;
        if (currentSettings is null)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["Application settings have not been loaded."]));
        }

        ChatTargetIdentity? identity = target is null ? null : ChatTargetIdentity.From(target);
        int? sessionId = null;
        if (target is AgentDefinition agentDefinition)
        {
            Maybe<AgentRuntime> activeRuntime = _agentSessionCoordinator.ActiveAgentRuntime;
            if (!activeRuntime.HasValue || activeRuntime.Value.AgentRecordId == 0)
            {
                return UnitResult.Failure<IApplicationError>(
                    new InvalidOperationError(["The selected agent has no active persisted session."]));
            }

            sessionId = activeRuntime.Value.AgentRecordId;
            AgentSessionRecord? activeSession = await _agentSessionRepository.GetAsync(sessionId.Value, cancellationToken);
            if (activeSession is null || activeSession.AgentDefinitionId != agentDefinition.Id)
            {
                return UnitResult.Failure<IApplicationError>(
                    new InvalidOperationError(["The active session does not belong to the selected agent."]));
            }
        }

        ApplicationSettings updatedSettings = new()
        {
            Id = currentSettings.Id,
            DefaultWorkingDirectory = currentSettings.DefaultWorkingDirectory,
            ThemeMode = currentSettings.ThemeMode,
            LastChatTargetType = identity?.TargetType,
            LastChatTargetId = identity?.Id,
            LastAgentSessionId = sessionId,
        };

        await _sharedState.SaveApplicationSettingsAsync(updatedSettings, cancellationToken);
        return UnitResult.Success<IApplicationError>();
    }
}
