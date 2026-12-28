using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sedgewright.Entities;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Reads and writes durable agent transcript entries.
/// </summary>
public interface IAgentTranscriptRepository
{
    /// <summary>
    /// Gets one agent session's transcript in insertion order.
    /// </summary>
    Task<List<AgentTranscriptEntry>> GetByAgentSessionIdAsync(
        int agentSessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a transcript entry.
    /// </summary>
    void Create(AgentTranscriptEntry entry);

    /// <summary>
    /// Updates a transcript entry.
    /// </summary>
    void Update(AgentTranscriptEntry entry);

    /// <summary>
    /// Saves pending transcript changes.
    /// </summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
