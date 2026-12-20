using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using CSharpFunctionalExtensions;
using Sedgewright.Models;
using Sedgewright.ViewModels.Shared;

namespace Sedgewright.ViewModels.ScheduledJobs;

/// <summary>
/// Displays the complete run history for one scheduled job.
/// </summary>
public sealed class ScheduledJobRunHistoryViewModel : ViewModelBase
{
    private readonly Func<ScheduledJobRunViewModel, Task<UnitResult<IApplicationError>>> _openRunSessionCallback;
    private string _statusText = string.Empty;

    /// <summary>
    /// Creates a scheduled job run-history view-model.
    /// </summary>
    public ScheduledJobRunHistoryViewModel(
        string jobName,
        IEnumerable<ScheduledJobRunViewModel> runs,
        Func<ScheduledJobRunViewModel, Task<UnitResult<IApplicationError>>> openRunSessionCallback)
    {
        JobName = jobName;
        _openRunSessionCallback = openRunSessionCallback;
        Runs = [with(runs)];
        foreach (ScheduledJobRunViewModel run in Runs)
        {
            run.SetOpenSessionCallback(async selectedRun =>
                await OpenRunAsync(selectedRun));
        }

        CloseCommand = new RelayCommand(Close);
        OpenRunCommand = new RelayCommand(
            async parameter =>
            {
                if (parameter is ScheduledJobRunViewModel run)
                {
                    await OpenRunAsync(run);
                }
            },
            parameter => parameter is ScheduledJobRunViewModel run && run.AgentSessionRecordId.HasValue);
    }

    /// <summary>
    /// Gets the scheduled job name.
    /// </summary>
    public string JobName { get; }

    /// <summary>
    /// Gets all runs for the scheduled job.
    /// </summary>
    public ObservableCollection<ScheduledJobRunViewModel> Runs { get; }

    /// <summary>
    /// Gets whether at least one run is available.
    /// </summary>
    public bool HasRuns => Runs.Count > 0;

    /// <summary>
    /// Gets whether no runs are available.
    /// </summary>
    public bool HasNoRuns => !HasRuns;

    /// <summary>
    /// Gets whether status feedback is available.
    /// </summary>
    public bool HasStatusText => !string.IsNullOrWhiteSpace(StatusText);

    /// <summary>
    /// Gets status feedback for the run-history dialog.
    /// </summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatusText));
            }
        }
    }

    /// <summary>
    /// Gets the close command.
    /// </summary>
    public ICommand CloseCommand { get; }

    /// <summary>
    /// Gets the command that opens the agent session for a run.
    /// </summary>
    public ICommand OpenRunCommand { get; }

    /// <summary>
    /// Raised when the modal should close.
    /// </summary>
    public event Action? CloseRequested;

    private async Task OpenRunAsync(ScheduledJobRunViewModel run)
    {
        if (!run.AgentSessionRecordId.HasValue)
        {
            StatusText = "This run does not have an associated agent session.";
            return;
        }

        UnitResult<IApplicationError> result = await _openRunSessionCallback(run);
        if (result.IsFailure)
        {
            StatusText = string.Join(" | ", result.Error.Messages);
            return;
        }

        CloseRequested?.Invoke();
    }

    private void Close()
        => CloseRequested?.Invoke();
}
