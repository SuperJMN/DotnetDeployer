using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using DotnetDeployer.Msbuild;
using DotnetDeployer.Orchestration;
using DotnetDeployer.Packaging;
using DotnetDeployer.Tests.Packaging.Linux;
using DotnetProjectKit;
using DotnetPackaging.Publish;
using Serilog;
using Serilog.Core;
using DisposableDirectoryContainer = DotnetPackaging.Publish.DisposableDirectoryContainer;
using IDisposableContainer = DotnetPackaging.Publish.IDisposableContainer;

namespace DotnetDeployer.Tests.Orchestration;

public sealed class AppImageUpdateOrchestrationTests : IDisposable
{
    private readonly string testRoot = Path.Combine(Path.GetTempPath(), $"dotnet-deployer-appimage-update-{Guid.NewGuid():N}");
    private readonly ZsyncWritingAppImagePackager packager = new();
    private readonly RecordingGitHubReleaseDeployer githubDeployer = new();

    public AppImageUpdateOrchestrationTests()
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
    public async Task Package_only_writes_each_AppImage_with_its_zsync_and_update_information()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(new PackageFormatConfig { Type = "appimage", Arch = ["x64", "arm64"] }, calculator);
        var outputDir = Path.Combine(testRoot, "out");

        var result = await Run(config, new DeployOptions { PackageOnly = true, OutputDirOverride = outputDir, VersionOverride = "1.2.3" });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(
            [
                "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync",
                "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-aarch64.AppImage.zsync"
            ],
            packager.UpdateInformation);
        Assert.Equal(
            [
                "Calculator-1.2.3-aarch64.AppImage",
                "Calculator-1.2.3-aarch64.AppImage.zsync",
                "Calculator-1.2.3-x86_64.AppImage",
                "Calculator-1.2.3-x86_64.AppImage.zsync"
            ],
            Directory.GetFiles(outputDir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Package_only_targets_keep_the_update_information_setting_of_their_format()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(
            new PackageFormatConfig
            {
                Type = "appimage",
                Arch = ["x64", "arm64"],
                UpdateInformation = "gh-releases-zsync|SuperJMN|Calc|latest|Calc-*-{arch}.AppImage.zsync"
            },
            calculator);

        var result = await Run(config, new DeployOptions
        {
            PackageOnly = true,
            PackageTargets = [new PackageTarget(PackageType.AppImage, Architecture.Arm64)],
            OutputDirOverride = Path.Combine(testRoot, "out"),
            VersionOverride = "1.2.3"
        });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(["gh-releases-zsync|SuperJMN|Calc|latest|Calc-*-aarch64.AppImage.zsync"], packager.UpdateInformation);
    }

    [Fact]
    public async Task Release_receives_each_AppImage_with_its_zsync()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(new PackageFormatConfig { Type = "appimage", Arch = ["x64"] }, calculator);

        var result = await Run(config, new DeployOptions { DryRun = true, VersionOverride = "1.2.3" });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(["Calculator-1.2.3-x86_64.AppImage", "Calculator-1.2.3-x86_64.AppImage.zsync"], githubDeployer.Assets);
    }

    [Fact]
    public async Task Ambiguous_update_patterns_fail_before_the_release_is_created()
    {
        var calculator = await CreateProject("Calculator");
        var fifoCalculator = await CreateProject("FIFOCalculator");
        var config = Config(new PackageFormatConfig { Type = "appimage", Arch = ["x64"] }, calculator, fifoCalculator);

        var result = await Run(config, new DeployOptions { DryRun = true, VersionOverride = "1.2.3" });

        Assert.True(result.IsFailure);
        Assert.Contains("Calculator-*-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
        Assert.False(githubDeployer.WasCalled);
    }

    [Fact]
    public async Task Invalid_update_information_settings_fail_before_anything_is_packaged()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(
            new PackageFormatConfig
            {
                Type = "appimage",
                Arch = ["x64", "arm64"],
                UpdateInformation = "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync"
            },
            calculator);

        var result = await Run(config, new DeployOptions
        {
            PackageOnly = true,
            PackageTargets = [new PackageTarget(PackageType.AppImage, Architecture.X64)],
            OutputDirOverride = Path.Combine(testRoot, "out"),
            VersionOverride = "1.2.3"
        });

        Assert.True(result.IsFailure);
        Assert.Contains("{arch}", result.Error, StringComparison.Ordinal);
        Assert.Empty(packager.UpdateInformation);
    }

    [Fact]
    public async Task Package_only_fails_when_an_update_pattern_also_matches_another_generated_file()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(
            new PackageFormatConfig
            {
                Type = "appimage",
                Arch = ["x64"],
                UpdateInformation = "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*.AppImage*"
            },
            calculator);

        var result = await Run(config, new DeployOptions { PackageOnly = true, OutputDirOverride = Path.Combine(testRoot, "out"), VersionOverride = "1.2.3" });

        Assert.True(result.IsFailure);
        Assert.Contains("'Calculator-1.2.3-x86_64.AppImage'", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Package_only_rejects_invalid_update_information_even_with_GitHub_releases_disabled()
    {
        var calculator = await CreateProject("Calculator");
        var config = Config(
            new PackageFormatConfig
            {
                Type = "appimage",
                Arch = ["x64", "arm64"],
                UpdateInformation = "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync"
            },
            calculator);
        config.GitHub!.Enabled = false;

        var result = await Run(config, new DeployOptions
        {
            PackageOnly = true,
            PackageTargets = [new PackageTarget(PackageType.AppImage, Architecture.X64)],
            OutputDirOverride = Path.Combine(testRoot, "out"),
            VersionOverride = "1.2.3"
        });

        Assert.True(result.IsFailure);
        Assert.Contains("{arch}", result.Error, StringComparison.Ordinal);
        Assert.Empty(packager.UpdateInformation);
    }

    private async Task<Result> Run(DeployerConfig config, DeployOptions options)
    {
        var configPath = Path.Combine(testRoot, "deployer.yaml");
        await File.WriteAllTextAsync(configPath, "");

        var orchestrator = new DeploymentOrchestrator(
            logger: Logger.None,
            configReader: new StaticConfigReader(config),
            applicationInfoProvider: new ApplicationInfoByProjectName(),
            generatorFactory: new PackageGeneratorFactory(command: null, appImagePackager: packager),
            githubDeployer: githubDeployer,
            packagePublisher: new FakePublisher(testRoot));

        return await orchestrator.Run(configPath, options, Logger.None);
    }

    private async Task<string> CreateProject(string name)
    {
        var projectDir = Directory.CreateDirectory(Path.Combine(testRoot, name)).FullName;
        var projectPath = Path.Combine(projectDir, name + ".csproj");
        await File.WriteAllTextAsync(projectPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{name}</AssemblyName>
              </PropertyGroup>
            </Project>
            """);
        return projectPath;
    }

    private static DeployerConfig Config(PackageFormatConfig format, params string[] projects)
    {
        return new DeployerConfig
        {
            GitHub = new GitHubConfig
            {
                Enabled = true,
                Owner = "SuperJMN",
                Repo = "Tools",
                Packages = projects
                    .Select(project => new ProjectPackagesConfig { Project = project, Formats = [format] })
                    .ToList()
            }
        };
    }

    private sealed class StaticConfigReader(DeployerConfig config) : IConfigReader
    {
        public Result<DeployerConfig> Read(string configPath) => config;
    }

    private sealed class ApplicationInfoByProjectName : IApplicationInfoProvider
    {
        public Task<Result<ApplicationInfo>> Resolve(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            return Task.FromResult(Result.Success(ApplicationInfoTestFactory.Create(path, assemblyName: name, displayName: name, version: "1.2.3")));
        }
    }

    private sealed class FakePublisher(string root) : IPublisher
    {
        public Task<Result<IDisposableContainer>> Publish(ProjectPublishRequest request)
        {
            var publishDir = Directory.CreateDirectory(Path.Combine(root, "publish-" + Guid.NewGuid().ToString("N"))).FullName;
            File.WriteAllText(Path.Combine(publishDir, "App"), "published");
            return Task.FromResult(Result.Success<IDisposableContainer>(new DisposableDirectoryContainer(publishDir, Logger.None)));
        }
    }

    private sealed class RecordingGitHubReleaseDeployer : IGitHubReleaseDeployer
    {
        public bool WasCalled { get; private set; }
        public List<string> Assets { get; } = [];

        public async Task<Result> Deploy(GitHubConfig config, string version, IAsyncEnumerable<GeneratedPackage> packages, bool dryRun, ILogger logger)
        {
            WasCalled = true;
            await foreach (var package in packages)
            {
                Assets.AddRange(package.ReleaseAssets.Select(asset => asset.FileName));
                package.Dispose();
            }

            return Result.Success();
        }
    }
}
