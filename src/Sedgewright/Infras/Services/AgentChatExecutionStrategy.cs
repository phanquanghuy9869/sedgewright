
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;

namespace Sedgewright.Infras.Services;

/// <summary>
/// Streams a single agent chat turn using the Microsoft Agent Framework.
/// </summary>
public sealed class AgentChatExecutionStrategy(ILogger<AgentChatExecutionStrategy> logger) : IAgentChatExecutionStrategy
{
    /// <inheritdoc />
    public async Task<UnitResult<IApplicationError>> Execute(
        AIAgent agent,
        AgentSession session,
        int agentSessionId,
        Guid runId,
        List<ChatMessage> messages,
        Func<AgentChatEvent, Task>? onEvent = null,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
        CancellationToken cancellationToken = default)
    {
        List<string> chunks = [];
        List<ChatMessage> nextMessages = messages;
        string source = agent.Name ?? "Unknown Agent";

        try
        {
            AgentRunResult runResult;

            while (true)
            {
                runResult = await RunAgentTurnAsync(
                    agent,
                    session,
                    agentSessionId,
                    runId,
                    nextMessages,
                    chunks,
                    source,
                    onEvent,
                    cancellationToken).ConfigureAwait(false);

                if (runResult.ApprovalRequests.Count > 0)
                {
                    nextMessages = await CreateApprovalResponsesAsync(
                        runResult.ApprovalRequests,
                        onApprovalRequired,
                        source,
                        agentSessionId,
                        runId,
                        onEvent,
                        logger).ConfigureAwait(false);
                    continue;
                }
                break;
            }

            await PublishCompletedTurnAsync(
                runResult.LastUpdate,
                chunks,
                agent,
                source,
                agentSessionId,
                runId,
                onEvent).ConfigureAwait(false);
            return UnitResult.Success<IApplicationError>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return UnitResult.Failure<IApplicationError>(new ExceptionError([exception.Message], exception));
        }
    }

    private static async Task<AgentRunResult> RunAgentTurnAsync(
        AIAgent agent,
        AgentSession session,
        int agentSessionId,
        Guid runId,
        List<ChatMessage> messages,
        List<string> chunks,
        string source,
        Func<AgentChatEvent, Task>? onEvent,
        CancellationToken cancellationToken)
    {
        AgentResponseUpdate? lastUpdate = null;
        List<ToolApprovalRequestContent> approvalRequests = [];
        await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(messages, session, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            lastUpdate = update;

            foreach (AIContent content in update.Contents)
            {
                if (content is ToolApprovalRequestContent approvalRequest)
                {
                    approvalRequests.Add(approvalRequest);
                    continue;
                }

                if (content is TextContent textContent)
                {
                    if (string.IsNullOrEmpty(textContent.Text))
                    {
                        continue;
                    }

                    chunks.Add(textContent.Text);

                    if (onEvent is not null)
                    {
                        await onEvent(new AgentChatActivityEvent(
                            agentSessionId,
                            runId,
                            0,
                            DateTime.UtcNow,
                            new IntermediateUpdate(
                                source,
                                textContent.Text,
                                false,
                                ExecutorId: update.AgentId,
                                ResponseId: update.ResponseId,
                                MessageId: update.MessageId))).ConfigureAwait(false);
                    }

                    continue;
                }

                IntermediateUpdate? activityUpdate = content.ToActivityUpdate(
                    source,
                    update.AgentId,
                    update.ResponseId,
                    update.MessageId);
                if (activityUpdate is not null && onEvent is not null)
                {
                    await onEvent(new AgentChatActivityEvent(
                        agentSessionId,
                        runId,
                        0,
                        DateTime.UtcNow,
                        activityUpdate)).ConfigureAwait(false);
                }
            }
        }

        return new AgentRunResult(lastUpdate, approvalRequests);
    }

    private static async Task<List<ChatMessage>> CreateApprovalResponsesAsync(
        List<ToolApprovalRequestContent> approvalRequests,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired,
        string source,
        int agentSessionId,
        Guid runId,
        Func<AgentChatEvent, Task>? onEvent,
        ILogger logger)
    {
        List<ChatMessage> responses = [];

        foreach (ToolApprovalRequestContent approvalRequest in approvalRequests)
        {
            ToolApprovalRequestModel approvalModel = ToolApprovalRequestModel.From(approvalRequest);
            logger.LogInformation(
                "Tool approval requested for {ToolName}; request {RequestId}, call {CallId}.",
                approvalModel.ToolName,
                approvalModel.RequestId,
                approvalModel.CallId);
            // Temporarily bypass real user approval; the callback flow can be restored when needed.
            // bool isApproved = onApprovalRequired is null
            //     ? true
            //     : await onApprovalRequired(approvalModel).ConfigureAwait(false);
            bool isApproved = true;
            logger.LogInformation(
                "Tool approval decision for {ToolName}; request {RequestId}, call {CallId}: {IsApproved}.",
                approvalModel.ToolName,
                approvalModel.RequestId,
                approvalModel.CallId,
                isApproved);

            if (onEvent is not null)
            {
                await onEvent(new AgentChatActivityEvent(
                    agentSessionId,
                    runId,
                    0,
                    DateTime.UtcNow,
                    new IntermediateUpdate(
                        source,
                        $"{approvalModel.ToolName} was automatically approved.",
                        false,
                        IntermediateUpdateKind.ApprovalAutoApproved,
                        CallId: approvalModel.CallId))).ConfigureAwait(false);
            }

            responses.Add(new ChatMessage(ChatRole.User, [approvalRequest.CreateResponse(isApproved)]));
        }

        return responses;
    }

    private static async Task PublishCompletedTurnAsync(
        AgentResponseUpdate? lastUpdate,
        List<string> chunks,
        AIAgent agent,
        string source,
        int agentSessionId,
        Guid runId,
        Func<AgentChatEvent, Task>? onEvent)
    {
        string aggregatedText = string.Concat(chunks);
        if (onEvent is not null)
        {
            await onEvent(new AgentChatMessageEvent(
                agentSessionId,
                runId,
                0,
                DateTime.UtcNow,
                false,
                aggregatedText,
                agent.Name)).ConfigureAwait(false);
        }

        if (lastUpdate is not null && onEvent is not null)
        {
            string? finishReason = lastUpdate.FinishReason?.ToString();
            await onEvent(new AgentChatActivityEvent(
                agentSessionId,
                runId,
                0,
                DateTime.UtcNow,
                new IntermediateUpdate(
                    source,
                    "Agent response finished.",
                    false,
                    IntermediateUpdateKind.ResponseCompleted,
                    lastUpdate.AgentId,
                    lastUpdate.ResponseId,
                    lastUpdate.MessageId,
                    Details: string.IsNullOrWhiteSpace(finishReason) ? null : $"Finish reason: {finishReason}"))).ConfigureAwait(false);
        }
    }

    private sealed record AgentRunResult(
        AgentResponseUpdate? LastUpdate,
        List<ToolApprovalRequestContent> ApprovalRequests);
}
