using System;
using System.Threading.Tasks;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Executes view-model updates on the UI thread.
/// </summary>
public interface IUiThreadDispatcher
{
    /// <summary>
    /// Runs an asynchronous operation on the UI thread and completes when it finishes.
    /// </summary>
    /// <param name="action">The UI-thread operation to run.</param>
    /// <returns>A task that completes after the operation finishes.</returns>
    Task InvokeAsync(Func<Task> action);
}
