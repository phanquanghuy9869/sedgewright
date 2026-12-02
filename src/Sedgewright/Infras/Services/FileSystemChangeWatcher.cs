using System;
using System.IO;
using Sedgewright.Apps.Abstractions;

namespace Sedgewright.Infras.Services;

/// <summary>
/// Watches a directory tree using the cross-platform file-system notification API.
/// </summary>
public sealed class FileSystemChangeWatcher : IFileSystemChangeWatcher
{
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private bool _disposed;

    /// <inheritdoc />
    public event EventHandler<FileSystemChangeEventArgs>? Changed;

    /// <inheritdoc />
    public event EventHandler<FileSystemChangeWatcherErrorEventArgs>? Error;

    /// <inheritdoc />
    public void StartWatching(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("A root directory is required.", nameof(rootPath));
        }

        FileSystemWatcher watcher = new(rootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite
                | NotifyFilters.Size,
        };
        watcher.Changed += OnChanged;
        watcher.Created += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopWatchingCore();
            try
            {
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
            catch
            {
                watcher.Dispose();
                throw;
            }
        }
    }

    /// <inheritdoc />
    public void StopWatching()
    {
        lock (_gate)
        {
            StopWatchingCore();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopWatchingCore();
        }
    }

    private void StopWatchingCore()
    {
        FileSystemWatcher? watcher = _watcher;
        _watcher = null;
        if (watcher is null)
        {
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Changed -= OnChanged;
        watcher.Created -= OnChanged;
        watcher.Deleted -= OnChanged;
        watcher.Renamed -= OnRenamed;
        watcher.Error -= OnError;
        watcher.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (sender is FileSystemWatcher watcher)
        {
            Changed?.Invoke(this, new FileSystemChangeEventArgs(watcher.Path, e.FullPath));
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (sender is FileSystemWatcher watcher)
        {
            Changed?.Invoke(this, new FileSystemChangeEventArgs(watcher.Path, e.FullPath, e.OldFullPath));
        }
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        if (sender is FileSystemWatcher watcher && e.GetException() is Exception exception)
        {
            Error?.Invoke(this, new FileSystemChangeWatcherErrorEventArgs(watcher.Path, exception));
        }
    }
}
