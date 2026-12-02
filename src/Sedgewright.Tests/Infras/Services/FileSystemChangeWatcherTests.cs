using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using Sedgewright.Infras.Services;

namespace Sedgewright.Tests.Infras.Services;

[TestFixture]
public sealed class FileSystemChangeWatcherTests
{
    [Test]
    public async Task StartWatching_ReportsCreatedEntry()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        string filePath = Path.Combine(rootPath, "created.txt");
        using FileSystemChangeWatcher watcher = new();
        TaskCompletionSource<string> changedPath = new(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, e) =>
        {
            if (Path.GetFileName(e.FullPath) == Path.GetFileName(filePath))
            {
                changedPath.TrySetResult(e.FullPath);
            }
        };

        try
        {
            watcher.StartWatching(rootPath);
            await File.WriteAllTextAsync(filePath, "content");
            string reportedPath = await changedPath.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.That(reportedPath, Is.EqualTo(filePath));
        }
        finally
        {
            watcher.StopWatching();
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
