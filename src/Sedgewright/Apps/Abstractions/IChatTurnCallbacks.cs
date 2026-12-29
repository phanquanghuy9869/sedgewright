using System.Collections.Generic;
using System.Threading.Tasks;
using Sedgewright.Models;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Receives what happens during one chat turn.
/// </summary>
public interface IChatTurnCallbacks
{
    /// <summary>
    /// Adds the message the user sent to start the turn.
    /// </summary>
    Task AddUserMessageAsync(MessageModel message);

    /// <summary>
    /// Applies a live update. A strategy that reports a <see cref="IntermediateUpdateKind.RunFailed"/> update
    /// must also report the matching error message through <see cref="ApplyRepliesAsync"/>.
    /// </summary>
    Task ApplyUpdateAsync(IntermediateUpdate update);

    /// <summary>
    /// Applies completed response messages.
    /// </summary>
    Task ApplyRepliesAsync(List<MessageModel> messages);

    /// <summary>
    /// Asks the user to approve a tool call.
    /// </summary>
    /// <returns>Whether the user approved the call.</returns>
    Task<bool> RequestApprovalAsync(ToolApprovalRequestModel request);
}
