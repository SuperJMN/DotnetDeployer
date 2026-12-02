using System.CommandLine;
using System.CommandLine.Parsing;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Android;
using DotnetDeployer.Packaging.Godot;
using Serilog;

namespace DotnetDeployer.Tool.Services;

/// <summary>
/// <c>dotnetdeployer prepare</c>: installs the toolchains that the projects in a directory
/// need to build (Android SDK + JDK for Android projects, and Godot + export templates for
/// Godot projects) without packaging or publishing anything. Build hosts such as Fleet
/// workers run it before a plain <c>dotnet build</c>/<c>dotnet test</c> and read the
/// toolchain locations from <c>--env-file</c>.
/// </summary>
internal static class PrepareCommandFactory
{
    private static readonly string[] AndroidToolchainVariables = ["JAVA_HOME", "ANDROID_HOME", "ANDROID_SDK_ROOT"];

    public static Command Create(ILogger logger)
    {
        var directoryOption = new Option<DirectoryInfo?>("--directory")
        {
            Description = "Directory to scan for projects (defaults to the current directory)"
        };

        var envFileOption = new Option<FileInfo?>("--env-file")
        {
            Description = "File where the toolchain environment variables are written, one KEY=VALUE per line"
        };

        var command = new Command("prepare", "Install the toolchains needed to build the projects in a directory");
        command.Add(directoryOption);
        command.Add(envFileOption);

        command.SetAction(async (ParseResult parseResult, CancellationToken _) =>
        {
            var directory = parseResult.GetValue(directoryOption)?.FullName ?? Directory.GetCurrentDirectory();
            var envFile = parseResult.GetValue(envFileOption);

            var deployerConfig = TryLoadDeployerConfig(directory, logger);
            var androidProjects = AndroidProjectDiscovery.Find(directory).ToList();
            var godotProjects = GodotProjectDetector.FindProjects(directory);
            var extraEnv = new Dictionary<string, string>(StringComparer.Ordinal);

            var godotNeedsAndroid = false;
            if (godotProjects.Count > 0)
            {
                logger.Information("Preparing Godot toolchain for {Count} Godot project(s).", godotProjects.Count);
                var godotInstaller = new GodotToolchainInstaller();
                foreach (var godotProject in godotProjects)
                {
                    var metadataResult = GodotProjectParser.Parse(godotProject);
                    if (metadataResult.IsFailure)
                    {
                        logger.Error("Could not parse Godot project {Project}: {Error}", godotProject, metadataResult.Error);
                        return 1;
                    }

                    var toolchainResult = await godotInstaller.Ensure(metadataResult.Value, deployerConfig?.Godot, logger);
                    if (toolchainResult.IsFailure)
                    {
                        logger.Error("Could not prepare Godot toolchain: {Error}", toolchainResult.Error);
                        return 1;
                    }

                    extraEnv["GODOT"] = toolchainResult.Value.ExecutablePath;
                    extraEnv["GODOT_TEMPLATES"] = toolchainResult.Value.TemplatesDirectory;

                    var presetsPath = Path.Combine(metadataResult.Value.ProjectDirectory, "export_presets.cfg");
                    if (File.Exists(presetsPath) && GodotExportPresets.HasAndroidPreset(File.ReadAllText(presetsPath)))
                    {
                        godotNeedsAndroid = true;
                    }
                }
            }

            if (!godotNeedsAndroid && deployerConfig?.GitHub?.Packages is { Count: > 0 } configuredPackages)
            {
                godotNeedsAndroid = configuredPackages.Any(pkg =>
                    GodotProjectDetector.IsGodotProject(pkg.Project)
                    && pkg.Formats.Any(f => f.GetPackageType() is PackageType.Apk or PackageType.Aab));
            }

            var needsAndroid = androidProjects.Count > 0 || godotNeedsAndroid;
            if (!needsAndroid && godotProjects.Count == 0)
            {
                logger.Information("No Android or Godot projects found under {Directory}; nothing to prepare.", directory);
            }
            else if (needsAndroid)
            {
                var anchorProject = androidProjects.FirstOrDefault() ?? godotProjects.FirstOrDefault() ?? directory;
                logger.Information("Preparing the Android toolchain.");
                var result = await new AndroidPrerequisitesInstaller().Ensure(anchorProject, logger);
                if (result.IsFailure)
                {
                    logger.Error("Could not prepare the Android toolchain: {Error}", result.Error);
                    return 1;
                }
            }

            if (envFile is not null)
            {
                await WriteEnvFile(envFile, needsAndroid, extraEnv);
            }

            return 0;
        });

        return command;
    }

    private static DeployerConfig? TryLoadDeployerConfig(string directory, ILogger logger)
    {
        var configPath = Path.Combine(directory, "deployer.yaml");
        if (!File.Exists(configPath))
        {
            return null;
        }

        var read = new ConfigReader().Read(configPath);
        if (read.IsFailure)
        {
            logger.Warning("Could not parse {ConfigPath} during prepare: {Error}", configPath, read.Error);
            return null;
        }

        return read.Value;
    }

    private static async Task WriteEnvFile(
        FileInfo envFile,
        bool includeAndroidToolchain,
        IReadOnlyDictionary<string, string> extraVariables)
    {
        var lines = new List<string>();

        if (includeAndroidToolchain)
        {
            lines.AddRange(AndroidToolchainVariables
                .Select(name => (Name: name, Value: Environment.GetEnvironmentVariable(name)))
                .Where(variable => !string.IsNullOrEmpty(variable.Value))
                .Select(variable => $"{variable.Name}={variable.Value}"));
        }

        foreach (var (name, value) in extraVariables)
        {
            if (!string.IsNullOrEmpty(value))
            {
                lines.Add($"{name}={value}");
            }
        }

        envFile.Directory?.Create();
        await File.WriteAllLinesAsync(envFile.FullName, lines);
    }
}
