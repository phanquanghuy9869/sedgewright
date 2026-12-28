using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GitHub.Copilot;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sedgewright.Infras.MAF;

/// <summary>
/// Translates the events of a single workflow run into intermediate updates.
/// </summary>
/// <param name="onIntermediateUpdate">The update callback, when the caller observes progress.</param>
/// <param name="executorDisplayNames">
/// Agent labels keyed by executor identifier. When supplied, only these executors are reported as agent steps.
/// </param>
/// <param name="tracksHandoffs">Whether handoff tool calls describe agent routing.</param>
public sealed class WorkflowActivityPublisher(
    Func<IntermediateUpdate, Task>? onIntermediateUpdate,
    IReadOnlyDictionary<string, string>? executorDisplayNames = null,
    bool tracksHandoffs = false)
{
    private readonly HashSet<string> _workingExecutorIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _handoffCallIds = new(StringComparer.Ordinal);
    private (string Source, string? Reason)? _pendingHandoff;

    /// <summary>
    /// Publishes the activity described by a progress event.
    /// </summary>
    /// <param name="workflowEvent">The workflow event.</param>
    /// <returns><see langword="true"/> when the event is a progress event that needs no further handling.</returns>
    public async Task<bool> TryPublishAsync(WorkflowEvent workflowEvent)
    {
        switch (workflowEvent)
        {
            case AgentResponseUpdateEvent responseEvent:
                await PublishResponseUpdateAsync(responseEvent).ConfigureAwait(false);
                return true;
            case ExecutorInvokedEvent invokedEvent:
                await PublishStartAsync(invokedEvent).ConfigureAwait(false);
                return true;
            case ExecutorCompletedEvent completedEvent:
                await PublishCompletionAsync(completedEvent.ExecutorId).ConfigureAwait(false);
                return true;
            case WorkflowWarningEvent warningEvent:
                await PublishAsync(new IntermediateUpdate(
                    "Workflow",
                    warningEvent.Data as string ?? "The workflow reported a warning.",
                    false,
                    IntermediateUpdateKind.Warning)).ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Publishes an executor failure.
    /// </summary>
    /// <param name="failedEvent">The failure event.</param>
    public Task PublishFailureAsync(ExecutorFailedEvent failedEvent)
        => PublishAsync(new IntermediateUpdate(
            ResolveName(failedEvent.ExecutorId),
            "Execution failed.",
            true,
            IntermediateUpdateKind.ExecutorFailed,
            failedEvent.ExecutorId,
            Details: failedEvent.Data?.ToString() ?? "No diagnostic details were supplied."));

    private async Task PublishStartAsync(ExecutorInvokedEvent invokedEvent)
    {
        string executorId = invokedEvent.ExecutorId;
        if (executorDisplayNames is not null)
        {
            // Agents buffer incoming messages in separate invocations before they are asked to take a turn.
            if (!executorDisplayNames.ContainsKey(executorId) || invokedEvent.Data is ChatMessage or IEnumerable<ChatMessage>)
            {
                return;
            }
        }

        _workingExecutorIds.Add(executorId);
        string name = ResolveName(executorId);
        if (_pendingHandoff is (string source, var reason))
        {
            _pendingHandoff = null;
            await PublishAsync(new IntermediateUpdate(
                name,
                $"{source} handed off to {name}.",
                false,
                IntermediateUpdateKind.Handoff,
                executorId,
                Details: reason is null ? null : $"Reason: {reason}",
                PayloadPreview: reason)).ConfigureAwait(false);
        }

        await PublishAsync(new IntermediateUpdate(
            name,
            "Started working.",
            false,
            IntermediateUpdateKind.ExecutorStarted,
            executorId)).ConfigureAwait(false);
    }

    private Task PublishCompletionAsync(string executorId)
        => _workingExecutorIds.Remove(executorId)
            ? PublishAsync(new IntermediateUpdate(
                ResolveName(executorId),
                "Completed.",
                false,
                IntermediateUpdateKind.ExecutorCompleted,
                executorId))
            : Task.CompletedTask;

    private async Task PublishResponseUpdateAsync(AgentResponseUpdateEvent responseEvent)
    {
        AgentResponseUpdate update = responseEvent.Update;
        string executorId = responseEvent.ExecutorId;
        string source = string.IsNullOrWhiteSpace(update.AuthorName) ? ResolveName(executorId) : update.AuthorName;

        foreach (AIContent content in update.Contents)
        {
            if (content is TextContent textContent)
            {
                if (!string.IsNullOrEmpty(textContent.Text))
                {
                    await PublishAsync(new IntermediateUpdate(
                        source,
                        textContent.Text,
                        false,
                        ExecutorId: executorId,
                        ResponseId: update.ResponseId,
                        MessageId: update.MessageId)).ConfigureAwait(false);
                }

                continue;
            }

            if (tracksHandoffs
                && content is FunctionCallContent call
                && call.Name.StartsWith(HandoffWorkflowBuilder.FunctionPrefix, StringComparison.Ordinal))
            {
                // The target is only known once it starts, so the activity is published then.
                _handoffCallIds.Add(call.CallId);
                string? reason = call.Arguments?.TryGetValue("reasonForHandoff", out object? value) == true
                    ? value?.ToString()
                    : null;
                _pendingHandoff = (source, string.IsNullOrWhiteSpace(reason) ? null : reason);
                continue;
            }

            if ((content is FunctionResultContent result && _handoffCallIds.Contains(result.CallId))
                || content.RawRepresentation is AssistantMessageEvent)
            {
                continue;
            }

            IntermediateUpdate? activity = content.ToActivityUpdate(source, executorId, update.ResponseId, update.MessageId);
            if (activity is { Kind: not IntermediateUpdateKind.Usage and not IntermediateUpdateKind.ApprovalRequested })
            {
                await PublishAsync(activity).ConfigureAwait(false);
            }
        }

        if (update.FinishReason is not null)
        {
            await PublishAsync(new IntermediateUpdate(
                source,
                "Agent response finished.",
                false,
                IntermediateUpdateKind.ResponseCompleted,
                executorId,
                update.ResponseId,
                update.MessageId,
                Details: $"Finish reason: {update.FinishReason}")).ConfigureAwait(false);
        }
    }

    private string ResolveName(string executorId)
        => WorkflowExtensions.ResolveMagenticExecutorName(executorDisplayNames, executorId);

    private Task PublishAsync(IntermediateUpdate update)
        => onIntermediateUpdate?.Invoke(update) ?? Task.CompletedTask;
}
