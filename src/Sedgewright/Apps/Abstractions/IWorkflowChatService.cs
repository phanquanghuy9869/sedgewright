using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Runs orchestration chat turns.
/// </summary>
public interface IWorkflowChatService
{
    /// <summary>
    /// Resolves the selected orchestration and executes its workflow pipeline.
    /// </summary>
    Task<UnitResult<IApplicationError>> SendAsync(
        IOrchestration selectedTarget,
        string prompt,
        Func<IntermediateUpdate, Task>? onIntermediateUpdate = null,
        Func<List<MessageModel>, Task>? onFinalOutput = null,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
        CancellationToken cancellationToken = default);
}
