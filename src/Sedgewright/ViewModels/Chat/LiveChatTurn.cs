using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Sedgewright.Models;

namespace Sedgewright.ViewModels.Chat;

/// <summary>
/// Tracks tool rows, progress, and reported usage for one live agent or orchestration turn.
/// This state is only used for display; it does not change the saved transcript.
/// </summary>
/// <param name="runningStatus">The fallback composer status when there is no more specific progress.</param>
internal sealed class LiveChatTurn(string runningStatus)
{
    // Keep calls for the whole turn so trimmed timeline rows still count in the summary.
    private readonly Dictionary<(SourceKey Source, string CallId), ToolRow> _tools = [];

    // Store display labels for executors still working, including overlapping workflow steps.
    private readonly Dictionary<SourceKey, string> _activeExecutors = [];

    // Keep the latest token snapshot for each executor response, not a sum of repeated reports.
    private readonly Dictionary<(SourceKey Source, string ResponseId), TokenUsage> _usage = [];

    // The fallback status used when a more specific phase is cleared.
    private readonly string _runningStatus = runningStatus;

    // Keep the latest report without a response ID and the number seen. Only a single
    // unkeyed report is usable, and only when there are no keyed reports.
    private int _unkeyedUsageCount;
    private TokenUsage _unkeyedUsage;

    // The current turn-wide phase, separate from the status of any individual tool or executor.
    private string _phase = runningStatus;
    private bool _preferPhase;

    /// <summary>
    /// Prevents ordinary progress from replacing cancellation, error, or terminal feedback.
    /// </summary>
    internal bool IsProgressBlocked { get; set; }

    /// <summary>
    /// Prefers a pending tool, then an explicit phase or active executor, over the fallback status.
    /// </summary>
    internal string Status
        => _tools.Values.LastOrDefault(tool => IsPendingTool(tool.Activity)) is ToolRow pendingTool
            ? $"Running {pendingTool.Activity.ToolName ?? "a tool"}..."
            : _preferPhase || _activeExecutors.Count == 0
                ? _phase
                : $"{_activeExecutors.Values.Last()} is working...";

    /// <summary>
    /// Identifies a tool row that can still receive a matching result and should not be trimmed.
    /// </summary>
    internal static bool IsPendingTool(IntermediateUpdate activity)
        => activity.Kind == IntermediateUpdateKind.ToolCall && activity.HasCallId;

    /// <summary>
    /// Projects a request or result into a compact live row with its payload available on demand.
    /// </summary>
    /// <returns>
    /// The previous row and its replacement, or a new row with no previous row.
    /// Returns null when the event does not change the row.
    /// </returns>
    internal (IntermediateUpdate? Previous, IntermediateUpdate Current)? UpdateTool(IntermediateUpdate update)
    {
        string? name = GetShortLabel(update.ToolName);
        string source = GetShortLabel(update.Source) ?? "Assistant";
        bool isCall = update.Kind == IntermediateUpdateKind.ToolCall;
        string? details = string.IsNullOrWhiteSpace(update.ToolName)
            ? update.Details
            : CombineDetails($"Tool: {update.ToolName}", update.Details);
        if (string.IsNullOrWhiteSpace(update.CallId))
        {
            string state = isCall ? "requested" : update.IsError ? "failed" : "completed";
            if (isCall)
            {
                _phase = $"Running {name ?? "a tool"}...";
                _preferPhase = true;
            }
            else
            {
                _phase = _runningStatus;
                _preferPhase = false;
            }

            return (null, new IntermediateUpdate(source, $"{name ?? "Tool"} | {state} (no call ID)",
                update.IsError, update.Kind, Details: details));
        }

        // Call IDs are scoped to an executor; requests and results can have different response IDs.
        (SourceKey, string) key = (SourceKey.From(update), update.CallId);
        _tools.TryGetValue(key, out ToolRow? previous);
        if (previous is not null && !IsPendingTool(previous.Activity))
        {
            // A late request can fill in missing inputs without reopening the call.
            if (isCall && !previous.HasRequest)
            {
                IntermediateUpdate completed = previous.Activity with
                {
                    ToolName = name ?? previous.Activity.ToolName,
                    Update = name ?? previous.Activity.Update,
                    Details = CombineDetails(details, previous.Activity.Details),
                };
                _tools[key] = previous with { Activity = completed, HasRequest = true };
                return (previous.Activity, completed);
            }

            return null;
        }

        if (isCall && previous is not null)
        {
            return null;
        }

        if (isCall)
        {
            _phase = _runningStatus;
            _preferPhase = false;
        }

        name ??= previous?.Activity.ToolName;
        // This is time between observed events, not a duration reported by the provider.
        long? startedAt = isCall ? Stopwatch.GetTimestamp() : previous?.StartedAt;
        string? elapsed = !isCall && startedAt is long timestamp
            ? FormatElapsed(Stopwatch.GetElapsedTime(timestamp))
            : null;
        IntermediateUpdate current = new(
            source, name ?? "Tool", update.IsError, update.Kind, CallId: update.CallId,
            Details: CombineDetails(previous?.Activity.Details, details), PayloadPreview: elapsed)
        {
            ToolName = name,
        };
        _tools[key] = new ToolRow(current, startedAt, isCall || previous?.HasRequest == true);
        return (previous?.Activity, current);
    }

    /// <summary>
    /// Finalizes requests with no observed result so they no longer appear active or resist trimming.
    /// </summary>
    internal IEnumerable<(IntermediateUpdate Previous, IntermediateUpdate Current)> FinishPendingTools(bool succeeded)
    {
        foreach (ToolRow tool in _tools.Values)
        {
            if (IsPendingTool(tool.Activity))
            {
                string state = succeeded ? "no result reported" : "interrupted";
                yield return (tool.Activity, tool.Activity with { CallId = null, PayloadPreview = state });
            }
        }
    }

    /// <summary>
    /// Tracks overlapping executors and status phases so one finished executor does not hide another's work.
    /// </summary>
    /// <returns>Whether the composer status should be reevaluated.</returns>
    internal bool ObserveProgress(IntermediateUpdate update)
    {
        SourceKey source = SourceKey.From(update);
        switch (update.Kind)
        {
            case IntermediateUpdateKind.ExecutorStarted:
            case IntermediateUpdateKind.Handoff:
                _activeExecutors[source] = GetShortLabel(update.Source) ?? "Agent";
                _phase = _runningStatus;
                _preferPhase = false;
                return true;
            case IntermediateUpdateKind.ExecutorCompleted:
            case IntermediateUpdateKind.ExecutorFailed:
                _activeExecutors.Remove(source);
                return true;
        }

        string? phase = update.LiveStatus ?? (update.Kind switch
        {
            IntermediateUpdateKind.Text => "Writing the response...",
            IntermediateUpdateKind.Plan or IntermediateUpdateKind.Replan => "Updating the plan...",
            IntermediateUpdateKind.Progress => "Planning next steps...",
            _ => null,
        });
        bool preferPhase = update.Kind != IntermediateUpdateKind.Text;
        if (phase is null || (preferPhase == _preferPhase && string.Equals(phase, _phase, StringComparison.Ordinal)))
        {
            return false;
        }

        _phase = phase;
        _preferPhase = preferPhase;
        return true;
    }

    /// <summary>
    /// Keeps the latest token snapshot for each executor response rather than adding repeated reports.
    /// </summary>
    internal void RecordUsage(IntermediateUpdate update)
    {
        TokenUsage usage = new(
            update.ReportedInputTokenCount is >= 0 ? update.ReportedInputTokenCount : null,
            update.ReportedOutputTokenCount is >= 0 ? update.ReportedOutputTokenCount : null,
            update.ReportedTokenCount is >= 0 ? update.ReportedTokenCount : null);
        if (usage == default)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(update.ResponseId))
        {
            _unkeyedUsageCount++;
            _unkeyedUsage = usage;
        }
        else
        {
            _usage[(SourceKey.From(update), update.ResponseId)] = usage;
        }
    }

    /// <summary>
    /// Formats elapsed time, identifiable tool calls (including trimmed rows), and usable token counts.
    /// </summary>
    internal string FormatSummary(TimeSpan elapsed)
    {
        List<string> parts = [FormatElapsed(elapsed)];
        if (_tools.Count > 0)
        {
            parts.Add($"{_tools.Count} {(_tools.Count == 1 ? "tool" : "tools")} observed");
        }

        TokenUsage usage = GetReportedUsage();
        if (usage.Input is not null || usage.Output is not null)
        {
            string split = $"{usage.Input?.ToString("N0") ?? "?"} input, {usage.Output?.ToString("N0") ?? "?"} output";
            parts.Add(usage.Total is long total ? $"{total:N0} tokens reported ({split})" : $"Tokens reported: {split}");
        }
        else if (usage.Total is long totalOnly)
        {
            parts.Add($"{totalOnly:N0} tokens reported");
        }

        return string.Join(" | ", parts);
    }

    // Unkeyed reports might overlap each other or the keyed reports; use one only as a fallback.
    private TokenUsage GetReportedUsage()
    {
        if (_usage.Count == 0)
        {
            return _unkeyedUsageCount == 1 ? _unkeyedUsage : default;
        }

        TokenUsage combined = new(0, 0, 0);
        foreach (TokenUsage usage in _usage.Values)
        {
            combined = new TokenUsage(
                AddTokenCounts(combined.Input, usage.Input),
                AddTokenCounts(combined.Output, usage.Output),
                AddTokenCounts(combined.Total, usage.Total));
        }

        return combined;
    }

    // A missing component on any included response makes that turn-wide count unknown.
    private static long? AddTokenCounts(long? left, long? right)
        => left is long sum && right is long count && count <= long.MaxValue - sum ? sum + count : null;

    private static string? CombineDetails(string? first, string? second)
        => string.IsNullOrWhiteSpace(first) ? second
            : string.IsNullOrWhiteSpace(second) ? first
            : $"{first}{Environment.NewLine}{Environment.NewLine}{second}";

    private static string FormatElapsed(TimeSpan elapsed) => $"{elapsed.TotalSeconds:0.0} s";

    private static string? GetShortLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string label = string.Concat(value.Trim().Take(80).Select(character =>
            char.IsControl(character) || char.IsWhiteSpace(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format
                ? ' '
                : character)).Trim();
        return label.Length == 0 ? null : label;
    }

    private readonly record struct SourceKey(string? ExecutorId, string? Label)
    {
        internal static SourceKey From(IntermediateUpdate update)
            => string.IsNullOrWhiteSpace(update.ExecutorId)
                ? new SourceKey(null, string.IsNullOrWhiteSpace(update.Source) ? null : update.Source)
                : new SourceKey(update.ExecutorId, null);
    }

    private readonly record struct TokenUsage(long? Input, long? Output, long? Total);

    private sealed record ToolRow(IntermediateUpdate Activity, long? StartedAt, bool HasRequest);
}
