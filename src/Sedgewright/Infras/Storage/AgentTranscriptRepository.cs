using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;

namespace Sedgewright.Infras.Storage;

/// <summary>
/// Persists and queries agent transcript entries.
/// </summary>
public sealed class AgentTranscriptRepository(SedgewrightDbContext dbContext) : IAgentTranscriptRepository
{
    private readonly SedgewrightDbContext _dbContext = dbContext;

    /// <inheritdoc />
    public Task<List<AgentTranscriptEntry>> GetByAgentSessionIdAsync(
        int agentSessionId,
        CancellationToken cancellationToken = default)
        => _dbContext.AgentTranscriptEntries
            .AsNoTracking()
            .Where(entry => entry.AgentSessionRecordId == agentSessionId)
            .OrderBy(entry => entry.Id)
            .ToListAsync(cancellationToken);

    /// <inheritdoc />
    public void Create(AgentTranscriptEntry entry)
        => _dbContext.AgentTranscriptEntries.Add(entry);

    /// <inheritdoc />
    public void Update(AgentTranscriptEntry entry)
        => _dbContext.AgentTranscriptEntries.Update(entry);

    /// <inheritdoc />
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => _dbContext.SaveChangesAsync(cancellationToken);
}
