using System;
using Avalonia.Controls;
using Sedgewright.ViewModels.ScheduledJobs;
using Sedgewright.Views.Shared;

namespace Sedgewright.Views.ScheduledJobs;

/// <summary>
/// Displays complete scheduled job run history as a modal window.
/// </summary>
public sealed partial class ScheduledJobRunHistoryWindow : Window
{
    private ScheduledJobRunHistoryViewModel? _viewModel;

    /// <summary>
    /// Creates the scheduled job run-history window.
    /// </summary>
    public ScheduledJobRunHistoryWindow()
    {
        InitializeComponent();
        DialogWindowBehavior.Attach(this, TitleDragRegion);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        _viewModel = DataContext as ScheduledJobRunHistoryViewModel;
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    private void OnCloseRequested()
        => Close();
}
