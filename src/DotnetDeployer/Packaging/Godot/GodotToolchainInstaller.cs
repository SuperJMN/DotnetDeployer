using System.IO.Compression;
using System.Runtime.InteropServices;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using Serilog;
using IOPath = System.IO.Path;
using RuntimeArch = System.Runtime.InteropServices.Architecture;

namespace DotnetDeployer.Packaging.Godot;

public sealed record GodotToolchain(
    string ExecutablePath,
    string TemplatesDirectory,
    string Version,
    string Flavor,
    bool IsDotNet);

public sealed record GodotDownloadSpec(
    string ReleaseTag,
    string BinaryUrl,
    string BinaryArchiveName,
    string TemplatesUrl,
    string TemplatesArchiveName,
    string TemplatesSubdirectoryName,
    string InstallSubdirectoryName);

public interface IGodotToolchainInstaller
{
    Task<Result<GodotToolchain>> Ensure(
        GodotProjectMetadata metadata,
        GodotConfig? config,
        ILogger logger);
}

/// <summary>
/// Resolves or downloads the matching Godot headless executable and export templates.
/// Reuses existing installations under <c>$HOME/.local/opt/godot-*</c>, <c>GODOT</c>,
/// and <c>$XDG_DATA_HOME/godot/export_templates</c> before fetching from GitHub Releases.
/// </summary>
public sealed class GodotToolchainInstaller : IGodotToolchainInstaller
{
    private readonly Func<string, string?> getEnv;

    public GodotToolchainInstaller(Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
    }

    public async Task<Result<GodotToolchain>> Ensure(
        GodotProjectMetadata metadata,
        GodotConfig? config,
        ILogger logger)
    {
        var versionResult = ResolveVersion(metadata, config);
        if (versionResult.IsFailure)
        {
            return Result.Failure<GodotToolchain>(versionResult.Error);
        }

        var (version, flavor) = ParseVersionAndFlavor(versionResult.Value);
        var isDotNet = config?.DotNet ?? metadata.UsesDotNet;

        var hostOs = OperatingSystem.IsWindows() ? OSPlatform.Windows
            : OperatingSystem.IsMacOS() ? OSPlatform.OSX
            : OSPlatform.Linux;
        var hostArch = RuntimeInformation.OSArchitecture;

        var specResult = BuildDownloadSpec(version, flavor, isDotNet, hostOs, hostArch);
        if (specResult.IsFailure)
        {
            return Result.Failure<GodotToolchain>(specResult.Error);
        }

        var spec = specResult.Value;

        var executableResult = await EnsureExecutable(spec, isDotNet, config, logger);
        if (executableResult.IsFailure)
        {
            return Result.Failure<GodotToolchain>(executableResult.Error);
        }

        var templatesResult = await EnsureTemplates(spec, config, logger);
        if (templatesResult.IsFailure)
        {
            return Result.Failure<GodotToolchain>(templatesResult.Error);
        }

        return Result.Success(new GodotToolchain(
            ExecutablePath: executableResult.Value,
            TemplatesDirectory: templatesResult.Value,
            Version: version,
            Flavor: flavor,
            IsDotNet: isDotNet));
    }

    public static Result<string> ResolveVersion(GodotProjectMetadata metadata, GodotConfig? config)
    {
        if (!string.IsNullOrWhiteSpace(config?.Version))
        {
            return Result.Success(config.Version.Trim());
        }

        if (!string.IsNullOrWhiteSpace(metadata.SdkVersion))
        {
            return Result.Success(metadata.SdkVersion.Trim());
        }

        var hint = string.IsNullOrWhiteSpace(metadata.FeatureVersion)
            ? "e.g. '4.5.2'"
            : $"e.g. '{metadata.FeatureVersion}.2' (project.godot only declares '{metadata.FeatureVersion}')";

        return Result.Failure<string>(
            $"Could not determine the exact Godot version for '{metadata.ProjectFilePath}'. " +
            $"Set 'godot.version' in deployer.yaml ({hint}).");
    }

    public static (string Version, string Flavor) ParseVersionAndFlavor(string rawVersion)
    {
        var trimmed = rawVersion.Trim();
        var dashIndex = trimmed.IndexOf('-');
        if (dashIndex > 0 && dashIndex < trimmed.Length - 1)
        {
            return (trimmed[..dashIndex], trimmed[(dashIndex + 1)..]);
        }

        return (trimmed, "stable");
    }

    public static Result<GodotDownloadSpec> BuildDownloadSpec(
        string version,
        string flavor,
        bool isDotNet,
        OSPlatform os,
        RuntimeArch arch)
    {
        var releaseTag = $"{version}-{flavor}";
        var baseUrl = $"https://github.com/godotengine/godot/releases/download/{releaseTag}";
        var templatesSubdir = isDotNet ? $"{version}.{flavor}.mono" : $"{version}.{flavor}";
        var installSubdir = isDotNet ? $"godot-{version}-mono" : $"godot-{version}";
        var templatesArchive = isDotNet
            ? $"Godot_v{version}-{flavor}_mono_export_templates.tpz"
            : $"Godot_v{version}-{flavor}_export_templates.tpz";

        string? binaryArchive = null;
        if (os == OSPlatform.Linux)
        {
            binaryArchive = (isDotNet, arch) switch
            {
                (false, RuntimeArch.X64) => $"Godot_v{version}-{flavor}_linux.x86_64.zip",
                (false, RuntimeArch.Arm64) => $"Godot_v{version}-{flavor}_linux.arm64.zip",
                (true, RuntimeArch.X64) => $"Godot_v{version}-{flavor}_mono_linux_x86_64.zip",
                (true, RuntimeArch.Arm64) => $"Godot_v{version}-{flavor}_mono_linux_arm64.zip",
                _ => null
            };
        }
        else if (os == OSPlatform.Windows)
        {
            binaryArchive = (isDotNet, arch) switch
            {
                (false, RuntimeArch.X64) => $"Godot_v{version}-{flavor}_win64.exe.zip",
                (false, RuntimeArch.Arm64) => $"Godot_v{version}-{flavor}_windows_arm64.exe.zip",
                (true, RuntimeArch.X64) => $"Godot_v{version}-{flavor}_mono_win64.zip",
                (true, RuntimeArch.Arm64) => $"Godot_v{version}-{flavor}_mono_windows_arm64.zip",
                _ => null
            };
        }

        if (binaryArchive is null)
        {
            return Result.Failure<GodotDownloadSpec>(
                $"Automatic Godot download is not supported for host OS={os}, Arch={arch}. " +
                $"Install Godot manually and set 'godot.binary' or the GODOT environment variable.");
        }

        return Result.Success(new GodotDownloadSpec(
            ReleaseTag: releaseTag,
            BinaryUrl: $"{baseUrl}/{binaryArchive}",
            BinaryArchiveName: binaryArchive,
            TemplatesUrl: $"{baseUrl}/{templatesArchive}",
            TemplatesArchiveName: templatesArchive,
            TemplatesSubdirectoryName: templatesSubdir,
            InstallSubdirectoryName: installSubdir));
    }

    private async Task<Result<string>> EnsureExecutable(
        GodotDownloadSpec spec,
        bool isDotNet,
        GodotConfig? config,
        ILogger logger)
    {
        var explicitBinary = !string.IsNullOrWhiteSpace(config?.Binary)
            ? config.Binary
            : getEnv("GODOT");

        if (!string.IsNullOrWhiteSpace(explicitBinary))
        {
            var fullExplicit = IOPath.GetFullPath(explicitBinary);
            if (File.Exists(fullExplicit))
            {
                logger.Information("Using configured Godot executable at {Executable}", fullExplicit);
                return Result.Success(fullExplicit);
            }

            return Result.Failure<string>($"Configured Godot executable not found: {fullExplicit}");
        }

        var installDir = IOPath.Combine(ResolveInstallRoot(), spec.InstallSubdirectoryName);
        var existing = FindExecutableInDirectory(installDir, isDotNet);
        if (existing is not null)
        {
            logger.Information("Using cached Godot executable at {Executable}", existing);
            return Result.Success(existing);
        }

        Directory.CreateDirectory(installDir);
        var staging = IOPath.Combine(installDir, $".staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var archivePath = IOPath.Combine(staging, spec.BinaryArchiveName);

        try
        {
            logger.Information("Downloading Godot ({Tag}, dotnet={IsDotNet}) from {Url}…",
                spec.ReleaseTag, isDotNet, spec.BinaryUrl);
            await DownloadFileAsync(spec.BinaryUrl, archivePath, spec.BinaryArchiveName, logger);

            logger.Information("Extracting Godot to {InstallDir}…", installDir);
            ZipFile.ExtractToDirectory(archivePath, installDir, overwriteFiles: true);

            var extractedExe = FindExecutableInDirectory(installDir, isDotNet);
            if (extractedExe is null)
            {
                return Result.Failure<string>(
                    $"Godot archive extracted to '{installDir}', but no Godot executable was found.");
            }

            EnsureUnixExecutable(extractedExe);
            logger.Information("Godot ready at {Executable}", extractedExe);
            return Result.Success(extractedExe);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>($"Failed to install Godot from '{spec.BinaryUrl}': {ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private async Task<Result<string>> EnsureTemplates(
        GodotDownloadSpec spec,
        GodotConfig? config,
        ILogger logger)
    {
        var explicitTemplates = !string.IsNullOrWhiteSpace(config?.TemplatesDir)
            ? config.TemplatesDir
            : getEnv("GODOT_TEMPLATES");

        if (!string.IsNullOrWhiteSpace(explicitTemplates))
        {
            var fullExplicit = IOPath.GetFullPath(explicitTemplates);
            if (LooksLikeValidTemplatesDir(fullExplicit))
            {
                logger.Information("Using configured Godot export templates at {TemplatesDir}", fullExplicit);
                return Result.Success(fullExplicit);
            }

            return Result.Failure<string>($"Configured Godot export templates directory is missing or incomplete: {fullExplicit}");
        }

        var templatesRoot = ResolveTemplatesRoot();
        var templatesDir = IOPath.Combine(templatesRoot, spec.TemplatesSubdirectoryName);
        if (LooksLikeValidTemplatesDir(templatesDir))
        {
            logger.Information("Using cached Godot export templates at {TemplatesDir}", templatesDir);
            return Result.Success(templatesDir);
        }

        Directory.CreateDirectory(templatesRoot);
        var staging = IOPath.Combine(templatesRoot, $".staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var archivePath = IOPath.Combine(staging, spec.TemplatesArchiveName);

        try
        {
            logger.Information("Downloading Godot export templates from {Url}…", spec.TemplatesUrl);
            await DownloadFileAsync(spec.TemplatesUrl, archivePath, spec.TemplatesArchiveName, logger);

            var extractRoot = IOPath.Combine(staging, "extract");
            Directory.CreateDirectory(extractRoot);
            logger.Information("Extracting Godot export templates to {TemplatesDir}…", templatesDir);
            ZipFile.ExtractToDirectory(archivePath, extractRoot, overwriteFiles: true);

            var nestedTemplates = IOPath.Combine(extractRoot, "templates");
            var sourceDir = Directory.Exists(nestedTemplates) ? nestedTemplates : extractRoot;

            if (Directory.Exists(templatesDir))
            {
                Directory.Delete(templatesDir, recursive: true);
            }

            Directory.Move(sourceDir, templatesDir);

            // Preserve executable bits on Linux/Windows template binaries on Unix hosts.
            if (!OperatingSystem.IsWindows())
            {
                foreach (var file in Directory.EnumerateFiles(templatesDir))
                {
                    var name = IOPath.GetFileName(file);
                    if (name.StartsWith("linux_", StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureUnixExecutable(file);
                    }
                }
            }

            if (!LooksLikeValidTemplatesDir(templatesDir))
            {
                return Result.Failure<string>(
                    $"Godot export templates extracted to '{templatesDir}', but version.txt was not found.");
            }

            logger.Information("Godot export templates ready at {TemplatesDir}", templatesDir);
            return Result.Success(templatesDir);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>($"Failed to install Godot export templates from '{spec.TemplatesUrl}': {ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private string ResolveInstallRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = getEnv("LOCALAPPDATA")
                               ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return IOPath.Combine(localAppData, "godot-deployer");
        }

        var home = ResolveHomeDir();
        return IOPath.Combine(home, ".local", "opt");
    }

    private string ResolveTemplatesRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = getEnv("APPDATA")
                          ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return IOPath.Combine(appData, "Godot", "export_templates");
        }

        if (OperatingSystem.IsMacOS())
        {
            return IOPath.Combine(ResolveHomeDir(), "Library", "Application Support", "Godot", "export_templates");
        }

        var xdgDataHome = getEnv("XDG_DATA_HOME");
        var dataBase = !string.IsNullOrWhiteSpace(xdgDataHome)
            ? xdgDataHome
            : IOPath.Combine(ResolveHomeDir(), ".local", "share");

        return IOPath.Combine(dataBase, "godot", "export_templates");
    }

    private string ResolveHomeDir() =>
        getEnv("HOME")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string? FindExecutableInDirectory(string directory, bool isDotNet)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var candidates = Directory.EnumerateFiles(directory, "Godot_*", SearchOption.AllDirectories)
            .Where(path =>
            {
                var fileName = IOPath.GetFileName(path);
                if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".tpz", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith("_console.exe", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".console.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (OperatingSystem.IsWindows())
                {
                    return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                }

                return fileName.Contains("linux", StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(path =>
                isDotNet == IOPath.GetFileName(path).Contains("mono", StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => path.Length)
            .ToList();

        return candidates.FirstOrDefault();
    }

    private static bool LooksLikeValidTemplatesDir(string dir) =>
        Directory.Exists(dir) && File.Exists(IOPath.Combine(dir, "version.txt"));

    private static async Task DownloadFileAsync(string url, string destinationPath, string displayName, ILogger logger)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DotnetDeployer");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var src = await response.Content.ReadAsStreamAsync();
        await using var dst = File.Create(destinationPath);

        var buffer = new byte[81920];
        long downloaded = 0;
        var nextPercentLog = 10;
        long nextBytesLog = 100L * 1024 * 1024;

        int read;
        while ((read = await src.ReadAsync(buffer)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read));
            downloaded += read;

            if (totalBytes is > 0)
            {
                var percent = (int)(downloaded * 100 / totalBytes.Value);
                if (percent >= nextPercentLog)
                {
                    logger.Information("Downloading {File}: {Percent}% ({DownloadedMb:F0}/{TotalMb:F0} MB)",
                        displayName, percent, downloaded / (1024.0 * 1024.0), totalBytes.Value / (1024.0 * 1024.0));
                    nextPercentLog = ((percent / 10) + 1) * 10;
                }
            }
            else if (downloaded >= nextBytesLog)
            {
                logger.Information("Downloading {File}: {DownloadedMb:F0} MB…",
                    displayName, downloaded / (1024.0 * 1024.0));
                nextBytesLog += 100L * 1024 * 1024;
            }
        }
    }

    private static void EnsureUnixExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch
        {
            // best effort
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // best effort
        }
    }
}
