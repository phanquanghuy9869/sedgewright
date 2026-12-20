using System;
using System.Windows.Input;
using Sedgewright.Entities;
using Sedgewright.ViewModels.Shared;

namespace Sedgewright.ViewModels.ScheduledJobs;

/// <summary>
/// Represents one scheduled job run in the history list.
/// </summary>
public sealed class ScheduledJobRunViewModel
{
    private Action<ScheduledJobRunViewModel>? _openSessionCallback;
    private readonly RelayCommand _openSessionCommand;

    /// <summary>
    /// Creates a scheduled job run row.
    /// </summary>
    public ScheduledJobRunViewModel(ScheduledJobRun run)
    {
        Status = run.Status;
        StartedAt = run.StartedAt;
        CompletedAt = run.CompletedAt;
        Output = run.Output;
        Error = run.Error;
        AgentSessionRecordId = run.AgentSessionRecordId;
        _openSessionCommand = new RelayCommand(
            () => _openSessionCallback?.Invoke(this),
            () => AgentSessionRecordId.HasValue && _openSessionCallback is not null);
    }

    /// <summary>
    /// Gets the persisted agent session associated with this run, when available.
    /// </summary>
    public int? AgentSessionRecordId { get; }

    /// <summary>
    /// Gets the run status.
    /// </summary>
    public ScheduledJobRunStatus Status { get; }

    /// <summary>
    /// Gets the compact status label.
    /// </summary>
    public string StatusText => Status.ToString();

    /// <summary>
    /// Gets the start time.
    /// </summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>
    /// Gets the completion time.
    /// </summary>
    public DateTimeOffset? CompletedAt { get; }

    /// <summary>
    /// Gets the local start-time label.
    /// </summary>
    public string StartedAtText => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>
    /// Gets the duration text.
    /// </summary>
    public string DurationText
    {
        get
        {
            if (CompletedAt is not DateTimeOffset completed)
            {
                return "In progress";
            }

            TimeSpan duration = completed - StartedAt;
            return duration.TotalSeconds < 60
                ? $"{Math.Max(0, (int)duration.TotalSeconds)}s"
                : $"{duration:mm\\:ss}";
        }
    }

    /// <summary>
    /// Gets produced output.
    /// </summary>
    public string? Output { get; }

    /// <summary>
    /// Gets the error text.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Gets concise text to show in the history row.
    /// </summary>
    public string DisplayText
        => !string.IsNullOrWhiteSpace(Error)
            ? Error
            : string.IsNullOrWhiteSpace(Output)
                ? "No output"
                : Output;

    /// <summary>
    /// Gets whether the run created an agent session.
    /// </summary>
    public bool HasAgentSession => AgentSessionRecordId.HasValue;

    /// <summary>
    /// Gets the command that opens this run's associated agent session.
    /// </summary>
    public ICommand OpenSessionCommand => _openSessionCommand;

    /// <summary>
    /// Sets the callback used when the run row is opened.
    /// </summary>
    public void SetOpenSessionCallback(Action<ScheduledJobRunViewModel> callback)
    {
        _openSessionCallback = callback;
        _openSessionCommand.RaiseCanExecuteChanged();
    }
}
