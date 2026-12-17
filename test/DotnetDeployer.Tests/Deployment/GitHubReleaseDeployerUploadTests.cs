using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Tests.Deployment;

public class GitHubReleaseDeployerUploadTests
{
    [Fact]
    public async Task Each_AppImage_is_uploaded_followed_by_its_zsync()
    {
        using var github = new FakeGitHubServer();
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

        var result = await new GitHubReleaseDeployer(phaseReporter: null, github.Address).Deploy(
            new GitHubConfig { Owner = "SuperJMN", Repo = "Calculator", Token = ValueSourceConfig.Literal("fake-token") },
            "1.0",
            packages.ToAsyncEnumerable(),
            dryRun: false,
            new LoggerConfiguration().CreateLogger());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Empty(github.UnexpectedRequests);
        Assert.Equal(
            [
                ("Calculator-1.0-x86_64.AppImage", "appimage x64"),
                ("Calculator-1.0-x86_64.AppImage.zsync", "zsync x64"),
                ("calculator-1.0-linux-x86_64.deb", "deb x64")
            ],
            github.Uploads.Select(upload => (upload.Name, upload.Text)));
    }
}
