using System;
using System.IO;
using Microsoft.Agents.AI.Tools.Shell;
using Sedgewright.Entities;

namespace Sedgewright.Infras.MAF.Extensions;

public static class ShellExecutorExtensions
{
    private const string DockerBinaryOverrideEnvironmentVariable = "SEDGEWRIGHT_DOCKER_BINARY";

    extension(ShellExecutor)
    {
        public static ShellExecutor From(ShellConfiguration config)
        => config.Executor switch
        {
            ShellExecutorType.Local => new LocalShellExecutor(
                new LocalShellExecutorOptions
                {
                    WorkingDirectory = config.WorkingDirectory,
                    DisableWorkingDirectoryResetOnEachCall = false,
                    Policy = new ShellPolicy(denyList:
                    [
                        @"\brm\s+-rf\b",
                        @"\bsudo\b",
                        @":\(\)\s*\{",          // fork-bomb shape
                        @"\bmkfs\b",
                        @">\s*/dev/sd",
                    ]),
                    Timeout = TimeSpan.FromSeconds(30),
                }
            ),
            ShellExecutorType.Docker or _ => new DockerShellExecutor(
                ResolveDockerBinaryPath(),
                new DockerShellExecutorOptions
                {
                    HostWorkdir = config.WorkingDirectory
                }
            )
        };
    }

    internal static string ResolveDockerBinaryPath()
    {
        string? overridePath = Environment.GetEnvironmentVariable(DockerBinaryOverrideEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string resolvedOverride = ResolveExplicitExecutablePath(overridePath);
            EnsureExecutableExists(resolvedOverride);
            return resolvedOverride;
        }

        string[] executableNames = OperatingSystem.IsWindows()
            ? ["docker.exe", "podman.exe"]
            : ["docker", "podman"];

        string? resolvedPath = ResolveExecutableFromPath(executableNames);
        if (resolvedPath is not null)
        {
            return resolvedPath;
        }

        resolvedPath = ResolveExecutableFromPlatformFallbacks(executableNames);
        if (resolvedPath is not null)
        {
            return resolvedPath;
        }

        throw new FileNotFoundException(
            "A Docker-compatible container runtime was not found. Set SEDGEWRIGHT_DOCKER_BINARY to its fully qualified executable path.");
    }

    private static string ResolveExplicitExecutablePath(string configuredPath)
    {
        string trimmedPath = configuredPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmedPath))
        {
            throw new ArgumentException(
                $"{DockerBinaryOverrideEnvironmentVariable} must contain a fully qualified executable path.",
                DockerBinaryOverrideEnvironmentVariable);
        }

        if (OperatingSystem.IsWindows()
            && string.IsNullOrWhiteSpace(Path.GetExtension(trimmedPath)))
        {
            throw new ArgumentException(
                "The Docker-compatible executable path must include an extension on Windows.",
                DockerBinaryOverrideEnvironmentVariable);
        }

        return Path.GetFullPath(trimmedPath);
    }

    private static void EnsureExecutableExists(string executablePath)
    {
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException(
                $"Docker-compatible executable not found at '{executablePath}'.",
                executablePath);
        }
    }

    private static string? ResolveExecutableFromPath(string[] executableNames)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string normalizedDirectory = directory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(normalizedDirectory))
            {
                continue;
            }

            foreach (string executableName in executableNames)
            {
                string candidate = Path.Combine(normalizedDirectory, executableName);
                if (IsExecutableCandidate(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static string? ResolveExecutableFromPlatformFallbacks(string[] executableNames)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] fallbackDirectories;

        if (OperatingSystem.IsWindows())
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            fallbackDirectories =
            [
                Path.Combine(programFiles, "Docker", "Docker", "resources", "bin"),
                Path.Combine(programFiles, "RedHat", "Podman"),
                Path.Combine(localAppData, "Microsoft", "WinGet", "Links"),
                Path.Combine(userProfile, ".docker", "bin"),
            ];
        }
        else if (OperatingSystem.IsMacOS())
        {
            fallbackDirectories =
            [
                Path.Combine(userProfile, ".docker", "bin"),
                "/Applications/Docker.app/Contents/Resources/bin",
                "/opt/homebrew/bin",
                "/usr/local/bin",
                "/opt/podman/bin",
                "/usr/bin",
            ];
        }
        else
        {
            fallbackDirectories =
            [
                "/usr/bin",
                "/usr/local/bin",
                "/snap/bin",
                "/run/current-system/sw/bin",
            ];
        }

        foreach (string directory in fallbackDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            foreach (string executableName in executableNames)
            {
                string candidate = Path.Combine(directory, executableName);
                if (IsExecutableCandidate(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static bool IsExecutableCandidate(string candidate)
    {
        if (!File.Exists(candidate))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            UnixFileMode mode = File.GetUnixFileMode(candidate);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
