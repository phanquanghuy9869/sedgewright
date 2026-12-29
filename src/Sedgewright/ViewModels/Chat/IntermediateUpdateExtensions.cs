using System;
using Sedgewright.Models;

namespace Sedgewright.ViewModels.Chat;

/// <summary>
/// Routes live intermediate updates to the transcript handlers that display them.
/// </summary>
internal static class IntermediateUpdateExtensions
{
    extension(IntermediateUpdate update)
    {
        /// <summary>
        /// Records the update on the live turn and calls the handlers that should display it.
        /// </summary>
        /// <param name="liveTurn">The turn that received the update.</param>
        /// <param name="canShowError">Whether an error may replace the current status text.</param>
        /// <param name="showError">Shows an error in the status text.</param>
        /// <param name="showStatus">Shows the progress status of the live turn.</param>
        /// <param name="appendReasoning">Appends provider reasoning to its streaming message.</param>
        /// <param name="appendText">Appends response text to its streaming message.</param>
        /// <param name="completeResponse">Marks the streaming messages of a response as finished.</param>
        /// <param name="addActivity">Adds an activity row.</param>
        /// <param name="replaceActivity">Replaces the first activity row with the second.</param>
        public void Apply(
            LiveChatTurn liveTurn,
            bool canShowError,
            Action<string> showError,
            Action<LiveChatTurn> showStatus,
            Action<IntermediateUpdate> appendReasoning,
            Action<IntermediateUpdate> appendText,
            Action<IntermediateUpdate> completeResponse,
            Action<IntermediateUpdate> addActivity,
            Action<IntermediateUpdate, IntermediateUpdate> replaceActivity)
        {
            switch (update.Kind)
            {
                case IntermediateUpdateKind.Usage:
                    liveTurn.RecordUsage(update);
                    return;
                case IntermediateUpdateKind.Reasoning:
                    appendReasoning(update);
                    return;
            }

            bool isTool = update.Kind is IntermediateUpdateKind.ToolCall or IntermediateUpdateKind.ToolResult;
            if (update.IsError && canShowError)
            {
                showError(isTool ? "Tool call failed." : update.Update);
                liveTurn.IsProgressBlocked = true;
            }

            if (update.Kind is IntermediateUpdateKind.RunCompleted
                or IntermediateUpdateKind.RunFailed
                or IntermediateUpdateKind.RunCanceled)
            {
                liveTurn.IsProgressBlocked = true;
            }

            if (isTool)
            {
                if (liveTurn.UpdateTool(update) is { } tool)
                {
                    if (tool.Previous is null)
                    {
                        addActivity(tool.Current);
                    }
                    else
                    {
                        replaceActivity(tool.Previous, tool.Current);
                    }

                    showStatus(liveTurn);
                }

                return;
            }

            if (liveTurn.ObserveProgress(update))
            {
                showStatus(liveTurn);
            }

            switch (update.Kind)
            {
                case IntermediateUpdateKind.Text:
                    appendText(update);
                    break;
                case IntermediateUpdateKind.ResponseCompleted:
                    completeResponse(update);
                    addActivity(update);
                    break;
                default:
                    addActivity(update);
                    break;
            }
        }
    }
}
