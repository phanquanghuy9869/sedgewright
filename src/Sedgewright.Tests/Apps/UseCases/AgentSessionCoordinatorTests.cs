using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Apps.UseCases;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Tests.Apps.UseCases;

/// <summary>
/// Verifies persisted-session validation performed by the agent session coordinator.
/// </summary>
[TestFixture]
public sealed class AgentSessionCoordinatorTests
{
    /// <summary>
    /// Ensures a new session is not created when its agent definition has been removed.
    /// </summary>
    [Test]
    public async Task CreateNewAgentSessionAsync_ReturnsFailureWhenAgentDefinitionIsMissing()
    {
        AgentSessionCoordinator coordinator = new(
            new FakeAgentDefinitionRepository(null),
            new FakeAgentSessionRepository(null));
        AgentDefinition selectedAgent = new()
        {
            Id = 7,
            Name = "Missing agent",
            Description = "No longer persisted",
            Model = "test-model",
        };

        UnitResult<IApplicationError> result = await coordinator.CreateNewAgentSessionAsync(selectedAgent);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error.Messages, Does.Contain("The selected agent is no longer available."));
    }

    /// <summary>
    /// Ensures restoration reports a missing persisted session.
    /// </summary>
    [Test]
    public async Task RestoreAgentSessionAsync_ReturnsFailureWhenSessionIsMissing()
    {
        AgentSessionCoordinator coordinator = new(
            new FakeAgentDefinitionRepository(null),
            new FakeAgentSessionRepository(null));

        Result<AgentRuntime, IApplicationError> result = await coordinator.RestoreAgentSessionAsync(12, 7);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error.Messages, Does.Contain("The saved agent session is no longer available."));
    }

    /// <summary>
    /// Ensures restoration rejects a session that belongs to a different agent.
    /// </summary>
    [Test]
    public async Task RestoreAgentSessionAsync_ReturnsFailureWhenSessionBelongsToAnotherAgent()
    {
        AgentSessionRecord session = new()
        {
            Id = 12,
            AgentDefinitionId = 42,
            Summary = "Saved session",
            SerializedSessionJson = "{}",
        };
        AgentSessionCoordinator coordinator = new(
            new FakeAgentDefinitionRepository(null),
            new FakeAgentSessionRepository(session));

        Result<AgentRuntime, IApplicationError> result = await coordinator.RestoreAgentSessionAsync(12, 7);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error.Messages, Does.Contain("The saved session does not belong to the selected agent."));
    }

    private sealed class FakeAgentDefinitionRepository(AgentDefinition? agentDefinition)
        : IAgentDefinitionRepository
    {
        public Task<List<AgentDefinition>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new List<AgentDefinition>());

        public Task<AgentDefinition?> GetAsync(int id, CancellationToken cancellationToken = default)
            => Task.FromResult(agentDefinition);

        public Task<bool> NameExistsAsync(
            string name,
            int? excludeId = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<bool> HasReferencesAsync(int id, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public void Create(AgentDefinition definition)
        {
        }

        public void Update(AgentDefinition definition)
        {
        }

        public void Delete(AgentDefinition definition)
        {
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class FakeAgentSessionRepository(AgentSessionRecord? session)
        : IAgentSessionRepository
    {
        public Task<List<AgentSessionRecord>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new List<AgentSessionRecord>());

        public Task<AgentSessionRecord?> GetAsync(int id, CancellationToken cancellationToken = default)
            => Task.FromResult(session?.Id == id ? session : null);

        public void Create(AgentSessionRecord session)
        {
        }

        public void Update(AgentSessionRecord session)
        {
        }

        public void Delete(AgentSessionRecord session)
        {
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }
}
