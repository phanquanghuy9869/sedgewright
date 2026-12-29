using System;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Runs chat turns for orchestration targets.
/// </summary>
public sealed class WorkflowChatTurnStrategy(IWorkflowChatService workflowChatService) : IChatTurnStrategy
{
    private readonly IWorkflowChatService _workflowChatService = workflowChatService;

    /// <inheritdoc />
    public bool CanRun(IChatTarget target) => target is IOrchestration;

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> RunAsync(
        IChatTarget target,
        string targetLabel,
        string prompt,
        IChatTurnCallbacks callbacks,
        CancellationToken cancellationToken = default)
    {
        if (target is not IOrchestration orchestration)
        {
            return UnitResult.Failure<IApplicationError>(new InvalidOperationError(["Unsupported chat target."]));
        }

        // Workflows do not report the start of a turn themselves.
        await callbacks.AddUserMessageAsync(new MessageModel(true, prompt, DateTime.UtcNow));
        await callbacks.ApplyUpdateAsync(
            new IntermediateUpdate(targetLabel, "Turn started.", false, IntermediateUpdateKind.RunStarted));

        return await _workflowChatService.SendAsync(
            orchestration,
            prompt,
            onIntermediateUpdate: callbacks.ApplyUpdateAsync,
            onFinalOutput: callbacks.ApplyRepliesAsync,
            onApprovalRequired: callbacks.RequestApprovalAsync,
            cancellationToken: cancellationToken);
    }
}
