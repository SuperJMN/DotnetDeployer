using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Tests.Deployment;

public class GitHubReleaseDeployerUploadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Release_goes_public_only_after_the_AppImage_zsync_and_other_packages_are_uploaded(bool prerelease)
    {
        using var github = new FakeGitHubServer();

        var result = await Deploy(github, prerelease: prerelease);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Empty(github.UnexpectedRequests);
        Assert.Equal([(true, prerelease, 0), (false, prerelease, 3)], github.ReleaseStates);
        Assert.Equal(
            [
                ("Calculator-1.0-x86_64.AppImage", "appimage x64"),
                ("Calculator-1.0-x86_64.AppImage.zsync", "zsync x64"),
                ("calculator-1.0-linux-x86_64.deb", "deb x64")
            ],
            github.Uploads.Select(upload => (upload.Name, upload.Text)));
    }

    [Fact]
    public async Task Requested_draft_stays_unpublished_with_all_its_assets()
    {
        using var github = new FakeGitHubServer();

        var result = await Deploy(github, draft: true, prerelease: true);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Empty(github.UnexpectedRequests);
        Assert.Equal([(true, true, 0)], github.ReleaseStates);
        Assert.Equal(3, github.Uploads.Count);
        Assert.False(github.Deleted);
    }

    [Fact]
    public async Task Failed_zsync_upload_discards_the_draft_without_ever_publishing_it()
    {
        using var github = new FakeGitHubServer { RejectedAsset = "Calculator-1.0-x86_64.AppImage.zsync" };

        var result = await Deploy(github);

        Assert.True(result.IsFailure);
        Assert.Empty(github.UnexpectedRequests);
        Assert.Equal([(true, false, 0)], github.ReleaseStates);
        Assert.Single(github.Uploads);
        Assert.True(github.Deleted);
    }

    private static Task<Result> Deploy(FakeGitHubServer github, bool draft = false, bool prerelease = false)
    {
        var packages = new[]
        {
            new GeneratedPackage
            {
                FileName = "Calculator-1.0-x86_64.AppImage",
                Type = PackageType.AppImage,
                Architecture = Architecture.X64,
                Content = ByteSource.FromString("appimage x64"),
                UpdateInformation = "gh-releases-zsync|SuperJMN|Calculator|latest|Calculator-*-x86_64.AppImage.zsync",
                Sidecars = [new PackageSidecar("Calculator-1.0-x86_64.AppImage.zsync", ByteSource.FromString("zsync x64"))]
            },
            new GeneratedPackage
            {
                FileName = "calculator-1.0-linux-x86_64.deb",
                Type = PackageType.Deb,
                Architecture = Architecture.X64,
                Content = ByteSource.FromString("deb x64")
            }
        };

        return new GitHubReleaseDeployer(phaseReporter: null, github.Address).Deploy(
            new GitHubConfig
            {
                Owner = "SuperJMN",
                Repo = "Calculator",
                Token = ValueSourceConfig.Literal("fake-token"),
                Draft = draft,
                Prerelease = prerelease
            },
            "1.0",
            packages.ToAsyncEnumerable(),
            dryRun: false,
            new LoggerConfiguration().CreateLogger());
    }
}
