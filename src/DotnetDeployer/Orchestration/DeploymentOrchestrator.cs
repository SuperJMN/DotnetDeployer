using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using DotnetDeployer.Msbuild;
using DotnetDeployer.Packaging;
using DotnetDeployer.Packaging.Godot;
using DotnetDeployer.Versioning;
using DotnetProjectKit;
using DotnetPackaging.Publish;
using Serilog;
using Zafiro.Commands;
using Zafiro.DivineBytes;
using ICommand = Zafiro.Commands.ICommand;
using IContainer = Zafiro.DivineBytes.IContainer;
using Path = System.IO.Path;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Orchestration;

/// <summary>
/// Main orchestrator that coordinates the deployment process.
/// </summary>
public class DeploymentOrchestrator
{
    private readonly IConfigReader configReader;
    private readonly IApplicationInfoProvider applicationInfoProvider;
    private readonly PackageGeneratorFactory generatorFactory;
    private readonly INuGetDeployer nugetDeployer;
    private readonly IGitHubReleaseDeployer githubDeployer;
    private readonly IGitHubPagesDeployer githubPagesDeployer;
    private readonly IMicrosoftStoreDeployer microsoftStoreDeployer;
    private readonly GitVersionService gitVersionService;
    private readonly Packaging.Android.AndroidPrerequisitesInstaller androidPrerequisites;
    private readonly IGodotToolchainInstaller godotToolchainInstaller;
    private readonly IGodotExporter godotExporter;
    private readonly ICommand command;
    private readonly IPhaseReporter phases;
    private readonly IPublisher packagePublisher;

    public DeploymentOrchestrator(
        ILogger? logger = null,
        ICommand? command = null,
        IConfigReader? configReader = null,
        IApplicationInfoProvider? applicationInfoProvider = null,
        PackageGeneratorFactory? generatorFactory = null,
        INuGetDeployer? nugetDeployer = null,
        IGitHubReleaseDeployer? githubDeployer = null,
        IGitHubPagesDeployer? githubPagesDeployer = null,
        GitVersionService? gitVersionService = null,
        Packaging.Android.AndroidPrerequisitesInstaller? androidPrerequisites = null,
        IPhaseReporter? phaseReporter = null,
        IPublisher? packagePublisher = null,
        IGodotToolchainInstaller? godotToolchainInstaller = null,
        IGodotExporter? godotExporter = null,
        IMicrosoftStoreDeployer? microsoftStoreDeployer = null)
    {
        var cmd = command ?? new Command(Maybe.From(logger));

        this.command = cmd;
        this.configReader = configReader ?? new ConfigReader();
        this.applicationInfoProvider = applicationInfoProvider ?? new ProjectApplicationInfoProvider();
        this.generatorFactory = generatorFactory ?? new PackageGeneratorFactory(cmd);
        this.nugetDeployer = nugetDeployer ?? new NuGetDeployer(cmd);
        this.phases = phaseReporter ?? NullPhaseReporter.Instance;
        this.githubDeployer = githubDeployer ?? new GitHubReleaseDeployer(this.phases);
        this.githubPagesDeployer = githubPagesDeployer ?? new GitHubPagesDeployer(cmd);
        this.microsoftStoreDeployer = microsoftStoreDeployer ?? new MicrosoftStoreDeployer(cmd, this.phases);
        this.gitVersionService = gitVersionService ?? new GitVersionService(cmd);
        this.androidPrerequisites = androidPrerequisites ?? new Packaging.Android.AndroidPrerequisitesInstaller(cmd);
        this.godotToolchainInstaller = godotToolchainInstaller ?? new GodotToolchainInstaller();
        this.godotExporter = godotExporter ?? new GodotExporter(androidPrerequisites: this.androidPrerequisites);
        this.packagePublisher = packagePublisher ?? new DotnetPublisher(Maybe.From(logger));
    }

    public async Task<Result> Run(string configPath, DeployOptions options, ILogger logger)
    {
        phases.Info("meta.protocol", "1");
        logger.Information("Starting deployment from {ConfigPath}", configPath);

        return await configReader.Read(configPath)
            .Bind(async config =>
            {
                var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
                var errors = new List<string>();

                // Determine effective version early for logging and CI build naming
                Result<string> versionResult;
                using (var versionPhase = phases.BeginPhase("version.resolve"))
                {
                    versionResult = await DetermineVersion(configDir, options, logger);
                    if (versionResult.IsFailure)
                        versionPhase.MarkFailure();
                }
                if (versionResult.IsFailure)
                    return Result.Failure(versionResult.Error);

                var version = versionResult.Value;
                logger.Information("Effective version: {Version}", version);

                // Emit Azure Pipelines build naming command (##vso pattern)
                // This will be recognized by Azure DevOps and update the build number
                Console.WriteLine($"##vso[build.updatebuildnumber]{version}");

                // Debug: log config
                logger.Debug("Config loaded: NuGet={NuGet}, GitHub={GitHub}",
                    config.NuGet?.Enabled ?? false,
                    config.GitHub?.Enabled ?? false);
                logger.Debug("GitHub packages count: {Count}", config.GitHub?.Packages?.Count ?? 0);

                if (config.GitHub is not null && (options.PackageOnly || config.GitHub.Enabled))
                {
                    var updateSettings = ValidateAppImageUpdateSettings(config.GitHub);
                    if (updateSettings.IsFailure)
                        return Result.Failure(updateSettings.Error);
                }

                var microsoftStore = options.PackageOnly || config.MicrosoftStore?.Enabled != true
                    ? Maybe<MicrosoftStoreConfig>.None
                    : config.MicrosoftStore;
                if (microsoftStore.HasValue && !StoreProjects(config.GitHub).Any())
                    return Result.Failure("Invalid configuration: 'microsoftStore' needs an msix format with 'msix.store: true' in github.packages.");

                GitHubConfig? packageOnlyConfig = null;
                if (options.PackageOnly)
                {
                    var packageConfigResult = PackageOnlyConfigBuilder.Build(
                        config.GitHub,
                        options.PackageProject,
                        options.PackageTargets,
                        options.OutputDirOverride);

                    if (packageConfigResult.IsFailure)
                        return Result.Failure(packageConfigResult.Error);

                    packageOnlyConfig = packageConfigResult.Value;
                }

                // Restore workloads if needed (android, wasm-tools, etc.)
                var solutionPath = FindSolution(configDir);
                if (solutionPath.HasValue)
                {
                    using var workloadPhase = phases.BeginPhase("workload.restore",
                        ("solution", Path.GetFileName(solutionPath.Value)));
                    logger.Information("Restoring workloads...");
                    var workloadResult = await command.Execute("dotnet", $"workload restore \"{solutionPath.Value}\"", configDir);
                    if (workloadResult.IsFailure)
                    {
                        workloadPhase.MarkFailure();
                        logger.Warning("Workload restore failed (may not be needed): {Error}", workloadResult.Error);
                    }
                }

                // Provision Android SDK + JDK if any Android package is configured.
                // The `android` workload only ships .NET-side bits; the actual
                // Android SDK (aapt2, build-tools, platforms…) must be installed
                // separately via the InstallAndroidDependencies MSBuild target.
                var effectiveConfig = options.PackageOnly
                    ? new DeployerConfig { GitHub = packageOnlyConfig, Android = config.Android, Godot = config.Godot }
                    : config;
                var androidProjects = CollectAndroidProjectPaths(effectiveConfig, configDir);
                if (androidProjects.Count > 0)
                {
                    var anyAndroidProj = androidProjects[0];
                    using var androidPhase = phases.BeginPhase("android.prereqs");
                    var androidResult = await androidPrerequisites.Ensure(anyAndroidProj, logger);
                    if (androidResult.IsFailure)
                    {
                        androidPhase.MarkFailure();
                        errors.Add($"Android prerequisites: {androidResult.Error}");
                    }
                }

                if (options.PackageOnly)
                {
                    return await GeneratePackagesOnly(packageOnlyConfig!, configDir, version, effectiveConfig.Godot, effectiveConfig.Android?.Signing, logger);
                }

                // NuGet deployment
                if (config.NuGet?.Enabled == true)
                {
                    if (solutionPath.HasValue)
                    {
                        using var nugetPhase = phases.BeginPhase("nuget.deploy",
                            ("source", config.NuGet.Source ?? ""));
                        var nugetResult = await nugetDeployer.Deploy(
                            solutionPath.Value,
                            config.NuGet,
                            version,
                            options.DryRun,
                            logger);

                        if (nugetResult.IsFailure)
                        {
                            nugetPhase.MarkFailure();
                            errors.Add($"NuGet deployment failed: {nugetResult.Error}");
                        }
                    }
                    else
                    {
                        logger.Warning("No solution file found, skipping NuGet deployment");
                    }
                }

                // GitHub release and Microsoft Store deployment, which share the packages
                if (config.GitHub is not null && (config.GitHub.Enabled || microsoftStore.HasValue))
                {
                    errors.AddRange(await DeployPackages(config.GitHub, microsoftStore, configDir, version, options, config.Godot, config.Android?.Signing, logger));
                }

                // GitHub Pages deployment
                if (config.GitHubPages?.Enabled == true)
                {
                    using var pagesPhase = phases.BeginPhase("github.pages.deploy",
                        ("owner", config.GitHubPages.Owner ?? ""),
                        ("repo", config.GitHubPages.Repo ?? ""));
                    var pagesResult = await githubPagesDeployer.Deploy(config.GitHubPages, options.DryRun, configDir, logger);
                    if (pagesResult.IsFailure)
                    {
                        pagesPhase.MarkFailure();
                        errors.Add($"GitHub Pages deployment failed: {pagesResult.Error}");
                    }
                }

                if (errors.Count > 0)
                {
                    return Result.Failure(string.Join("; ", errors));
                }

                logger.Information("Deployment completed successfully");
                return Result.Success();
            });
    }

    /// <summary>
    /// Rejects AppImage update information settings that cannot work before anything is packaged. It reads the
    /// configuration as written, because --package-only narrows formats to single architectures.
    /// </summary>
    private static Result ValidateAppImageUpdateSettings(GitHubConfig config)
    {
        var releaseTarget = config.GetReleaseTarget();
        var errors = config.Packages
            .SelectMany(project => project.Formats.Select(format => (project.Project, Policy: format.GetAppImageUpdatePolicy(releaseTarget))))
            .Where(item => item.Policy.IsFailure)
            .Select(item => $"{item.Project}: {item.Policy.Error}")
            .ToList();

        return errors.Count == 0
            ? Result.Success()
            : Result.Failure($"Invalid configuration: {string.Join("; ", errors)}");
    }

    /// <summary>
    /// Determines the effective version for the deployment.
    /// Uses an explicit override or GitVersion, and fails before packaging if neither works.
    /// </summary>
    private async Task<Result<string>> DetermineVersion(string configDir, DeployOptions options, ILogger logger)
    {
        if (!string.IsNullOrEmpty(options.VersionOverride))
        {
            logger.Debug("Using version override: {Version}", options.VersionOverride);
            return Result.Success(options.VersionOverride);
        }

        var gitVersionResult = await gitVersionService.GetVersion(configDir, logger);
        if (gitVersionResult.IsSuccess)
        {
            return gitVersionResult;
        }

        logger.Error("Version resolution failed: {Error}", gitVersionResult.Error);
        return Result.Failure<string>($"Version resolution failed: {gitVersionResult.Error}");
    }

    private async Task<IReadOnlyList<string>> DeployPackages(
        GitHubConfig config,
        Maybe<MicrosoftStoreConfig> microsoftStore,
        string configDir,
        string version,
        DeployOptions options,
        GodotConfig? godotConfig,
        AndroidSigningConfig? defaultAndroidSigning,
        ILogger logger)
    {
        // The Store has no prereleases: every user would get them
        var isPrerelease = version.Split('+')[0].Contains('-');
        if (microsoftStore.HasValue && isPrerelease)
        {
            logger.Information("{Version} is a prerelease, so it is not submitted to the Microsoft Store", version);
        }

        var submits = microsoftStore.HasValue && !isPrerelease;
        var errors = new List<string>();
        var packages = new List<GeneratedPackage>();
        var generated = Result.Success();

        try
        {
            if (config.Enabled)
            {
                using var phase = phases.BeginPhase("github.deploy",
                    ("owner", config.Owner ?? ""),
                    ("repo", config.Repo ?? ""),
                    ("version", version));
                generated = await Generate(config);
                var result = await generated
                    .Bind(() => DeployGitHub(config, microsoftStore.HasValue, version, packages, options, logger));
                if (result.IsFailure)
                {
                    phase.MarkFailure();
                    errors.Add($"GitHub deployment failed: {result.Error}");
                }
            }

            if (submits && generated.IsSuccess)
            {
                using var phase = phases.BeginPhase("microsoft.store.deploy", ("version", version));
                if (!config.Enabled)
                {
                    generated = await Generate(OnlyStorePackages(config));
                }

                var result = await generated.Bind(() => microsoftStoreDeployer.Deploy(
                    microsoftStore.Value,
                    version,
                    packages.Where(package => package.StoreIdentity.HasValue).ToList(),
                    options.DryRun,
                    configDir,
                    logger));
                if (result.IsFailure)
                {
                    phase.MarkFailure();
                    errors.Add($"Microsoft Store deployment failed: {result.Error}");
                }
            }

            return errors;
        }
        finally
        {
            DisposePackages(packages);
        }

        async Task<Result> Generate(GitHubConfig source)
        {
            var result = await GeneratePackages(source, configDir, version, godotConfig, defaultAndroidSigning, logger);
            return result
                .Tap(packages.AddRange)
                .Bind(all => ReleaseAssetCheck.Check(all, source.GetReleaseTarget()));
        }
    }

    private async Task<Result> DeployGitHub(
        GitHubConfig config,
        bool submitsToStore,
        string version,
        IReadOnlyList<GeneratedPackage> packages,
        DeployOptions options,
        ILogger logger)
    {
        // Users cannot install the packages for the Store, so the release only has them when they have to be submitted by hand
        var released = packages.Where(package => !submitsToStore || package.StoreIdentity.HasNoValue).ToList();
        if (released.Count == 0 && packages.Count > 0)
        {
            logger.Information("Every package is for the Microsoft Store, so there is no GitHub release");
            return Result.Success();
        }

        logger.Information("Deploying version {Version}", version);
        return await githubDeployer.Deploy(config, version, EnumeratePackages(released), options.DryRun, logger);
    }

    private static IEnumerable<ProjectPackagesConfig> StoreProjects(GitHubConfig? config) =>
        (config?.Packages ?? [])
        .Select(project => new ProjectPackagesConfig
        {
            Project = project.Project,
            Formats = project.Formats.Where(format => format.Msix?.Store == true).ToList(),
            BeforeExport = project.BeforeExport,
            AndroidPackageName = project.AndroidPackageName
        })
        .Where(project => project.Formats.Count > 0);

    private static GitHubConfig OnlyStorePackages(GitHubConfig config) => new()
    {
        Owner = config.Owner,
        Repo = config.Repo,
        OutputDir = config.OutputDir,
        Packages = StoreProjects(config).ToList()
    };

    private async Task<Result> GeneratePackagesOnly(
        GitHubConfig config,
        string configDir,
        string version,
        GodotConfig? godotConfig,
        AndroidSigningConfig? defaultAndroidSigning,
        ILogger logger)
    {
        var packagesResult = await GeneratePackages(config, configDir, version, godotConfig, defaultAndroidSigning, logger);
        if (packagesResult.IsFailure)
        {
            return Result.Failure(packagesResult.Error);
        }

        var packages = packagesResult.Value;
        var assetCheck = ReleaseAssetCheck.Check(packages, config.GetReleaseTarget());
        if (assetCheck.IsFailure)
        {
            DisposePackages(packages);
            return assetCheck;
        }

        foreach (var package in packages)
        {
            logger.Information("Generated package: {FileName}", package.FileName);
            foreach (var sidecar in package.Sidecars)
            {
                logger.Information("Generated package sidecar: {FileName} (for {Package})", sidecar.FileName, package.FileName);
            }

            package.Dispose();
        }

        return packages.Count == 0
            ? Result.Failure("No packages were generated.")
            : Result.Success();
    }

    private async Task<Result<List<GeneratedPackage>>> GeneratePackages(
        GitHubConfig config,
        string configDir,
        string version,
        GodotConfig? godotConfig,
        AndroidSigningConfig? defaultAndroidSigning,
        ILogger logger)
    {
        // Use custom output directory if specified, otherwise use config directory.
        string outputDir;

        if (!string.IsNullOrEmpty(config.OutputDir))
        {
            outputDir = Path.IsPathRooted(config.OutputDir)
                ? config.OutputDir
                : Path.Combine(configDir, config.OutputDir);
        }
        else
        {
            // Default to config directory (where deployer.yaml is)
            outputDir = configDir;
        }

        logger.Information("Packages will be saved to: {OutputDir}", outputDir);
        Directory.CreateDirectory(outputDir);

        var packages = new List<GeneratedPackage>();
        var errors = new List<string>();
        var releaseTarget = config.GetReleaseTarget();

        foreach (var projectConfig in config.Packages)
        {
            var projectPath = Path.IsPathRooted(projectConfig.Project)
                ? projectConfig.Project
                : Path.Combine(configDir, projectConfig.Project);

            logger.Debug("Processing project: {Project}", projectPath);

            if (GodotProjectDetector.IsGodotProject(projectPath))
            {
                await GenerateGodotPackages(
                    projectConfig,
                    projectPath,
                    configDir,
                    version,
                    outputDir,
                    godotConfig,
                    defaultAndroidSigning,
                    releaseTarget,
                    packages,
                    errors,
                    logger);
                continue;
            }

            var applicationInfoResult = await applicationInfoProvider.Resolve(projectPath);
            if (applicationInfoResult.IsFailure)
            {
                var error = $"Failed to resolve application info from {projectPath}: {applicationInfoResult.Error}";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            var applicationInfo = applicationInfoResult.Value;

            // Override version with the global version from GitVersion
            applicationInfo = applicationInfo with { Version = new ResolvedValue<string>(version, ApplicationInfoSource.Override) };

            var sharedJobs = new List<PackageGenerationJob>();

            foreach (var formatConfig in projectConfig.Formats)
            {
                var packageType = formatConfig.GetPackageType();
                var generatorResult = generatorFactory.GetGenerator(formatConfig, releaseTarget);
                if (generatorResult.IsFailure)
                {
                    var error = $"Cannot generate {packageType} packages for {projectPath}: {generatorResult.Error}";
                    logger.Error("{Error}", error);
                    errors.Add(error);
                    continue;
                }

                var generator = generatorResult.Value;
                foreach (var arch in formatConfig.GetArchitectures())
                {
                    if (generator is IPublishedProjectPackageGenerator publishedProjectGenerator)
                    {
                        sharedJobs.Add(new PackageGenerationJob(projectPath, packageType, arch, applicationInfo, publishedProjectGenerator));
                    }
                    else
                    {
                        await GeneratePackage(projectPath, packageType, arch, applicationInfo, generator, outputDir, packages, errors, logger);
                    }
                }
            }

            foreach (var group in sharedJobs.GroupBy(job => job.Generator.CreatePublishPlan(job.ProjectPath, job.Architecture, job.ApplicationInfo)))
            {
                await GenerateSharedPublishGroup(group.Key, group.ToList(), outputDir, packages, errors, logger);
            }
        }

        if (errors.Count == 0)
        {
            return packages;
        }

        DisposePackages(packages);
        return Result.Failure<List<GeneratedPackage>>($"Package generation failed: {string.Join("; ", errors)}");
    }

    private async Task GenerateGodotPackages(
        ProjectPackagesConfig projectConfig,
        string projectPath,
        string configDir,
        string version,
        string outputDir,
        GodotConfig? godotConfig,
        AndroidSigningConfig? defaultAndroidSigning,
        Maybe<GitHubReleaseTarget> releaseTarget,
        List<GeneratedPackage> packages,
        List<string> errors,
        ILogger logger)
    {
        var metadataResult = GodotProjectParser.Parse(projectPath);
        if (metadataResult.IsFailure)
        {
            var error = $"Failed to parse Godot project {projectPath}: {metadataResult.Error}";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        var metadata = metadataResult.Value;
        var applicationInfo = metadata.ToApplicationInfo() with
        {
            Version = new ResolvedValue<string>(version, ApplicationInfoSource.Override)
        };

        Result<GodotToolchain> toolchainResult;
        using (var prereqPhase = phases.BeginPhase("godot.prereqs",
                   ("project", metadata.DisplayName)))
        {
            toolchainResult = await godotToolchainInstaller.Ensure(metadata, godotConfig, logger);
            if (toolchainResult.IsFailure)
            {
                prereqPhase.MarkFailure();
            }
        }

        if (toolchainResult.IsFailure)
        {
            var error = $"Godot prerequisites failed for {projectPath}: {toolchainResult.Error}";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        var toolchain = toolchainResult.Value;

        if (projectConfig.BeforeExport is { Count: > 0 })
        {
            using var hookPhase = phases.BeginPhase("godot.before_export",
                ("project", metadata.DisplayName));
            var hookResult = await godotExporter.RunBeforeExportHooksAsync(
                projectConfig.BeforeExport,
                configDir,
                metadata.ProjectDirectory,
                logger);
            if (hookResult.IsFailure)
            {
                hookPhase.MarkFailure();
                logger.Error("{Error}", hookResult.Error);
                errors.Add(hookResult.Error);
                return;
            }
        }

        using (var importPhase = phases.BeginPhase("godot.import",
                   ("project", metadata.DisplayName)))
        {
            var importResult = await godotExporter.ImportProjectAsync(toolchain, metadata, logger);
            if (importResult.IsFailure)
            {
                importPhase.MarkFailure();
                logger.Error("{Error}", importResult.Error);
                errors.Add(importResult.Error);
                return;
            }
        }

        var desktopJobs = new List<(GodotExportPlatform Platform, PackageGenerationJob Job)>();

        foreach (var formatConfig in projectConfig.Formats)
        {
            var packageType = formatConfig.GetPackageType();

            if (packageType is PackageType.Apk or PackageType.Aab)
            {
                using var pkgPhase = phases.BeginPhase(PackageGeneratePhaseName(packageType, Architecture.X64),
                    ("project", applicationInfo.AssemblyName.Value),
                    ("type", packageType.ToString()),
                    ("arch", Architecture.X64.ToString()));

                var effectiveSigning = formatConfig.Signing ?? defaultAndroidSigning;
                var androidResult = await godotExporter.ExportAndroidAsync(
                    toolchain,
                    metadata,
                    applicationInfo,
                    packageType,
                    projectConfig.AndroidPackageName,
                    effectiveSigning,
                    outputDir,
                    logger);

                if (androidResult.IsSuccess)
                {
                    pkgPhase.AddEndAttribute("file", androidResult.Value.FileName);
                    packages.Add(androidResult.Value);
                }
                else
                {
                    pkgPhase.MarkFailure();
                    var error = $"Failed to generate {packageType} for {applicationInfo.DisplayName.Value}: {androidResult.Error}";
                    logger.Error("{Error}", error);
                    errors.Add(error);
                }

                continue;
            }

            if (packageType == PackageType.WindowsSingleFile)
            {
                if (metadata.UsesDotNet)
                {
                    var error = "Package type 'windows-single-file' is not supported for Godot .NET (C#) projects because they require the sibling data_* directory. Use 'windows-zip' or 'exe-setup' instead.";
                    logger.Error("{Error}", error);
                    errors.Add(error);
                    continue;
                }

                foreach (var arch in formatConfig.GetArchitectures())
                {
                    await GenerateGodotWindowsSingleFile(toolchain, metadata, applicationInfo, arch, outputDir, packages, errors, logger);
                }

                continue;
            }

            var platform = MapGodotDesktopPlatform(packageType);
            if (platform is null)
            {
                var error = $"Package type '{packageType}' is not supported for Godot projects.";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            var generatorResult = generatorFactory.GetGenerator(formatConfig, releaseTarget);
            if (generatorResult.IsFailure)
            {
                var error = $"Cannot generate {packageType} packages for {projectPath}: {generatorResult.Error}";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            if (generatorResult.Value is not IPublishedProjectPackageGenerator publishedGenerator)
            {
                var error = $"Package type '{packageType}' does not support packaging exported Godot directories.";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            foreach (var arch in formatConfig.GetArchitectures())
            {
                desktopJobs.Add((platform.Value, new PackageGenerationJob(projectPath, packageType, arch, applicationInfo, publishedGenerator)));
            }
        }

        foreach (var group in desktopJobs.GroupBy(item => (item.Platform, item.Job.Architecture)))
        {
            var (platform, arch) = group.Key;
            var contextResult = ProjectPackagingContext.FromApplicationInfo(applicationInfo, logger);
            if (contextResult.IsFailure)
            {
                var error = $"Failed to create packaging context from {projectPath}: {contextResult.Error}";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            var exportPhase = phases.BeginPhase($"package.export.godot.{platform.ToString().ToLowerInvariant()}.{arch.ToString().ToLowerInvariant()}",
                ("project", metadata.DisplayName),
                ("platform", platform.ToString()),
                ("arch", arch.ToString()));

            var exportResult = await godotExporter.ExportDesktopAsync(
                toolchain,
                metadata,
                applicationInfo,
                platform,
                arch,
                embedPck: false,
                logger);

            if (exportResult.IsFailure)
            {
                exportPhase.MarkFailure();
                exportPhase.Dispose();
                var error = $"Failed to export Godot {platform} ({arch}) for {metadata.DisplayName}: {exportResult.Error}";
                logger.Error("{Error}", error);
                errors.Add(error);
                continue;
            }

            exportPhase.Dispose();
            using var exportedContainer = exportResult.Value;
            foreach (var (_, job) in group)
            {
                await GeneratePackageFromPublished(exportedContainer, contextResult.Value, job, outputDir, packages, errors, logger);
            }
        }
    }

    private async Task GenerateGodotWindowsSingleFile(
        GodotToolchain toolchain,
        GodotProjectMetadata metadata,
        ApplicationInfo applicationInfo,
        Architecture arch,
        string outputDir,
        List<GeneratedPackage> packages,
        List<string> errors,
        ILogger logger)
    {
        using var pkgPhase = phases.BeginPhase(PackageGeneratePhaseName(PackageType.WindowsSingleFile, arch),
            ("project", applicationInfo.AssemblyName.Value),
            ("type", PackageType.WindowsSingleFile.ToString()),
            ("arch", arch.ToString()));

        var exportResult = await godotExporter.ExportDesktopAsync(
            toolchain,
            metadata,
            applicationInfo,
            GodotExportPlatform.Windows,
            arch,
            embedPck: true,
            logger);

        if (exportResult.IsFailure)
        {
            pkgPhase.MarkFailure();
            var error = $"Failed to export Godot windows-single-file ({arch}) for {metadata.DisplayName}: {exportResult.Error}";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        using var exported = exportResult.Value;
        var exeName = $"{applicationInfo.ExecutableName.Value}.exe";
        var exeResource = exported.Resources.FirstOrDefault(r =>
            string.Equals(r.Name, exeName, StringComparison.OrdinalIgnoreCase));

        if (exeResource is null)
        {
            pkgPhase.MarkFailure();
            var error = $"Godot single-file export did not produce expected executable '{exeName}'.";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        var fileName = PackageNaming.GetFileName(applicationInfo.DisplayName.Value, applicationInfo.Version.Value, PackageType.WindowsSingleFile, arch);
        var outputFile = Path.Combine(outputDir, fileName);

        await using (var fs = new FileStream(outputFile, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var writeResult = await exeResource.WriteTo(fs);
            if (writeResult.IsFailure)
            {
                pkgPhase.MarkFailure();
                var error = $"Failed to write '{outputFile}': {writeResult.Error}";
                logger.Error("{Error}", error);
                errors.Add(error);
                return;
            }
        }

        pkgPhase.AddEndAttribute("file", fileName);
        packages.Add(new GeneratedPackage
        {
            FileName = fileName,
            Type = PackageType.WindowsSingleFile,
            Architecture = arch,
            Content = PackageContent.FromFile(outputFile)
        });
    }

    private static GodotExportPlatform? MapGodotDesktopPlatform(PackageType packageType) => packageType switch
    {
        PackageType.AppImage or PackageType.Deb or PackageType.Rpm => GodotExportPlatform.Linux,
        PackageType.WindowsZip or PackageType.ExeSetup or PackageType.ExeSfx or PackageType.Msix => GodotExportPlatform.Windows,
        _ => null
    };

    private async Task GenerateSharedPublishGroup(
        PackagePublishPlan plan,
        IReadOnlyCollection<PackageGenerationJob> jobs,
        string outputDir,
        List<GeneratedPackage> packages,
        List<string> errors,
        ILogger logger)
    {
        var contextResult = ProjectPackagingContext.FromApplicationInfo(jobs.First().ApplicationInfo, logger);
        if (contextResult.IsFailure)
        {
            var error = $"Failed to create packaging context from {plan.ProjectPath}: {contextResult.Error}";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        var publishPhase = phases.BeginPhase($"package.publish.{plan.RuntimeIdentifier}",
            ("project", Path.GetFileNameWithoutExtension(plan.ProjectPath)),
            ("rid", plan.RuntimeIdentifier));

        var publishResult = await packagePublisher.Publish(plan.ToPublishRequest());
        if (publishResult.IsFailure)
        {
            publishPhase.MarkFailure();
            publishPhase.Dispose();
            var error = $"Failed to publish {plan.ProjectPath} ({plan.RuntimeIdentifier}): {publishResult.Error}";
            logger.Error("{Error}", error);
            errors.Add(error);
            return;
        }

        publishPhase.Dispose();
        using var publishedProject = publishResult.Value;
        foreach (var job in jobs)
        {
            await GeneratePackageFromPublished(publishedProject, contextResult.Value, job, outputDir, packages, errors, logger);
        }
    }

    private async Task GeneratePackageFromPublished(
        IContainer publishedProject,
        ProjectPackagingContext context,
        PackageGenerationJob job,
        string outputDir,
        List<GeneratedPackage> packages,
        List<string> errors,
        ILogger logger)
    {
        logger.Information("Generating {Type} ({Arch}) for {Project}", job.PackageType, job.Architecture, job.ApplicationInfo.AssemblyName.Value);

        using var pkgPhase = phases.BeginPhase(PackageGeneratePhaseName(job.PackageType, job.Architecture),
            ("project", job.ApplicationInfo.AssemblyName.Value),
            ("type", job.PackageType.ToString()),
            ("arch", job.Architecture.ToString()));

        var result = await job.Generator.GenerateFromPublishedProject(
            publishedProject,
            context,
            job.ProjectPath,
            job.Architecture,
            job.ApplicationInfo,
            outputDir,
            logger);

        if (result.IsSuccess)
        {
            pkgPhase.AddEndAttribute("file", result.Value.FileName);
            packages.Add(result.Value);
            return;
        }

        pkgPhase.MarkFailure();
        var error = $"Failed to generate {job.PackageType} ({job.Architecture}) for {job.ApplicationInfo.AssemblyName.Value}: {result.Error}";
        logger.Error("{Error}", error);
        errors.Add(error);
    }

    private async Task GeneratePackage(
        string projectPath,
        PackageType packageType,
        Architecture arch,
        ApplicationInfo applicationInfo,
        IPackageGenerator generator,
        string outputDir,
        List<GeneratedPackage> packages,
        List<string> errors,
        ILogger logger)
    {
        logger.Information("Generating {Type} ({Arch}) for {Project}", packageType, arch, applicationInfo.AssemblyName.Value);

        using var pkgPhase = phases.BeginPhase(PackageGeneratePhaseName(packageType, arch),
            ("project", applicationInfo.AssemblyName.Value),
            ("type", packageType.ToString()),
            ("arch", arch.ToString()));

        var result = await generator.Generate(projectPath, arch, applicationInfo, outputDir, logger);

        if (result.IsSuccess)
        {
            pkgPhase.AddEndAttribute("file", result.Value.FileName);
            packages.Add(result.Value);
            return;
        }

        pkgPhase.MarkFailure();
        var error = $"Failed to generate {packageType} ({arch}) for {applicationInfo.AssemblyName.Value}: {result.Error}";
        logger.Error("{Error}", error);
        errors.Add(error);
    }

    private static string PackageGeneratePhaseName(PackageType packageType, Architecture arch) =>
        $"package.generate.{packageType.ToString().ToLowerInvariant()}.{arch.ToString().ToLowerInvariant()}";

    private sealed record PackageGenerationJob(
        string ProjectPath,
        PackageType PackageType,
        Architecture Architecture,
        ApplicationInfo ApplicationInfo,
        IPublishedProjectPackageGenerator Generator);

    private static async IAsyncEnumerable<GeneratedPackage> EnumeratePackages(
        IEnumerable<GeneratedPackage> packages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return package;

            await Task.CompletedTask;
        }
    }

    private static void DisposePackages(IEnumerable<GeneratedPackage> packages)
    {
        foreach (var package in packages)
        {
            package.Dispose();
        }
    }

    private static Maybe<string> FindSolution(string directory)
    {
        var slnxFiles = Directory.GetFiles(directory, "*.slnx");
        if (slnxFiles.Length > 0)
        {
            return Maybe.From(slnxFiles[0]);
        }

        var slnFiles = Directory.GetFiles(directory, "*.sln");
        if (slnFiles.Length > 0)
        {
            return Maybe.From(slnFiles[0]);
        }

        return Maybe<string>.None;
    }

    private static List<string> CollectAndroidProjectPaths(DeployerConfig config, string configDir)
    {
        var packages = config.GitHub?.Packages;
        if (packages is null || packages.Count == 0) return [];

        var result = new List<string>();
        foreach (var pkg in packages)
        {
            var hasAndroid = pkg.Formats.Any(f =>
            {
                var t = f.GetPackageType();
                return t is PackageType.Apk or PackageType.Aab;
            });
            if (!hasAndroid) continue;

            var path = Path.IsPathRooted(pkg.Project)
                ? pkg.Project
                : Path.Combine(configDir, pkg.Project);
            result.Add(path);
        }
        return result;
    }
}
