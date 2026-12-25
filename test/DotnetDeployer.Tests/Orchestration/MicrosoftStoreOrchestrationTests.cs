using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using DotnetDeployer.Msbuild;
using DotnetDeployer.Orchestration;
using DotnetProjectKit;
using DotnetPackaging.Publish;
using Serilog;
using Serilog.Core;
using DisposableDirectoryContainer = DotnetPackaging.Publish.DisposableDirectoryContainer;
using IDisposableContainer = DotnetPackaging.Publish.IDisposableContainer;

namespace DotnetDeployer.Tests.Orchestration;

public sealed class MicrosoftStoreOrchestrationTests : IDisposable
{
    private const string DirectPackage = "editor-1.2.3-windows-x86_64.msix";
    private const string StorePackage = "editor-1.2.3-windows-x86_64-store.msix";

    private readonly string testRoot = Directory.CreateTempSubdirectory("deployer-store-orchestration-").FullName;
    private readonly RecordingDeployer deployer = new();

    public void Dispose() => Directory.Delete(testRoot, recursive: true);

    [Fact]
    public async Task Each_package_goes_where_users_can_install_it_from()
    {
        AssertSuccess(await Run());

        Assert.Equal([DirectPackage], deployer.Released);
        Assert.Equal([StorePackage], deployer.Submitted);
        Assert.Equal(new StoreIdentity("Contoso.Editor", "1.2.3.0"), deployer.Identity);
    }

    [Fact]
    public async Task Without_the_section_the_release_has_the_package_to_submit_by_hand()
    {
        AssertSuccess(await Run("microsoftStore:\n  enabled: false"));

        Assert.Equal([DirectPackage, StorePackage], deployer.Released);
        Assert.Empty(deployer.Submitted);
    }

    [Fact]
    public async Task The_Store_does_not_need_GitHub_releases()
    {
        AssertSuccess(await Run(githubEnabled: false));

        Assert.Empty(deployer.Released);
        Assert.Equal([StorePackage], deployer.Submitted);
        Assert.False(File.Exists(Path.Combine(testRoot, DirectPackage)));
    }

    [Fact]
    public async Task Prereleases_are_not_submitted()
    {
        AssertSuccess(await Run(version: "1.2.3-beta.1"));

        Assert.Single(deployer.Released);
        Assert.Empty(deployer.Submitted);
    }

    [Fact]
    public async Task Package_only_does_not_submit()
    {
        AssertSuccess(await Run(packageOnly: true));

        Assert.True(File.Exists(Path.Combine(testRoot, StorePackage)));
        Assert.Empty(deployer.Submitted);
    }

    [Fact]
    public async Task Without_packages_for_the_Store_the_configuration_is_invalid()
    {
        var result = await Run(store: false);

        Assert.True(result.IsFailure);
        Assert.Contains("msix.store: true", result.Error);
        Assert.Empty(deployer.Released);
    }

    private async Task<Result> Run(
        string section = "microsoftStore:\n  tenantId: tenant\n  clientId: client\n  clientSecret:\n    from: env\n    name: STORE_SECRET",
        bool githubEnabled = true,
        bool store = true,
        bool packageOnly = false,
        string version = "1.2.3")
    {
        await File.WriteAllTextAsync(Path.Combine(testRoot, "Editor.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var configPath = Path.Combine(testRoot, "deployer.yaml");
        await File.WriteAllTextAsync(configPath, $"""
            version: 1
            github:
              enabled: {(githubEnabled ? "true" : "false")}
              owner: Contoso
              repo: Editor
              packages:
                - project: Editor.csproj
                  formats:
                    - type: msix
                    - type: msix
                      msix:
                        store: {(store ? "true" : "false")}
                        identityName: Contoso.Editor
                        publisher: CN=Contoso
                        publisherDisplayName: Contoso
            {section}
            """);

        var orchestrator = new DeploymentOrchestrator(
            logger: Logger.None,
            applicationInfoProvider: new EditorInfo(),
            githubDeployer: deployer,
            packagePublisher: new FakePublisher(testRoot),
            microsoftStoreDeployer: deployer);

        return await orchestrator.Run(configPath, new DeployOptions { VersionOverride = version, PackageOnly = packageOnly }, Logger.None);
    }

    private static void AssertSuccess(Result result) => Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");

    private sealed class EditorInfo : IApplicationInfoProvider
    {
        public Task<Result<ApplicationInfo>> Resolve(string path) =>
            Task.FromResult(Result.Success(ApplicationInfoTestFactory.Create(path, assemblyName: "Editor", displayName: "Editor", version: "1.0.0")));
    }

    private sealed class FakePublisher(string root) : IPublisher
    {
        public Task<Result<IDisposableContainer>> Publish(ProjectPublishRequest request)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "publish-" + Guid.NewGuid().ToString("N"))).FullName;
            File.WriteAllText(Path.Combine(directory, "Editor.exe"), "published");
            return Task.FromResult(Result.Success<IDisposableContainer>(new DisposableDirectoryContainer(directory, Logger.None)));
        }
    }

    private sealed class RecordingDeployer : IGitHubReleaseDeployer, IMicrosoftStoreDeployer
    {
        public List<string> Released { get; } = [];

        public List<string> Submitted { get; } = [];

        public StoreIdentity? Identity { get; private set; }

        public async Task<Result> Deploy(GitHubConfig config, string version, IAsyncEnumerable<GeneratedPackage> packages, bool dryRun, ILogger logger)
        {
            await foreach (var package in packages)
            {
                Released.Add(package.FileName);
                package.Dispose();
            }

            return Result.Success();
        }

        public Task<Result> Deploy(MicrosoftStoreConfig config, string version, IReadOnlyCollection<GeneratedPackage> packages, bool dryRun, string configDir, ILogger logger)
        {
            Assert.Equal("tenant", config.TenantId!.Value);
            Assert.Equal("STORE_SECRET", config.ClientSecret!.Name);
            Submitted.AddRange(packages.Select(package => package.FileName));
            Identity = packages.First().StoreIdentity.Value;
            return Task.FromResult(Result.Success());
        }
    }
}
