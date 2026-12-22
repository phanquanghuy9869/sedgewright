using System;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Owns the active agent runtime and coordinates persisted agent-session lifecycle operations.
/// </summary>
public interface IAgentSessionCoordinator : IAsyncDisposable
{
    /// <summary>
    /// Gets the active agent runtime, if one has been selected.
    /// </summary>
    Maybe<AgentRuntime> ActiveAgentRuntime { get; }

    /// <summary>
    /// Creates and activates a new persisted session for the supplied agent.
    /// </summary>
    Task<UnitResult<IApplicationError>> CreateNewAgentSessionAsync(
        AgentDefinition agentDefinition,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores and activates a persisted session for the supplied agent.
    /// </summary>
    Task<Result<AgentRuntime, IApplicationError>> RestoreAgentSessionAsync(
        int sessionId,
        int agentDefinitionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists the updated session state after an agent turn completes.
    /// </summary>
    Task<UnitResult<IApplicationError>> PersistActiveAgentSessionAsync(
        AgentRuntime runtime,
        CancellationToken cancellationToken = default);
}