using System.Diagnostics;
using System.Xml.Linq;
using Spectre.Console;

namespace Observability.Tools.SchemaExporter;

public static class TargetResolver
{
    public static string ResolveToAssembly(string path, string configuration, bool autoBuild)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Target path cannot be empty.", nameof(path));

        string fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            throw new FileNotFoundException(
                $"Target file or project not found: '{fullPath}'",
                fullPath
            );

        // 1. Direct DLL target
        if (fullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return fullPath;
        }

        // 2. Directory target -> discover single .csproj
        if (Directory.Exists(fullPath))
        {
            var projects = Directory.GetFiles(fullPath, "*.csproj");
            if (projects.Length == 0)
                throw new FileNotFoundException(
                    $"No .csproj file found in directory: '{fullPath}'"
                );
            if (projects.Length > 1)
                throw new InvalidOperationException(
                    $"Multiple .csproj files found in '{fullPath}'. Specify the project explicitly."
                );

            fullPath = projects[0];
        }

        // 3. Project (.csproj) target
        if (fullPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            // Fast-path: try to resolve candidate target DLL via convention (<1ms)
            string? targetPath = TryFastResolveTargetPath(fullPath, configuration);

            // Fallback: spawn MSBuild evaluation only if fast-path candidate wasn't found
            if (targetPath == null || !File.Exists(targetPath))
            {
                targetPath = QueryTargetPath(fullPath, configuration);
            }

            // Check if binary is newer than project file and all C# source files
            bool isUpToDate = IsProjectUpToDate(fullPath, targetPath);

            if (autoBuild && !isUpToDate)
            {
                AnsiConsole.MarkupLine(
                    $"[dim]Building project (changes detected):[/] [bold]{Path.GetFileName(fullPath)}[/] ({configuration})..."
                );
                BuildProject(fullPath, configuration);

                if (!File.Exists(targetPath))
                {
                    targetPath = QueryTargetPath(fullPath, configuration);
                    if (!File.Exists(targetPath))
                    {
                        throw new FileNotFoundException(
                            $"Build completed but target assembly was not found at '{targetPath}'",
                            targetPath
                        );
                    }
                }
            }
            else if (!File.Exists(targetPath))
            {
                throw new FileNotFoundException(
                    $"Target assembly '{targetPath}' does not exist. Run with -b or build project first.",
                    targetPath
                );
            }

            return targetPath;
        }

        throw new NotSupportedException(
            $"Unsupported target type: '{Path.GetExtension(fullPath)}'. Must be .dll or .csproj."
        );
    }

    private static string? TryFastResolveTargetPath(string projectPath, string configuration)
    {
        try
        {
            var doc = XDocument.Load(projectPath);
            string? targetFramework = doc.Descendants("TargetFramework")
                .FirstOrDefault()
                ?.Value.Trim();
            if (string.IsNullOrWhiteSpace(targetFramework))
                return null; // Multi-targeting or custom props file; defer to MSBuild

            string assemblyName =
                doc.Descendants("AssemblyName").FirstOrDefault()?.Value.Trim()
                ?? Path.GetFileNameWithoutExtension(projectPath);

            string projectDir = Path.GetDirectoryName(projectPath)!;
            string candidate = Path.Combine(
                projectDir,
                "bin",
                configuration,
                targetFramework,
                $"{assemblyName}.dll"
            );
            return candidate;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsProjectUpToDate(string projectPath, string targetPath)
    {
        if (!File.Exists(targetPath))
            return false;

        DateTime targetTime = File.GetLastWriteTimeUtc(targetPath);

        // Project file modified after compilation
        if (File.GetLastWriteTimeUtc(projectPath) > targetTime)
            return false;

        string projectDir = Path.GetDirectoryName(projectPath)!;

        // Check if any source file was touched after compilation
        foreach (
            string file in Directory.EnumerateFiles(projectDir, "*.cs", SearchOption.AllDirectories)
        )
        {
            string relative = Path.GetRelativePath(projectDir, file);
            if (
                relative.StartsWith(
                    "bin" + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase
                )
                || relative.StartsWith(
                    "obj" + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                continue;
            }

            if (File.GetLastWriteTimeUtc(file) > targetTime)
                return false;
        }

        return true;
    }

    private static string QueryTargetPath(string projectPath, string configuration)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            ArgumentList =
            {
                "msbuild",
                projectPath,
                "-getProperty:TargetPath",
                $"-property:Configuration={configuration}",
                "-nologo",
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to spawn dotnet process.");
        string output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
        {
            string error = process.StandardError.ReadToEnd();
            throw new InvalidOperationException(
                $"Failed to evaluate TargetPath for '{projectPath}': {error}"
            );
        }

        string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        return lines[^1].Trim();
    }

    private static void BuildProject(string projectPath, string configuration)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "build", projectPath, "-c", configuration, "--nologo", "-v", "q" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to invoke dotnet build.");
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            string error = process.StandardError.ReadToEnd();
            string stdOut = process.StandardOutput.ReadToEnd();
            throw new InvalidOperationException(
                $"Build failed for '{projectPath}':\n{stdOut}\n{error}"
            );
        }
    }
}
