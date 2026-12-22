using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Agents.AI;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Owns the active agent runtime and creates, restores, replaces, and disposes agent sessions.
/// </summary>
public sealed class AgentSessionCoordinator(
    IAgentDefinitionRepository agentDefinitionRepository,
    IAgentSessionRepository agentSessionRepository) : IAgentSessionCoordinator
{
    private readonly IAgentDefinitionRepository _agentDefinitionRepository = agentDefinitionRepository;
    private readonly IAgentSessionRepository _agentSessionRepository = agentSessionRepository;
    private readonly SemaphoreSlim _runtimeLock = new(1, 1);
    private AgentRuntime? _activeAgentRuntime;
    private bool _disposed;

    /// <inheritdoc />
    public Maybe<AgentRuntime> ActiveAgentRuntime => _activeAgentRuntime;

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> CreateNewAgentSessionAsync(
        AgentDefinition agentDefinition,
        CancellationToken cancellationToken = default)
    {
        AgentDefinition? currentDefinition = await _agentDefinitionRepository.GetAsync(
            agentDefinition.Id,
            cancellationToken);
        if (currentDefinition is null)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["The selected agent is no longer available."]));
        }

        Result<AgentRuntime, IApplicationError> buildResult = await AIAgent.From(currentDefinition, cancellationToken);
        if (buildResult.IsFailure)
        {
            return UnitResult.Failure<IApplicationError>(buildResult.Error);
        }

        AgentRuntime runtime = buildResult.Value;
        bool ownershipTransferred = false;
        try
        {
            JsonElement serializedSession = await runtime.Agent
                .SerializeSessionAsync(runtime.AgentSession, cancellationToken: cancellationToken);
            DateTime now = DateTime.UtcNow;
            AgentSessionRecord record = new()
            {
                AgentDefinitionId = currentDefinition.Id,
                Summary = $"Last used at {now:u}",
                SerializedSessionJson = serializedSession.GetRawText(),
                CreatedAtUtc = now,
                LastUsedAtUtc = now,
            };

            _agentSessionRepository.Create(record);
            await _agentSessionRepository.SaveChangesAsync(cancellationToken);
            runtime.SetAgentRecordId(record.Id);
            await ActivateRuntimeAsync(runtime);
            ownershipTransferred = true;
            return UnitResult.Success<IApplicationError>();
        }
        finally
        {
            if (!ownershipTransferred && !ReferenceEquals(_activeAgentRuntime, runtime))
            {
                await runtime.DisposeAsync();
            }
        }
    }

    /// <inheritdoc />
    public async Task<Result<AgentRuntime, IApplicationError>> RestoreAgentSessionAsync(
        int sessionId,
        int agentDefinitionId,
        CancellationToken cancellationToken = default)
    {
        AgentSessionRecord? sessionRecord = await _agentSessionRepository.GetAsync(sessionId, cancellationToken);
        if (sessionRecord is null)
        {
            return Result.Failure<AgentRuntime, IApplicationError>(
                new InvalidOperationError(["The saved agent session is no longer available."]));
        }

        if (sessionRecord.AgentDefinitionId != agentDefinitionId)
        {
            return Result.Failure<AgentRuntime, IApplicationError>(
                new InvalidOperationError(["The saved session does not belong to the selected agent."]));
        }

        AgentDefinition? agentDefinition = await _agentDefinitionRepository.GetAsync(
            sessionRecord.AgentDefinitionId,
            cancellationToken);
        if (agentDefinition is null)
        {
            return Result.Failure<AgentRuntime, IApplicationError>(
                new InvalidOperationError(["The agent definition for the saved session is no longer available."]));
        }

        Result<AgentRuntime, IApplicationError> buildResult = await AIAgent.From(agentDefinition, cancellationToken);
        if (buildResult.IsFailure)
        {
            return buildResult;
        }

        AgentRuntime runtime = buildResult.Value;
        bool ownershipTransferred = false;
        try
        {
            using JsonDocument serializedSession = JsonDocument.Parse(sessionRecord.SerializedSessionJson);
            AgentSession restoredSession = await runtime.Agent.DeserializeSessionAsync(
                serializedSession.RootElement,
                cancellationToken: cancellationToken);
            runtime.SetAgentRecordId(sessionRecord.Id);
            runtime.SetAgentSession(restoredSession);
            await ActivateRuntimeAsync(runtime);
            ownershipTransferred = true;
            return Result.Success<AgentRuntime, IApplicationError>(runtime);
        }
        finally
        {
            if (!ownershipTransferred && !ReferenceEquals(_activeAgentRuntime, runtime))
            {
                await runtime.DisposeAsync();
            }
        }
    }

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> PersistActiveAgentSessionAsync(
        AgentRuntime runtime,
        CancellationToken cancellationToken = default)
    {
        AgentSessionRecord? sessionRecord = await _agentSessionRepository
            .GetAsync(runtime.AgentRecordId, cancellationToken)
            .ConfigureAwait(false);
        if (sessionRecord is null)
        {
            return UnitResult.Failure<IApplicationError>(
                new InvalidOperationError(["Agent session is no longer available."]));
        }

        JsonElement serializedSession = await runtime.Agent
            .SerializeSessionAsync(runtime.AgentSession, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        sessionRecord.SerializedSessionJson = serializedSession.GetRawText();
        sessionRecord.LastUsedAtUtc = DateTime.UtcNow;

        _agentSessionRepository.Update(sessionRecord);
        await _agentSessionRepository.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return UnitResult.Success<IApplicationError>();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _runtimeLock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            AgentRuntime? runtime = _activeAgentRuntime;
            _activeAgentRuntime = null;

            if (runtime is not null)
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _runtimeLock.Release();
        }
    }

    private async Task ActivateRuntimeAsync(AgentRuntime runtime)
    {
        await _runtimeLock.WaitAsync().ConfigureAwait(false);

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (ReferenceEquals(_activeAgentRuntime, runtime))
            {
                return;
            }

            AgentRuntime? previousRuntime = _activeAgentRuntime;
            _activeAgentRuntime = runtime;

            if (previousRuntime is not null)
            {
                await previousRuntime.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _runtimeLock.Release();
        }
    }
}