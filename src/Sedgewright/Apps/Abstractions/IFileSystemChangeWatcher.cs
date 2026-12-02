using System;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Watches a directory tree and reports file-system changes and watcher failures.
/// </summary>
public interface IFileSystemChangeWatcher : IDisposable
{
    /// <summary>
    /// Occurs when an entry is created, changed, deleted, or renamed under the watched root.
    /// </summary>
    event EventHandler<FileSystemChangeEventArgs>? Changed;

    /// <summary>
    /// Occurs when the underlying watcher can no longer guarantee complete notifications.
    /// </summary>
    event EventHandler<FileSystemChangeWatcherErrorEventArgs>? Error;

    /// <summary>
    /// Starts watching the root and all of its descendants, replacing any previous watch.
    /// </summary>
    /// <param name="rootPath">The directory to watch.</param>
    void StartWatching(string rootPath);

    /// <summary>
    /// Stops watching the current root.
    /// </summary>
    void StopWatching();
}

/// <summary>
/// Describes a file-system change and the root whose watcher observed it.
/// </summary>
public sealed class FileSystemChangeEventArgs(string rootPath, string fullPath, string? oldFullPath = null) : EventArgs
{
    /// <summary>
    /// Gets the root directory being watched when the change occurred.
    /// </summary>
    public string RootPath { get; } = rootPath;

    /// <summary>
    /// Gets the path of the changed entry.
    /// </summary>
    public string FullPath { get; } = fullPath;

    /// <summary>
    /// Gets the previous path of a renamed entry, if the change was a rename.
    /// </summary>
    public string? OldFullPath { get; } = oldFullPath;
}

/// <summary>
/// Describes an error reported by the underlying file-system watcher.
/// </summary>
public sealed class FileSystemChangeWatcherErrorEventArgs(string rootPath, Exception exception) : EventArgs
{
    /// <summary>
    /// Gets the root directory whose watcher reported the error.
    /// </summary>
    public string RootPath { get; } = rootPath;

    /// <summary>
    /// Gets the error reported by the underlying watcher.
    /// </summary>
    public Exception Exception { get; } = exception;
}
