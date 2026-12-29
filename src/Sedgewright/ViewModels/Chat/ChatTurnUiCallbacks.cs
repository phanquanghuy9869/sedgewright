using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Models;

namespace Sedgewright.ViewModels.Chat;

/// <summary>
/// Forwards the callbacks of one chat turn to the UI handlers bound to that turn.
/// </summary>
internal sealed class ChatTurnUiCallbacks(
    Func<MessageModel, Task> addUserMessage,
    Func<IntermediateUpdate, Task> applyUpdate,
    Func<List<MessageModel>, Task> applyReplies,
    Func<ToolApprovalRequestModel, Task<bool>> requestApproval) : IChatTurnCallbacks
{
    /// <summary>
    /// Gets whether the strategy already reported that the turn failed.
    /// </summary>
    internal bool FailureReported { get; private set; }

    /// <inheritdoc />
    public Task AddUserMessageAsync(MessageModel message) => addUserMessage(message);

    /// <inheritdoc />
    public Task ApplyUpdateAsync(IntermediateUpdate update)
    {
        FailureReported |= update.Kind == IntermediateUpdateKind.RunFailed;
        return applyUpdate(update);
    }

    /// <inheritdoc />
    public Task ApplyRepliesAsync(List<MessageModel> messages) => applyReplies(messages);

    /// <inheritdoc />
    public Task<bool> RequestApprovalAsync(ToolApprovalRequestModel request) => requestApproval(request);
}
