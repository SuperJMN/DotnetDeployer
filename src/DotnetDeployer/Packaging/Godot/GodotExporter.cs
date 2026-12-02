using System.Diagnostics;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Android;
using DotnetPackaging.Publish;
using DotnetProjectKit;
using Serilog;
using IOPath = System.IO.Path;

namespace DotnetDeployer.Packaging.Godot;

public sealed record GodotProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IGodotProcessRunner
{
    Task<Result<GodotProcessResult>> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        ILogger logger);
}

public sealed class DefaultGodotProcessRunner : IGodotProcessRunner
{
    public async Task<Result<GodotProcessResult>> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        ILogger logger)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        if (environmentVariables is not null)
        {
            foreach (var (key, value) in environmentVariables)
            {
                if (value is null)
                {
                    psi.Environment.Remove(key);
                }
                else
                {
                    psi.Environment[key] = value;
                }
            }
        }

        logger.Debug("Running: {FileName} {Args} (cwd={Cwd})", fileName, string.Join(" ", arguments), workingDirectory);

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return Result.Failure<GodotProcessResult>($"Failed to start process '{fileName}'.");
            }

            var stdoutLines = new List<string>();
            var stderrLines = new List<string>();

            var stdoutTask = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    stdoutLines.Add(line);
                    logger.Debug("[godot] {Line}", line);
                }
            });

            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync() is { } line)
                {
                    stderrLines.Add(line);
                    logger.Debug("[godot:err] {Line}", line);
                }
            });

            await Task.WhenAll(process.WaitForExitAsync(), stdoutTask, stderrTask);

            return Result.Success(new GodotProcessResult(
                process.ExitCode,
                string.Join(Environment.NewLine, stdoutLines),
                string.Join(Environment.NewLine, stderrLines)));
        }
        catch (Exception ex)
        {
            return Result.Failure<GodotProcessResult>($"Failed to execute '{fileName}': {ex.Message}");
        }
    }
}

public interface IGodotExporter
{
    Task<Result> RunBeforeExportHooksAsync(
        IReadOnlyList<string> commands,
        string workingDirectory,
        string projectDirectory,
        ILogger logger);

    Task<Result> ImportProjectAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ILogger logger);

    Task<Result<IDisposableContainer>> ExportDesktopAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ApplicationInfo applicationInfo,
        GodotExportPlatform platform,
        Architecture arch,
        bool embedPck,
        ILogger logger);

    Task<Result<GeneratedPackage>> ExportAndroidAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ApplicationInfo applicationInfo,
        PackageType packageType,
        string? androidPackageName,
        AndroidSigningConfig? signingConfig,
        string outputDir,
        ILogger logger);
}

/// <summary>
/// Exports Godot projects headlessly for Linux, Windows and Android while keeping
/// the repository's <c>export_presets.cfg</c> clean.
/// </summary>
public sealed class GodotExporter : IGodotExporter
{
    private readonly IGodotProcessRunner processRunner;
    private readonly AndroidPrerequisitesInstaller androidPrerequisites;

    public GodotExporter(
        IGodotProcessRunner? processRunner = null,
        AndroidPrerequisitesInstaller? androidPrerequisites = null)
    {
        this.processRunner = processRunner ?? new DefaultGodotProcessRunner();
        this.androidPrerequisites = androidPrerequisites ?? new AndroidPrerequisitesInstaller();
    }

    public async Task<Result> RunBeforeExportHooksAsync(
        IReadOnlyList<string> commands,
        string workingDirectory,
        string projectDirectory,
        ILogger logger)
    {
        var env = new Dictionary<string, string?>
        {
            ["GODOT_PROJECT_DIR"] = projectDirectory
        };

        foreach (var rawCommand in commands)
        {
            if (string.IsNullOrWhiteSpace(rawCommand))
            {
                continue;
            }

            logger.Information("Running beforeExport hook: {Command}", rawCommand);

            var (shell, shellArgs) = OperatingSystem.IsWindows()
                ? ("cmd.exe", (IReadOnlyList<string>)["/c", rawCommand])
                : ("/bin/sh", (IReadOnlyList<string>)["-c", rawCommand]);

            var runResult = await processRunner.RunAsync(shell, shellArgs, workingDirectory, env, logger);
            if (runResult.IsFailure)
            {
                return Result.Failure($"beforeExport hook failed to start: {runResult.Error}");
            }

            if (runResult.Value.ExitCode != 0)
            {
                var detail = FormatProcessFailure(runResult.Value);
                return Result.Failure($"beforeExport hook '{rawCommand}' exited with code {runResult.Value.ExitCode}: {detail}");
            }
        }

        return Result.Success();
    }

    public async Task<Result> ImportProjectAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ILogger logger)
    {
        logger.Information("Importing Godot project assets for {Project}…", metadata.DisplayName);

        var runResult = await processRunner.RunAsync(
            toolchain.ExecutablePath,
            ["--headless", "--path", metadata.ProjectDirectory, "--import", "--quit"],
            metadata.ProjectDirectory,
            environmentVariables: null,
            logger);

        if (runResult.IsFailure)
        {
            return Result.Failure($"Godot --import failed: {runResult.Error}");
        }

        if (runResult.Value.ExitCode != 0)
        {
            // Godot --import can exit with code 0 normally; non-zero usually indicates broken resources/scripts.
            logger.Warning("Godot --import exited with code {Code}: {Detail}",
                runResult.Value.ExitCode, FormatProcessFailure(runResult.Value));
        }

        return Result.Success();
    }

    public async Task<Result<IDisposableContainer>> ExportDesktopAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ApplicationInfo applicationInfo,
        GodotExportPlatform platform,
        Architecture arch,
        bool embedPck,
        ILogger logger)
    {
        if (platform is not (GodotExportPlatform.Linux or GodotExportPlatform.Windows))
        {
            return Result.Failure<IDisposableContainer>($"Unsupported Godot desktop export platform: {platform}");
        }

        var exportDir = Directory.CreateDirectory(
            IOPath.Combine(IOPath.GetTempPath(), $"dotnet-deployer-godot-{Guid.NewGuid():N}")).FullName;

        var executableFileName = platform == GodotExportPlatform.Windows
            ? $"{applicationInfo.ExecutableName.Value}.exe"
            : applicationInfo.ExecutableName.Value;

        var exportOutputPath = IOPath.Combine(exportDir, executableFileName);
        var target = new GodotExportTarget(
            Platform: platform,
            Architecture: arch,
            PackageType: platform == GodotExportPlatform.Windows ? PackageType.WindowsZip : PackageType.AppImage,
            DisplayName: applicationInfo.DisplayName.Value,
            Version: applicationInfo.Version.Value,
            ExportOutputRelativePath: exportOutputPath,
            AndroidPackageName: null,
            RequiresGradleBuild: false,
            EmbedPck: embedPck,
            HostIsWindows: OperatingSystem.IsWindows());

        var presetsPath = IOPath.Combine(metadata.ProjectDirectory, "export_presets.cfg");
        var existingPresets = File.Exists(presetsPath) ? await File.ReadAllTextAsync(presetsPath) : null;
        var prepared = GodotExportPresets.Prepare(existingPresets, target);

        logger.Information("Exporting Godot {Platform} ({Arch}) for {Project}…",
            platform, arch, applicationInfo.DisplayName.Value);

        var runResult = await RunWithTemporaryPresetsAsync(
            presetsPath,
            existingPresets,
            prepared.PresetsFileContent,
            () => processRunner.RunAsync(
                toolchain.ExecutablePath,
                ["--headless", "--path", metadata.ProjectDirectory, "--export-release", prepared.PresetName, exportOutputPath],
                metadata.ProjectDirectory,
                environmentVariables: null,
                logger));

        if (runResult.IsFailure)
        {
            TryDeleteDirectory(exportDir);
            return Result.Failure<IDisposableContainer>($"Godot export failed: {runResult.Error}");
        }

        if (runResult.Value.ExitCode != 0 || !File.Exists(exportOutputPath))
        {
            var detail = FormatProcessFailure(runResult.Value);
            TryDeleteDirectory(exportDir);
            return Result.Failure<IDisposableContainer>(
                $"Godot {platform} ({arch}) export failed (exit {runResult.Value.ExitCode}): {detail}");
        }

        if (platform == GodotExportPlatform.Linux && !OperatingSystem.IsWindows())
        {
            EnsureUnixExecutable(exportOutputPath);
        }

        return Result.Success<IDisposableContainer>(new DisposableDirectoryContainer(exportDir, logger));
    }

    public async Task<Result<GeneratedPackage>> ExportAndroidAsync(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ApplicationInfo applicationInfo,
        PackageType packageType,
        string? androidPackageName,
        AndroidSigningConfig? signingConfig,
        string outputDir,
        ILogger logger)
    {
        if (packageType is not (PackageType.Apk or PackageType.Aab))
        {
            return Result.Failure<GeneratedPackage>($"Unsupported Godot Android package type: {packageType}");
        }

        var signingResult = AndroidSigningHelper.Create(signingConfig, logger);
        if (signingResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(signingResult.Error);
        }

        using var signing = signingResult.Value;

        var tempDir = Directory.CreateDirectory(
            IOPath.Combine(IOPath.GetTempPath(), $"dotnet-deployer-godot-android-{Guid.NewGuid():N}")).FullName;

        try
        {
            var extension = packageType == PackageType.Aab ? "aab" : "apk";
            var tempOutputPath = IOPath.Combine(tempDir, $"{applicationInfo.ExecutableName.Value}.{extension}");

            var target = new GodotExportTarget(
                Platform: GodotExportPlatform.Android,
                Architecture: Architecture.X64,
                PackageType: packageType,
                DisplayName: applicationInfo.DisplayName.Value,
                Version: applicationInfo.Version.Value,
                ExportOutputRelativePath: tempOutputPath,
                AndroidPackageName: androidPackageName,
                RequiresGradleBuild: metadata.RequiresNet10AndroidWorkarounds || packageType == PackageType.Aab,
                EmbedPck: false,
                HostIsWindows: OperatingSystem.IsWindows());

            var presetsPath = IOPath.Combine(metadata.ProjectDirectory, "export_presets.cfg");
            var existingPresets = File.Exists(presetsPath) ? await File.ReadAllTextAsync(presetsPath) : null;
            var prepared = GodotExportPresets.Prepare(existingPresets, target);

            if (prepared.UsesGradleBuild)
            {
                var templateResult = GodotAndroidTemplatePreparer.PrepareGradleTemplate(
                    metadata.ProjectDirectory,
                    toolchain.TemplatesDirectory,
                    prepared.ShowInAndroidTv,
                    logger);

                if (templateResult.IsFailure)
                {
                    return Result.Failure<GeneratedPackage>(templateResult.Error);
                }

                var configGradlePath = IOPath.Combine(metadata.ProjectDirectory, "android", "build", "config.gradle");
                if (File.Exists(configGradlePath))
                {
                    var (compileSdk, buildTools) = GodotAndroidTemplatePreparer.ReadGradleSdkRequirements(
                        await File.ReadAllTextAsync(configGradlePath));
                    var sdkPackagesResult = await androidPrerequisites.EnsureSdkPackages(compileSdk, buildTools, logger);
                    if (sdkPackagesResult.IsFailure)
                    {
                        return Result.Failure<GeneratedPackage>(sdkPackagesResult.Error);
                    }
                }
            }

            var env = new Dictionary<string, string?>();
            if (metadata.RequiresNet10AndroidWorkarounds)
            {
                env["UseMonoRuntime"] = "true";
            }

            // Avoid Android Gradle Plugin errors caused by conflicting ANDROID_HOME vs
            // ANDROID_SDK_ROOT when Godot overrides ANDROID_HOME from editor_settings.
            var resolvedAndroidSdk = Environment.GetEnvironmentVariable("ANDROID_HOME")
                                     ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
            var resolvedJavaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
            env["ANDROID_SDK_ROOT"] = null;
            if (!string.IsNullOrWhiteSpace(resolvedAndroidSdk))
            {
                env["ANDROID_HOME"] = resolvedAndroidSdk;
            }
            if (!string.IsNullOrWhiteSpace(resolvedJavaHome))
            {
                env["JAVA_HOME"] = resolvedJavaHome;
            }

            string? debugKeystorePath = null;
            string exportFlag;
            if (signing.IsConfigured)
            {
                logger.Information("Godot {Type} will be release-signed (package={PackageName})",
                    packageType, prepared.AndroidPackageName);

                if (!string.Equals(signing.StorePassword, signing.KeyPassword, StringComparison.Ordinal))
                {
                    logger.Warning(
                        "Godot's Android exporter uses a single release password (GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD). " +
                        "storePassword and keyPassword differ; passing storePassword.");
                }

                env["GODOT_ANDROID_KEYSTORE_RELEASE_PATH"] = signing.KeystorePath!;
                env["GODOT_ANDROID_KEYSTORE_RELEASE_USER"] = signing.KeyAlias!;
                env["GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD"] = signing.StorePassword!;
                exportFlag = "--export-release";
            }
            else
            {
                var debugKeystoreResult = await GodotAndroidTemplatePreparer.EnsureDebugKeystoreAsync(
                    resolvedJavaHome,
                    logger);
                if (debugKeystoreResult.IsFailure)
                {
                    return Result.Failure<GeneratedPackage>(debugKeystoreResult.Error);
                }

                debugKeystorePath = debugKeystoreResult.Value;
                env["GODOT_ANDROID_KEYSTORE_DEBUG_PATH"] = debugKeystorePath;
                env["GODOT_ANDROID_KEYSTORE_DEBUG_USER"] = "androiddebugkey";
                env["GODOT_ANDROID_KEYSTORE_DEBUG_PASSWORD"] = "android";
                exportFlag = "--export-debug";
            }

            if (OperatingSystem.IsLinux())
            {
                var xdgConfigDir = GodotAndroidTemplatePreparer.WriteIsolatedEditorSettings(
                    IOPath.Combine(tempDir, "xdg-config"),
                    toolchain.Version,
                    resolvedAndroidSdk,
                    resolvedJavaHome,
                    debugKeystorePath);
                env["XDG_CONFIG_HOME"] = xdgConfigDir;
            }

            logger.Information("Exporting Godot {Type} for {Project} ({Mode})…",
                packageType, applicationInfo.DisplayName.Value, signing.IsConfigured ? "release" : "debug");

            var projectGodotPath = metadata.ProjectFilePath;
            var originalProjectGodot = await File.ReadAllTextAsync(projectGodotPath);
            var (effectiveProjectGodot, patchedEtc2) = GodotProjectParser.EnsureAndroidEtc2Compression(originalProjectGodot);
            if (patchedEtc2)
            {
                logger.Warning(
                    "project.godot does not enable textures/vram_compression/import_etc2_astc=true " +
                    "(required by Godot for Android export). Enabling it temporarily for this export; " +
                    "consider enabling it permanently in Project Settings → Rendering → Textures → VRAM Compression.");
            }

            var runResult = await RunWithTemporaryFileOverrideAsync(
                projectGodotPath,
                patchedEtc2 ? originalProjectGodot : null,
                patchedEtc2 ? effectiveProjectGodot : null,
                async () =>
                {
                    if (patchedEtc2)
                    {
                        await ImportProjectAsync(toolchain, metadata, logger);
                    }

                    return await RunWithTemporaryPresetsAsync(
                        presetsPath,
                        existingPresets,
                        prepared.PresetsFileContent,
                        () => processRunner.RunAsync(
                            toolchain.ExecutablePath,
                            ["--headless", "--path", metadata.ProjectDirectory, exportFlag, prepared.PresetName, tempOutputPath],
                            metadata.ProjectDirectory,
                            env,
                            logger));
                });

            if (runResult.IsFailure)
            {
                return Result.Failure<GeneratedPackage>($"Godot Android export failed: {runResult.Error}");
            }

            if (runResult.Value.ExitCode != 0 || !File.Exists(tempOutputPath))
            {
                var detail = FormatProcessFailure(runResult.Value);
                return Result.Failure<GeneratedPackage>(
                    $"Godot {packageType} export failed (exit {runResult.Value.ExitCode}): {detail}");
            }

            Directory.CreateDirectory(outputDir);
            var fileName = PackageNaming.GetFileName(
                applicationInfo.DisplayName.Value,
                applicationInfo.Version.Value,
                packageType,
                Architecture.X64);
            var destPath = IOPath.Combine(outputDir, fileName);
            File.Copy(tempOutputPath, destPath, overwrite: true);

            return Result.Success(new GeneratedPackage
            {
                FileName = fileName,
                Type = packageType,
                Architecture = Architecture.X64,
                Content = PackageContent.FromFile(destPath)
            });
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static async Task<Result<T>> RunWithTemporaryFileOverrideAsync<T>(
        string filePath,
        string? originalContent,
        string? temporaryContent,
        Func<Task<Result<T>>> action)
    {
        if (temporaryContent is null)
        {
            return await action();
        }

        await File.WriteAllTextAsync(filePath, temporaryContent);
        try
        {
            return await action();
        }
        finally
        {
            try
            {
                if (originalContent is not null)
                {
                    await File.WriteAllTextAsync(filePath, originalContent);
                }
            }
            catch
            {
                // best effort restoration
            }
        }
    }

    private static async Task<Result<T>> RunWithTemporaryPresetsAsync<T>(
        string presetsPath,
        string? originalContent,
        string temporaryContent,
        Func<Task<Result<T>>> action)
    {
        await File.WriteAllTextAsync(presetsPath, temporaryContent);
        try
        {
            return await action();
        }
        finally
        {
            try
            {
                if (originalContent is not null)
                {
                    await File.WriteAllTextAsync(presetsPath, originalContent);
                }
                else if (File.Exists(presetsPath))
                {
                    File.Delete(presetsPath);
                }
            }
            catch
            {
                // best effort restoration
            }
        }
    }

    private static string FormatProcessFailure(GodotProcessResult result)
    {
        var text = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return "(no output)";
        }

        return string.Join(" | ", lines.TakeLast(10));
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
