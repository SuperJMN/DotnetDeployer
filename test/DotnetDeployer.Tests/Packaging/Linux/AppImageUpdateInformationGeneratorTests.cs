using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Linux;
using DotnetPackaging.Publish;
using Serilog.Core;
using Zafiro.DivineBytes;
using IOPath = System.IO.Path;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Tests.Packaging.Linux;

public sealed class AppImageUpdateInformationGeneratorTests : IDisposable
{
    private readonly string tempDir = IOPath.Combine(IOPath.GetTempPath(), $"DotnetDeployer.AppImageUpdateTests.{Guid.NewGuid():N}");

    public AppImageUpdateInformationGeneratorTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AppImage_released_on_GitHub_embeds_its_update_information_and_carries_its_zsync()
    {
        var packager = new ZsyncWritingAppImagePackager();
        var policy = new PackageFormatConfig { Type = "appimage" }
            .GetAppImageUpdatePolicy(new GitHubReleaseTarget("SuperJMN", "Calculator", Prerelease: false)).Value;
        var generator = new AppImageGenerator(policy, publisher: null, packager);

        var result = await Generate(generator);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        using var package = result.Value;
        Assert.Equal(["gh-releases-zsync|SuperJMN|Calculator|latest|Calculator-*-x86_64.AppImage.zsync"], packager.UpdateInformation);
        Assert.Equal("gh-releases-zsync|SuperJMN|Calculator|latest|Calculator-*-x86_64.AppImage.zsync", package.UpdateInformation.GetValueOrDefault());
        var sidecar = Assert.Single(package.Sidecars);
        Assert.Equal("Calculator-1.2.3-x86_64.AppImage.zsync", sidecar.FileName);
        Assert.Equal("zsync for Calculator-1.2.3-x86_64.AppImage", (await sidecar.Content.ReadAllText()).Value);
    }

    [Fact]
    public async Task AppImage_without_update_information_has_no_zsync()
    {
        var packager = new ZsyncWritingAppImagePackager();
        var policy = new PackageFormatConfig { Type = "appimage", UpdateInformation = "false" }
            .GetAppImageUpdatePolicy(new GitHubReleaseTarget("SuperJMN", "Calculator", Prerelease: false)).Value;
        var generator = new AppImageGenerator(policy, publisher: null, packager);

        var result = await Generate(generator);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        using var package = result.Value;
        Assert.Equal([null], packager.UpdateInformation);
        Assert.True(package.UpdateInformation.HasNoValue);
        Assert.Empty(package.Sidecars);
    }

    [Fact]
    public async Task AppImage_with_update_information_but_no_zsync_written_fails()
    {
        var packager = new ZsyncWritingAppImagePackager(writesZsync: false);
        var policy = new PackageFormatConfig { Type = "appimage" }
            .GetAppImageUpdatePolicy(new GitHubReleaseTarget("SuperJMN", "Calculator", Prerelease: false)).Value;
        var generator = new AppImageGenerator(policy, publisher: null, packager);

        var result = await Generate(generator);

        Assert.True(result.IsFailure);
        Assert.Contains("Calculator-1.2.3-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
    }

    private async Task<Result<GeneratedPackage>> Generate(AppImageGenerator generator)
    {
        var projectPath = IOPath.Combine(tempDir, "Calculator.csproj");
        await File.WriteAllTextAsync(projectPath, "<Project />");
        var publishDir = Directory.CreateDirectory(IOPath.Combine(tempDir, "publish")).FullName;
        await File.WriteAllTextAsync(IOPath.Combine(publishDir, "Calculator"), "binary");
        var outputDir = Directory.CreateDirectory(IOPath.Combine(tempDir, "out")).FullName;
        var applicationInfo = ApplicationInfoTestFactory.Create(projectPath, assemblyName: "Calculator", displayName: "Calculator", version: "1.2.3");
        var context = ProjectPackagingContext.FromApplicationInfo(applicationInfo, Logger.None).Value;

        using var published = new DisposableDirectoryContainer(publishDir, Logger.None);
        return await generator.GenerateFromPublishedProject(published, context, projectPath, Architecture.X64, applicationInfo, outputDir, Logger.None);
    }
}
