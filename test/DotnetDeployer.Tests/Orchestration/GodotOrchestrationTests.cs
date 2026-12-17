using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Orchestration;
using DotnetDeployer.Packaging;
using DotnetDeployer.Packaging.Godot;
using DotnetDeployer.Tests.Packaging.Linux;
using DotnetPackaging.Publish;
using DotnetProjectKit;
using Serilog;
using Serilog.Core;
using IContainer = Zafiro.DivineBytes.IContainer;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Tests.Orchestration;

public sealed class GodotOrchestrationTests : IDisposable
{
    private readonly string testRoot = Path.Combine(Path.GetTempPath(), $"dotnet-deployer-godot-{Guid.NewGuid():N}");

    public GodotOrchestrationTests()
    {
        Directory.CreateDirectory(testRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(testRoot))
        {
            Directory.Delete(testRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Godot_desktop_formats_share_one_export_per_platform_and_arch_and_run_before_export_once()
    {
        var gameDir = Directory.CreateDirectory(Path.Combine(testRoot, "src", "MyGame")).FullName;
        var projectGodot = Path.Combine(gameDir, "project.godot");
        await File.WriteAllTextAsync(projectGodot, """
            config_version=5

            [application]
            config/name="My Game"
            config/features=PackedStringArray("4.5")
            """);

        var configPath = Path.Combine(testRoot, "deployer.yaml");
        await File.WriteAllTextAsync(configPath, """
            version: 1
            godot:
              version: "4.5.2"
            github:
              enabled: true
              owner: SuperJMN
              repo: MyGame
              packages:
                - project: src/MyGame/project.godot
                  beforeExport:
                    - "echo packing"
                  androidPackageName: com.superjmn.mygame
                  formats:
                    - type: appimage
                      arch: [x64]
                    - type: deb
                      arch: [x64]
                    - type: apk
            android:
              signing:
                keyAlias: my-key
            """);

        var outputDir = Path.Combine(testRoot, "out");
        var exporter = new RecordingGodotExporter(testRoot);
        var orchestrator = new DeploymentOrchestrator(
            logger: Logger.None,
            generatorFactory: new StubPublishedGeneratorFactory(
                new RecordingPublishedGenerator(PackageType.AppImage),
                new RecordingPublishedGenerator(PackageType.Deb)),
            godotToolchainInstaller: new StubGodotToolchainInstaller(),
            godotExporter: exporter);

        var result = await orchestrator.Run(
            configPath,
            new DeployOptions
            {
                PackageOnly = true,
                OutputDirOverride = outputDir,
                VersionOverride = "1.4.0"
            },
            Logger.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Single(exporter.BeforeExportBatches);
        Assert.Equal(["echo packing"], exporter.BeforeExportBatches[0]);
        Assert.Equal(1, exporter.ImportCalls);
        Assert.Single(exporter.DesktopExports);
        Assert.Equal((GodotExportPlatform.Linux, Architecture.X64), exporter.DesktopExports[0]);
        Assert.Single(exporter.AndroidExports);
        Assert.Equal("com.superjmn.mygame", exporter.AndroidExports[0].PackageName);
        Assert.Equal("my-key", exporter.AndroidExports[0].Signing?.KeyAlias?.Value);
        Assert.True(File.Exists(Path.Combine(outputDir, "appimage-x64.pkg")));
        Assert.True(File.Exists(Path.Combine(outputDir, "deb-x64.pkg")));
        Assert.True(File.Exists(Path.Combine(outputDir, "my.game-1.4.0-android.apk")));
    }

    [Fact]
    public async Task Godot_AppImages_released_on_GitHub_embed_update_information_and_get_their_zsync()
    {
        var gameDir = Directory.CreateDirectory(Path.Combine(testRoot, "src", "MyGame")).FullName;
        await File.WriteAllTextAsync(Path.Combine(gameDir, "project.godot"), """
            config_version=5

            [application]
            config/name="My Game"
            config/features=PackedStringArray("4.5")
            """);

        var configPath = Path.Combine(testRoot, "deployer.yaml");
        await File.WriteAllTextAsync(configPath, """
            version: 1
            godot:
              version: "4.5.2"
            github:
              enabled: true
              owner: SuperJMN
              repo: MyGame
              prerelease: true
              packages:
                - project: src/MyGame/project.godot
                  formats:
                    - type: appimage
                      arch: [x64]
            """);

        var outputDir = Path.Combine(testRoot, "out");
        var packager = new ZsyncWritingAppImagePackager();
        var orchestrator = new DeploymentOrchestrator(
            logger: Logger.None,
            generatorFactory: new PackageGeneratorFactory(command: null, appImagePackager: packager),
            godotToolchainInstaller: new StubGodotToolchainInstaller(),
            godotExporter: new RecordingGodotExporter(testRoot));

        var result = await orchestrator.Run(
            configPath,
            new DeployOptions
            {
                PackageOnly = true,
                OutputDirOverride = outputDir,
                VersionOverride = "1.4.0"
            },
            Logger.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(["gh-releases-zsync|SuperJMN|MyGame|latest-all|My.Game-*-x86_64.AppImage.zsync"], packager.UpdateInformation);
        Assert.True(File.Exists(Path.Combine(outputDir, "My.Game-1.4.0-x86_64.AppImage")));
        Assert.True(File.Exists(Path.Combine(outputDir, "My.Game-1.4.0-x86_64.AppImage.zsync")));
    }

    [Fact]
    public async Task Godot_exporter_restores_original_export_presets_even_when_export_fails()
    {
        var gameDir = Directory.CreateDirectory(Path.Combine(testRoot, "GameWithPresets")).FullName;
        var projectGodot = Path.Combine(gameDir, "project.godot");
        await File.WriteAllTextAsync(projectGodot, "[application]\nconfig/name=\"Game\"\n");
        var presetsPath = Path.Combine(gameDir, "export_presets.cfg");
        const string originalPresets = "[preset.0]\nname=\"Original\"\nplatform=\"Linux\"\n";
        await File.WriteAllTextAsync(presetsPath, originalPresets);

        var metadata = GodotProjectParser.Parse(projectGodot).Value;
        var exporter = new GodotExporter(new FailingProcessRunner());

        var result = await exporter.ExportDesktopAsync(
            new GodotToolchain("/fake/godot", "/fake/templates", "4.5.2", "stable", false),
            metadata,
            metadata.ToApplicationInfo(),
            GodotExportPlatform.Linux,
            Architecture.X64,
            embedPck: false,
            Logger.None);

        Assert.True(result.IsFailure);
        Assert.Equal(originalPresets, await File.ReadAllTextAsync(presetsPath));
    }

    [Fact]
    public async Task Godot_dotnet_project_rejects_windows_single_file_with_clear_guidance()
    {
        var gameDir = Directory.CreateDirectory(Path.Combine(testRoot, "DotNetGame")).FullName;
        var projectGodot = Path.Combine(gameDir, "project.godot");
        await File.WriteAllTextAsync(projectGodot, "[application]\nconfig/name=\"Arena\"\nconfig/features=PackedStringArray(\"4.5\", \"C#\")\n");
        await File.WriteAllTextAsync(Path.Combine(gameDir, "Arena.csproj"), "<Project Sdk=\"Godot.NET.Sdk/4.5.2\" />");

        var configPath = Path.Combine(testRoot, "deployer.yaml");
        await File.WriteAllTextAsync(configPath, """
            version: 1
            github:
              enabled: true
              packages:
                - project: DotNetGame/project.godot
                  formats:
                    - type: windows-single-file
                      arch: [x64]
            """);

        var orchestrator = new DeploymentOrchestrator(
            logger: Logger.None,
            godotToolchainInstaller: new StubGodotToolchainInstaller(),
            godotExporter: new RecordingGodotExporter(testRoot));

        var result = await orchestrator.Run(
            configPath,
            new DeployOptions
            {
                PackageOnly = true,
                OutputDirOverride = Path.Combine(testRoot, "out"),
                VersionOverride = "1.0.0"
            },
            Logger.None);

        Assert.True(result.IsFailure);
        Assert.Contains("windows-zip", result.Error);
    }

    private sealed class StubGodotToolchainInstaller : IGodotToolchainInstaller
    {
        public Task<Result<GodotToolchain>> Ensure(GodotProjectMetadata metadata, GodotConfig? config, ILogger logger) =>
            Task.FromResult(Result.Success(new GodotToolchain("/fake/godot", "/fake/templates", "4.5.2", "stable", metadata.UsesDotNet)));
    }

    private sealed class FailingProcessRunner : IGodotProcessRunner
    {
        public Task<Result<GodotProcessResult>> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            IReadOnlyDictionary<string, string?>? environmentVariables,
            ILogger logger) =>
            Task.FromResult(Result.Success(new GodotProcessResult(1, "", "boom")));
    }

    private sealed class RecordingGodotExporter(string root) : IGodotExporter
    {
        public List<IReadOnlyList<string>> BeforeExportBatches { get; } = [];
        public int ImportCalls { get; private set; }
        public List<(GodotExportPlatform Platform, Architecture Arch)> DesktopExports { get; } = [];
        public List<(PackageType Type, string? PackageName, AndroidSigningConfig? Signing)> AndroidExports { get; } = [];

        public Task<Result> RunBeforeExportHooksAsync(
            IReadOnlyList<string> commands,
            string workingDirectory,
            string projectDirectory,
            ILogger logger)
        {
            BeforeExportBatches.Add(commands);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> ImportProjectAsync(GodotToolchain toolchain, GodotProjectMetadata metadata, ILogger logger)
        {
            ImportCalls++;
            return Task.FromResult(Result.Success());
        }

        public Task<Result<IDisposableContainer>> ExportDesktopAsync(
            GodotToolchain toolchain,
            GodotProjectMetadata metadata,
            ApplicationInfo applicationInfo,
            GodotExportPlatform platform,
            Architecture arch,
            bool embedPck,
            ILogger logger)
        {
            DesktopExports.Add((platform, arch));
            var dir = Directory.CreateDirectory(Path.Combine(root, $"export-{DesktopExports.Count}")).FullName;
            File.WriteAllText(Path.Combine(dir, applicationInfo.ExecutableName.Value), "bin");
            File.WriteAllText(Path.Combine(dir, $"{applicationInfo.ExecutableName.Value}.pck"), "pck");
            return Task.FromResult(Result.Success<IDisposableContainer>(new DisposableDirectoryContainer(dir, Logger.None)));
        }

        public Task<Result<GeneratedPackage>> ExportAndroidAsync(
            GodotToolchain toolchain,
            GodotProjectMetadata metadata,
            ApplicationInfo applicationInfo,
            PackageType packageType,
            string? androidPackageName,
            AndroidSigningConfig? signingConfig,
            string outputDir,
            ILogger logger)
        {
            AndroidExports.Add((packageType, androidPackageName, signingConfig));
            Directory.CreateDirectory(outputDir);
            var fileName = PackageNaming.GetFileName(applicationInfo.DisplayName.Value, applicationInfo.Version.Value, packageType, Architecture.X64);
            var path = Path.Combine(outputDir, fileName);
            File.WriteAllText(path, "apk");
            return Task.FromResult(Result.Success(new GeneratedPackage
            {
                FileName = fileName,
                Type = packageType,
                Architecture = Architecture.X64,
                Content = PackageContent.FromFile(path)
            }));
        }
    }

    private sealed class StubPublishedGeneratorFactory(params IPackageGenerator[] generators) : PackageGeneratorFactory
    {
        private readonly Dictionary<PackageType, IPackageGenerator> byType = generators.ToDictionary(g => g.Type);

        public override Result<IPackageGenerator> GetGenerator(PackageFormatConfig formatConfig, Maybe<GitHubReleaseTarget> releaseTarget) => Result.Success(byType[formatConfig.GetPackageType()]);
    }

    private sealed class RecordingPublishedGenerator(PackageType type) : IPublishedProjectPackageGenerator
    {
        public PackageType Type { get; } = type;

        public PackagePublishPlan CreatePublishPlan(string projectPath, Architecture arch, ApplicationInfo applicationInfo) =>
            PackagePublishPlans.Linux(projectPath, arch, applicationInfo);

        public Task<Result<GeneratedPackage>> Generate(string projectPath, Architecture arch, ApplicationInfo applicationInfo, string outputPath, ILogger logger) =>
            Task.FromResult(Result.Failure<GeneratedPackage>("Unexpected direct generation"));

        public Task<Result<GeneratedPackage>> GenerateFromPublishedProject(
            IContainer publishedProject,
            ProjectPackagingContext context,
            string projectPath,
            Architecture arch,
            ApplicationInfo applicationInfo,
            string outputPath,
            ILogger logger)
        {
            var fileName = $"{Type.ToString().ToLowerInvariant()}-{arch.ToRidSuffix()}.pkg";
            var path = Path.Combine(outputPath, fileName);
            File.WriteAllText(path, string.Join(",", publishedProject.Resources.Select(r => r.Name)));
            return Task.FromResult(Result.Success(new GeneratedPackage
            {
                FileName = fileName,
                Type = Type,
                Architecture = arch,
                Content = PackageContent.FromFile(path)
            }));
        }
    }
}
