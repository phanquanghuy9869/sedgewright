using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using Sedgewright.Apps.Abstractions;

namespace Sedgewright.Infras.Services;

/// <summary>
/// Dispatches asynchronous view-model updates through Avalonia's UI dispatcher.
/// </summary>
public sealed class AvaloniaUiThreadDispatcher : IUiThreadDispatcher
{
    /// <inheritdoc />
    public async Task InvokeAsync(Func<Task> action)
    {
        Task scheduledTask = await Dispatcher.UIThread.InvokeAsync<Task>(action);
        await scheduledTask;
    }
}
