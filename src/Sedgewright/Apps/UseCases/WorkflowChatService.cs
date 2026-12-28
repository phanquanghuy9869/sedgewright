using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.UseCases;

/// <summary>
/// Resolves orchestration targets and executes their workflow turns.
/// </summary>
public sealed class WorkflowChatService(
    ISequentialOrchestrationRepository sequentialOrchestrationRepository,
    IConcurrentOrchestrationRepository concurrentOrchestrationRepository,
    IGroupChatOrchestrationRepository groupChatOrchestrationRepository,
    IMagenticOrchestrationRepository magenticOrchestrationRepository,
    IHandoffOrchestrationRepository handoffOrchestrationRepository,
    OrchestrationUseCases orchestrationUseCases) : IWorkflowChatService
{
    private readonly ISequentialOrchestrationRepository _sequentialOrchestrationRepository = sequentialOrchestrationRepository;
    private readonly IConcurrentOrchestrationRepository _concurrentOrchestrationRepository = concurrentOrchestrationRepository;
    private readonly IGroupChatOrchestrationRepository _groupChatOrchestrationRepository = groupChatOrchestrationRepository;
    private readonly IMagenticOrchestrationRepository _magenticOrchestrationRepository = magenticOrchestrationRepository;
    private readonly IHandoffOrchestrationRepository _handoffOrchestrationRepository = handoffOrchestrationRepository;
    private readonly OrchestrationUseCases _orchestrationUseCases = orchestrationUseCases;

    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> SendAsync(
        IOrchestration selectedTarget,
        string prompt,
        Func<IntermediateUpdate, Task>? onIntermediateUpdate = null,
        Func<List<MessageModel>, Task>? onFinalOutput = null,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
        CancellationToken cancellationToken = default)
    {
        IOrchestration? resolvedTarget = await ResolveChatTargetAsync(selectedTarget, cancellationToken);
        if (resolvedTarget is not null)
        {
            UnitResult<IApplicationError> result = await _orchestrationUseCases.Execute(
                resolvedTarget,
                prompt,
                onIntermediateUpdate,
                onFinalOutput,
                cancellationToken);

            return result;
        }

        return UnitResult.Failure<IApplicationError>(new InvalidOperationError(["Unsupported chat target."]));
    }

    private async Task<IOrchestration?> ResolveChatTargetAsync(IOrchestration selectedTarget, CancellationToken cancellationToken)
        => selectedTarget switch
        {
            SequentialOrchestration orchestration => await _sequentialOrchestrationRepository.GetAsync(orchestration.Id, cancellationToken),
            ConcurrentOrchestration orchestration => await _concurrentOrchestrationRepository.GetAsync(orchestration.Id, cancellationToken),
            GroupChatOrchestration orchestration => await _groupChatOrchestrationRepository.GetAsync(orchestration.Id, cancellationToken),
            MagenticOrchestration orchestration => await _magenticOrchestrationRepository.GetAsync(orchestration.Id, cancellationToken),
            HandoffOrchestration orchestration => await _handoffOrchestrationRepository.GetAsync(orchestration.Id, cancellationToken),
            _ => null,
        };
}
