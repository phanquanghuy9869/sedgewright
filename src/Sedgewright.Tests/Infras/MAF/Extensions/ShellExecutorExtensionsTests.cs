using Sedgewright.Infras.MAF.Extensions;

namespace Sedgewright.Tests.Infras.MAF.Extensions;

[TestFixture]
[NonParallelizable]
public sealed class ShellExecutorExtensionsTests
{
    [Test]
    public void ResolveDockerBinaryPath_UsesConfiguredAbsolutePath()
    {
        string executableName = OperatingSystem.IsWindows() ? "docker-test.exe" : "docker-test";
        string executablePath = Path.Combine(Path.GetTempPath(), executableName);
        string? previousOverride = Environment.GetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY");

        try
        {
            File.WriteAllText(executablePath, string.Empty);
            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", executablePath);

            string resolvedPath = ShellExecutorExtensions.ResolveDockerBinaryPath();

            Assert.That(resolvedPath, Is.EqualTo(Path.GetFullPath(executablePath)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", previousOverride);
            File.Delete(executablePath);
        }
    }

    [Test]
    public void ResolveDockerBinaryPath_RejectsRelativeConfiguredPath()
    {
        string? previousOverride = Environment.GetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY");

        try
        {
            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", "docker");

            ArgumentException exception = Assert.Throws<ArgumentException>(
                () => ShellExecutorExtensions.ResolveDockerBinaryPath())!;

            Assert.That(exception.ParamName, Is.EqualTo("SEDGEWRIGHT_DOCKER_BINARY"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", previousOverride);
        }
    }

    [Test]
    public void ResolveDockerBinaryPath_UsesExecutableFromPath()
    {
        string executableName = OperatingSystem.IsWindows() ? "docker.exe" : "docker";
        string directory = Directory.CreateTempSubdirectory("sedgewright-docker-resolver-").FullName;
        string executablePath = Path.Combine(directory, executableName);
        string? previousOverride = Environment.GetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY");
        string? previousPath = Environment.GetEnvironmentVariable("PATH");

        try
        {
            File.WriteAllText(executablePath, string.Empty);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    executablePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", null);
            Environment.SetEnvironmentVariable("PATH", directory);
            string resolvedPath = ShellExecutorExtensions.ResolveDockerBinaryPath();

            Assert.That(resolvedPath, Is.EqualTo(Path.GetFullPath(executablePath)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SEDGEWRIGHT_DOCKER_BINARY", previousOverride);
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Directory.Delete(directory, recursive: true);
        }
    }
}
