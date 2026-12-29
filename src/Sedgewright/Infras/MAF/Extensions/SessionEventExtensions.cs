using System;
using GitHub.Copilot;
using Sedgewright.Models;

namespace Sedgewright.Infras.MAF.Extensions;

internal static class SessionEventExtensions
{
    extension(SessionEvent copilotEvent)
    {
        internal IntermediateUpdate? ToActivityUpdate(
            string source,
            string? executorId = null,
            string? responseId = null,
            string? messageId = null)
        {
            switch (copilotEvent)
            {
                case SubagentSelectedEvent selectedEvent:
                    return new IntermediateUpdate(
                        source,
                        $"{selectedEvent.Data.AgentDisplayName} was selected.",
                        false,
                        IntermediateUpdateKind.SubagentStarted,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(selectedEvent));

                case SubagentStartedEvent startedEvent:
                    return new IntermediateUpdate(
                        source,
                        $"{startedEvent.Data.AgentDisplayName} started working.",
                        false,
                        IntermediateUpdateKind.SubagentStarted,
                        executorId,
                        responseId,
                        messageId,
                        CallId: startedEvent.Data.ToolCallId,
                        Details: FormatCopilotEventDetails(
                            startedEvent,
                            $"Model: {startedEvent.Data.Model}{Environment.NewLine}Description: {startedEvent.Data.AgentDescription}"));

                case SubagentCompletedEvent completedEvent:
                    return new IntermediateUpdate(
                        source,
                        $"{completedEvent.Data.AgentDisplayName} completed.",
                        false,
                        IntermediateUpdateKind.SubagentCompleted,
                        executorId,
                        responseId,
                        messageId,
                        CallId: completedEvent.Data.ToolCallId,
                        Details: FormatCopilotEventDetails(
                            completedEvent,
                            $"Model: {completedEvent.Data.Model}{Environment.NewLine}Tool calls: {completedEvent.Data.TotalToolCalls}{Environment.NewLine}Total tokens: {completedEvent.Data.TotalTokens}{Environment.NewLine}Duration: {completedEvent.Data.Duration}"));

                case SubagentFailedEvent failedEvent:
                    return new IntermediateUpdate(
                        source,
                        $"{failedEvent.Data.AgentDisplayName} failed.",
                        true,
                        IntermediateUpdateKind.SubagentFailed,
                        executorId,
                        responseId,
                        messageId,
                        CallId: failedEvent.Data.ToolCallId,
                        Details: FormatCopilotEventDetails(failedEvent, $"Error: {failedEvent.Data.Error}"));

                case SkillInvokedEvent skillEvent:
                    return new IntermediateUpdate(
                        source,
                        $"Using skill {skillEvent.Data.Name}.",
                        false,
                        IntermediateUpdateKind.SkillInvoked,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(
                            skillEvent,
                            $"Description: {skillEvent.Data.Description}{Environment.NewLine}Path: {skillEvent.Data.Path}"));

                case AssistantReasoningDeltaEvent reasoningEvent when !string.IsNullOrEmpty(reasoningEvent.Data.DeltaContent):
                    return new IntermediateUpdate(
                        source,
                        reasoningEvent.Data.DeltaContent,
                        false,
                        IntermediateUpdateKind.Reasoning,
                        executorId,
                        responseId,
                        reasoningEvent.Data.ReasoningId);

                case AssistantIntentEvent intentEvent:
                    return new IntermediateUpdate(
                        source,
                        intentEvent.Data.Intent,
                        false,
                        IntermediateUpdateKind.Progress,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(intentEvent, "Assistant intent"));

                case SessionInfoEvent infoEvent:
                    string infoDetails = $"Category: {infoEvent.Data.InfoType}";
                    if (!string.IsNullOrWhiteSpace(infoEvent.Data.Tip))
                    {
                        infoDetails = $"{infoDetails}{Environment.NewLine}Tip: {infoEvent.Data.Tip}";
                    }

                    return new IntermediateUpdate(
                        source,
                        infoEvent.Data.Message,
                        false,
                        IntermediateUpdateKind.OtherContent,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(infoEvent, infoDetails));

                case SessionWarningEvent warningEvent:
                    return new IntermediateUpdate(
                        source,
                        warningEvent.Data.Message,
                        false,
                        IntermediateUpdateKind.Warning,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(warningEvent, $"Warning type: {warningEvent.Data.WarningType}"));

                case SessionModelChangeEvent modelChangeEvent:
                    string modelChange = string.IsNullOrWhiteSpace(modelChangeEvent.Data.PreviousModel)
                        ? $"Copilot model changed to {modelChangeEvent.Data.NewModel}."
                        : $"Copilot model changed from {modelChangeEvent.Data.PreviousModel} to {modelChangeEvent.Data.NewModel}.";
                    string? modelChangeDetails = string.IsNullOrWhiteSpace(modelChangeEvent.Data.Cause)
                        ? null
                        : $"Cause: {modelChangeEvent.Data.Cause}";

                    return new IntermediateUpdate(
                        source,
                        modelChange,
                        false,
                        IntermediateUpdateKind.OtherContent,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(modelChangeEvent, modelChangeDetails));

                case SessionPlanChangedEvent planChangedEvent:
                    string planOperation = planChangedEvent.Data.Operation.ToString().ToLowerInvariant();
                    return new IntermediateUpdate(
                        source,
                        $"Copilot plan {planOperation}.",
                        false,
                        IntermediateUpdateKind.OtherContent,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(planChangedEvent, $"Operation: {planOperation}"))
                    {
                        LiveStatus = "Updating the plan...",
                    };

                case SessionWorkspaceFileChangedEvent workspaceFileChangedEvent:
                    string fileOperation = workspaceFileChangedEvent.Data.Operation.ToString().ToLowerInvariant();
                    return new IntermediateUpdate(
                        source,
                        $"Workspace file {fileOperation}: {workspaceFileChangedEvent.Data.Path}",
                        false,
                        IntermediateUpdateKind.OtherContent,
                        executorId,
                        responseId,
                        messageId,
                        Details: FormatCopilotEventDetails(workspaceFileChangedEvent));

                // case AssistantMessageEvent assistantMessage when !string.IsNullOrWhiteSpace(assistantMessage.Data.MessageId):
                //     return new IntermediateUpdate(
                //         source,
                //         "Copilot assistant response completed.",
                //         false,
                //         IntermediateUpdateKind.OtherContent,
                //         executorId,
                //         responseId,
                //         messageId,
                //         Details: FormatCopilotEventDetails(
                //             assistantMessage,
                //             $"Message ID: {assistantMessage.Data.MessageId}"));

                default:
                    return null;
            }
        }
    }

    private static string FormatCopilotEventDetails(SessionEvent copilotEvent, string? payloadDetails = null)
    {
        string details = $"Event type: {copilotEvent.Type}";
        if (copilotEvent.Id != Guid.Empty)
        {
            details = $"{details}{Environment.NewLine}Event ID: {copilotEvent.Id}";
        }

        if (copilotEvent.Timestamp != default)
        {
            details = $"{details}{Environment.NewLine}Timestamp: {copilotEvent.Timestamp:O}";
        }

        if (!string.IsNullOrWhiteSpace(payloadDetails))
        {
            details = $"{details}{Environment.NewLine}{payloadDetails}";
        }

        return details;
    }
}
