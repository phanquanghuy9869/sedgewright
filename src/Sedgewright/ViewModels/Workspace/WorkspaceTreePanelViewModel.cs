using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Models;
using Sedgewright.ViewModels.Shared;

namespace Sedgewright.ViewModels.Workspace;

/// <summary>
/// Owns the workspace tree shown in the right-side panel. The root is the working directory saved in Settings,
/// and the tree is rebuilt only when that directory changes.
/// </summary>
public sealed class WorkspaceTreePanelViewModel : ViewModelBase, IDisposable
{
    private static readonly StringComparer FileSystemPathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ISharedState _sharedState;
    private readonly IFileSystemService _fileSystemService;
    private readonly IFileSystemChangeWatcher _fileSystemChangeWatcher;
    private readonly IUiThreadDispatcher _uiThreadDispatcher;
    private readonly ILogger<WorkspaceTreePanelViewModel> _logger;
    private readonly object _watcherChangesGate = new();
    private readonly HashSet<string> _pendingWatcherPaths = new(FileSystemPathComparer);
    private CancellationTokenSource _treeCancellation = new();
    private CancellationTokenSource _fileReadCancellation = new();
    private CancellationTokenSource? _watcherDebounceCancellation;
    private string _rootPath = string.Empty;
    private string _watcherRootPath = string.Empty;
    private WorkspaceTreeItemViewModel? _selectedItem;
    private string? _activeFilePath;
    private string _activeFileContent = string.Empty;
    private string _activeFileError = string.Empty;
    private bool _isFileLoading;
    private bool _refreshLoadedTreeAfterWatcherError;
    private bool _disposed;
    private int _watchGeneration;

    /// <summary>
    /// Creates the workspace tree panel view model and subscribes to settings changes.
    /// </summary>
    /// <param name="sharedState">The shared state that provides the saved working directory.</param>
    /// <param name="fileSystemService">The service used to read folder contents lazily.</param>
    public WorkspaceTreePanelViewModel(
        ISharedState sharedState,
        IFileSystemService fileSystemService,
        IFileSystemChangeWatcher fileSystemChangeWatcher,
        IUiThreadDispatcher uiThreadDispatcher,
        ILogger<WorkspaceTreePanelViewModel> logger)
    {
        _sharedState = sharedState;
        _fileSystemService = fileSystemService;
        _fileSystemChangeWatcher = fileSystemChangeWatcher;
        _uiThreadDispatcher = uiThreadDispatcher;
        _logger = logger;
        _sharedState.ApplicationSettingsChanged += OnApplicationSettingsChanged;
        _fileSystemChangeWatcher.Changed += OnFileSystemChanged;
        _fileSystemChangeWatcher.Error += OnFileSystemWatcherError;
        CloseFileCommand = new RelayCommand(CloseFile);
    }

    /// <summary>
    /// Gets the top-level rows of the tree. It holds one row for the working directory.
    /// </summary>
    public ObservableCollection<WorkspaceTreeItemViewModel> RootItems { get; } = [];

    /// <summary>
    /// Gets the absolute path of the directory the tree is rooted at.
    /// </summary>
    public string RootPath => _rootPath;

    /// <summary>
    /// Gets or sets the row currently selected in the tree.
    /// </summary>
    public WorkspaceTreeItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value))
            {
                return;
            }

            if (value is { IsDirectory: false, IsPlaceholder: false })
            {
                OpenFile(value);
            }
        }
    }

    /// <summary>
    /// Gets the absolute path of the file currently displayed in the editor.
    /// </summary>
    public string? ActiveFilePath
    {
        get => _activeFilePath;
        private set
        {
            if (SetProperty(ref _activeFilePath, value))
            {
                OnPropertyChanged(nameof(IsFileOpen));
                OnPropertyChanged(nameof(ActiveFileName));
            }
        }
    }

    /// <summary>
    /// Gets the name of the file currently displayed in the editor.
    /// </summary>
    public string ActiveFileName =>
        string.IsNullOrWhiteSpace(ActiveFilePath)
            ? string.Empty
            : Path.GetFileName(ActiveFilePath);

    /// <summary>
    /// Gets the text content loaded for the active file.
    /// </summary>
    public string ActiveFileContent
    {
        get => _activeFileContent;
        private set => SetProperty(ref _activeFileContent, value);
    }

    /// <summary>
    /// Gets the read error for the active file.
    /// </summary>
    public string ActiveFileError
    {
        get => _activeFileError;
        private set
        {
            if (SetProperty(ref _activeFileError, value))
            {
                OnPropertyChanged(nameof(HasActiveFileError));
            }
        }
    }

    /// <summary>
    /// Gets whether the active file could not be read.
    /// </summary>
    public bool HasActiveFileError => !string.IsNullOrWhiteSpace(ActiveFileError);

    /// <summary>
    /// Gets whether a file is open in the viewer.
    /// </summary>
    public bool IsFileOpen => !string.IsNullOrWhiteSpace(ActiveFilePath);

    /// <summary>
    /// Gets whether the active file is being read.
    /// </summary>
    public bool IsFileLoading
    {
        get => _isFileLoading;
        private set => SetProperty(ref _isFileLoading, value);
    }

    /// <summary>
    /// Gets the command that closes the active file viewer.
    /// </summary>
    public ICommand CloseFileCommand { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sharedState.ApplicationSettingsChanged -= OnApplicationSettingsChanged;
        _fileSystemChangeWatcher.Changed -= OnFileSystemChanged;
        _fileSystemChangeWatcher.Error -= OnFileSystemWatcherError;
        StopWatchingRoot();

        _treeCancellation.Cancel();
        _treeCancellation.Dispose();
        _fileReadCancellation.Cancel();
        _fileReadCancellation.Dispose();
    }

    /// <summary>
    /// Builds the tree from the working directory currently saved in Settings.
    /// </summary>
    public void Initialize()
        => OpenRoot(ResolveRootPath());

    private void OnApplicationSettingsChanged(object? sender, EventArgs e)
    {
        string rootPath = ResolveRootPath();
        if (string.Equals(rootPath, _rootPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        OpenRoot(rootPath);
    }

    private void OpenRoot(string rootPath)
    {
        StopWatchingRoot();
        // Cancel loads still running for the previous root so they do not update rows that are no longer shown.
        _treeCancellation.Cancel();
        _treeCancellation.Dispose();
        _treeCancellation = new CancellationTokenSource();
        CloseFile();

        _rootPath = rootPath;
        SelectedItem = null;
        RootItems.Clear();

        WorkspaceTreeItemViewModel root = WorkspaceTreeItemViewModel.CreateDirectory(
            GetDisplayName(rootPath),
            rootPath,
            _fileSystemService,
            _treeCancellation.Token);

        RootItems.Add(root);
        OnPropertyChanged(nameof(RootPath));

        try
        {
            _watcherRootPath = Path.GetFullPath(rootPath);
            _fileSystemChangeWatcher.StartWatching(_watcherRootPath);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            _watcherRootPath = string.Empty;
            _logger.LogError(exception, "Could not watch workspace directory {WorkspacePath}.", rootPath);
        }

        root.IsExpanded = true;
    }

    private void StopWatchingRoot()
    {
        _watchGeneration++;
        _watcherRootPath = string.Empty;
        lock (_watcherChangesGate)
        {
            _watcherDebounceCancellation?.Cancel();
            _watcherDebounceCancellation = null;
            _pendingWatcherPaths.Clear();
            _refreshLoadedTreeAfterWatcherError = false;
        }

        _fileSystemChangeWatcher.StopWatching();
    }

    private void OnFileSystemChanged(object? sender, FileSystemChangeEventArgs e)
    {
        if (!IsCurrentWatcherRoot(e.RootPath))
        {
            return;
        }

        QueueWatcherRefresh(e.RootPath, e.FullPath, e.OldFullPath, refreshLoadedTree: false);
    }

    private void OnFileSystemWatcherError(object? sender, FileSystemChangeWatcherErrorEventArgs e)
    {
        if (!IsCurrentWatcherRoot(e.RootPath))
        {
            return;
        }

        _logger.LogWarning(
            e.Exception,
            "The workspace watcher lost notifications for {WorkspacePath}; refreshing loaded directories.",
            e.RootPath);
        QueueWatcherRefresh(e.RootPath, null, null, refreshLoadedTree: true);
    }

    private bool IsCurrentWatcherRoot(string rootPath)
        => FileSystemPathComparer.Equals(
            Path.TrimEndingDirectorySeparator(rootPath),
            Path.TrimEndingDirectorySeparator(_watcherRootPath));

    private void QueueWatcherRefresh(
        string rootPath,
        string? changedPath,
        string? oldPath,
        bool refreshLoadedTree)
    {
        CancellationTokenSource cancellation;
        int watchGeneration;
        lock (_watcherChangesGate)
        {
            if (_disposed || !IsCurrentWatcherRoot(rootPath))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(changedPath))
            {
                _pendingWatcherPaths.Add(changedPath);
            }

            if (!string.IsNullOrWhiteSpace(oldPath))
            {
                _pendingWatcherPaths.Add(oldPath);
            }

            _refreshLoadedTreeAfterWatcherError |= refreshLoadedTree;
            _watcherDebounceCancellation?.Cancel();
            cancellation = new CancellationTokenSource();
            _watcherDebounceCancellation = cancellation;
            watchGeneration = _watchGeneration;
        }

        _ = DebounceWatcherRefreshAsync(rootPath, watchGeneration, cancellation);
    }

    private async Task DebounceWatcherRefreshAsync(
        string rootPath,
        int watchGeneration,
        CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellation.Token);

            string[] changedPaths;
            bool refreshLoadedTree;
            lock (_watcherChangesGate)
            {
                if (_disposed
                    || watchGeneration != _watchGeneration
                    || !ReferenceEquals(_watcherDebounceCancellation, cancellation))
                {
                    return;
                }

                _watcherDebounceCancellation = null;
                changedPaths = [.. _pendingWatcherPaths];
                _pendingWatcherPaths.Clear();
                refreshLoadedTree = _refreshLoadedTreeAfterWatcherError;
                _refreshLoadedTreeAfterWatcherError = false;
            }

            await _uiThreadDispatcher.InvokeAsync(
                () => ApplyWatcherRefreshAsync(rootPath, watchGeneration, changedPaths, refreshLoadedTree));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private async Task ApplyWatcherRefreshAsync(
        string rootPath,
        int watchGeneration,
        IReadOnlyList<string> changedPaths,
        bool refreshLoadedTree)
    {
        if (_disposed || watchGeneration != _watchGeneration || !IsCurrentWatcherRoot(rootPath))
        {
            return;
        }

        if (refreshLoadedTree)
        {
            WorkspaceTreeItemViewModel[] roots = [.. RootItems];
            foreach (WorkspaceTreeItemViewModel root in roots)
            {
                await RefreshLoadedSubtreeAsync(root, watchGeneration);
            }
        }
        else
        {
            HashSet<string> affectedDirectories = new(FileSystemPathComparer);
            foreach (string changedPath in changedPaths)
            {
                string? parentPath = Path.GetDirectoryName(changedPath);
                if (!string.IsNullOrWhiteSpace(parentPath))
                {
                    affectedDirectories.Add(parentPath);
                }
            }

            foreach (string affectedPath in affectedDirectories)
            {
                WorkspaceTreeItemViewModel? directory = FindDirectory(affectedPath);
                if (directory is not null)
                {
                    await directory.RefreshChildrenAsync();
                }
            }
        }

        if (_disposed || watchGeneration != _watchGeneration || !IsCurrentWatcherRoot(rootPath))
        {
            return;
        }

        if (SelectedItem is not null && !ContainsItem(SelectedItem))
        {
            SelectedItem = null;
            CloseFile();
        }
    }

    private async Task RefreshLoadedSubtreeAsync(
        WorkspaceTreeItemViewModel directory,
        int watchGeneration)
    {
        if (_disposed || watchGeneration != _watchGeneration)
        {
            return;
        }

        await directory.RefreshChildrenAsync();
        WorkspaceTreeItemViewModel[] children = [.. directory.Children];
        foreach (WorkspaceTreeItemViewModel child in children)
        {
            if (child.IsDirectory)
            {
                await RefreshLoadedSubtreeAsync(child, watchGeneration);
            }
        }
    }

    private WorkspaceTreeItemViewModel? FindDirectory(string fullPath)
    {
        foreach (WorkspaceTreeItemViewModel root in RootItems)
        {
            WorkspaceTreeItemViewModel? match = FindDirectory(root, fullPath);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static WorkspaceTreeItemViewModel? FindDirectory(
        WorkspaceTreeItemViewModel item,
        string fullPath)
    {
        if (item.IsDirectory && FileSystemPathComparer.Equals(item.FullPath, fullPath))
        {
            return item;
        }

        foreach (WorkspaceTreeItemViewModel child in item.Children)
        {
            WorkspaceTreeItemViewModel? match = FindDirectory(child, fullPath);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private bool ContainsItem(WorkspaceTreeItemViewModel item)
    {
        foreach (WorkspaceTreeItemViewModel root in RootItems)
        {
            if (ContainsItem(root, item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsItem(
        WorkspaceTreeItemViewModel current,
        WorkspaceTreeItemViewModel sought)
    {
        if (ReferenceEquals(current, sought))
        {
            return true;
        }

        foreach (WorkspaceTreeItemViewModel child in current.Children)
        {
            if (ContainsItem(child, sought))
            {
                return true;
            }
        }

        return false;
    }

    private void OpenFile(WorkspaceTreeItemViewModel item)
        => _ = OpenFileAsync(item);

    private async Task OpenFileAsync(WorkspaceTreeItemViewModel item)
    {
        _fileReadCancellation.Cancel();
        _fileReadCancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = _fileReadCancellation.Token;

        ActiveFilePath = item.FullPath;
        ActiveFileContent = string.Empty;
        ActiveFileError = string.Empty;
        IsFileLoading = true;

        try
        {
            Result<string, IApplicationError> result =
                await _fileSystemService.ReadTextFileAsync(item.FullPath, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (result.IsFailure)
            {
                ActiveFileContent = string.Empty;
                ActiveFileError = string.Join(" ", result.Error.Messages);
                return;
            }

            ActiveFileContent = result.Value;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsFileLoading = false;
            }
        }
    }

    private void CloseFile()
    {
        _fileReadCancellation.Cancel();
        ActiveFilePath = null;
        ActiveFileContent = string.Empty;
        ActiveFileError = string.Empty;
        IsFileLoading = false;
    }

    private string ResolveRootPath()
    {
        string? savedDirectory = _sharedState.ApplicationSettings?.DefaultWorkingDirectory;
        return string.IsNullOrWhiteSpace(savedDirectory)
            ? Environment.CurrentDirectory
            : savedDirectory.Trim();
    }

    private static string GetDisplayName(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
