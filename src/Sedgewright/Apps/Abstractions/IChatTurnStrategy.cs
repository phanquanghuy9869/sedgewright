using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Runs a chat turn for one kind of chat target.
/// </summary>
public interface IChatTurnStrategy
{
    /// <summary>
    /// Gets whether this strategy supports the target.
    /// </summary>
    bool CanRun(IChatTarget target);

    /// <summary>
    /// Runs one turn and reports its progress to <paramref name="callbacks"/>.
    /// </summary>
    /// <param name="target">A target accepted by <see cref="CanRun"/>.</param>
    /// <param name="targetLabel">The display label of the target.</param>
    /// <param name="prompt">The prompt sent by the user.</param>
    /// <param name="callbacks">Receives what happens during the turn.</param>
    /// <param name="cancellationToken">Cancels the turn.</param>
    Task<UnitResult<IApplicationError>> RunAsync(
        IChatTarget target,
        string targetLabel,
        string prompt,
        IChatTurnCallbacks callbacks,
        CancellationToken cancellationToken = default);
}
