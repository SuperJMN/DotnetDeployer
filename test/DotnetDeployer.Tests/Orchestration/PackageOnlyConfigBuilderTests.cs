using DotnetDeployer.Configuration;
using DotnetDeployer.Orchestration;

namespace DotnetDeployer.Tests.Orchestration;

public class PackageOnlyConfigBuilderTests
{
    [Fact]
    public void Build_ShouldSelectProjectAndApplyTargetOverlay()
    {
        var config = new GitHubConfig
        {
            OutputDir = "artifacts",
            Packages =
            [
                new ProjectPackagesConfig
                {
                    Project = "src/App/App.csproj",
                    Formats = [new PackageFormatConfig { Type = "deb", Arch = ["x64"] }]
                },
                new ProjectPackagesConfig
                {
                    Project = "src/Other/Other.csproj",
                    Formats = [new PackageFormatConfig { Type = "dmg", Arch = ["arm64"] }]
                }
            ]
        };

        var target = PackageTarget.Parse("exe-setup:x64").Value;

        var result = PackageOnlyConfigBuilder.Build(
            config,
            packageProject: "src/App/App.csproj",
            targets: [target],
            outputDirOverride: "out");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal("out", result.Value.OutputDir);
        var package = Assert.Single(result.Value.Packages);
        Assert.Equal("src/App/App.csproj", package.Project);
        var format = Assert.Single(package.Formats);
        Assert.Equal("exe-setup", format.Type);
        Assert.Equal(["x64"], format.Arch);
    }

    [Fact]
    public void Build_WhenNoProjectAndMultiplePackages_ShouldFail()
    {
        var config = new GitHubConfig
        {
            Packages =
            [
                new ProjectPackagesConfig { Project = "src/App/App.csproj" },
                new ProjectPackagesConfig { Project = "src/Other/Other.csproj" }
            ]
        };

        var result = PackageOnlyConfigBuilder.Build(config, null, [], null);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Build_ShouldKeepEveryFormatOfTheTargetTypeWithItsConfiguration()
    {
        var config = new GitHubConfig
        {
            Packages =
            [
                new ProjectPackagesConfig
                {
                    Project = "src/App/App.csproj",
                    Formats =
                    [
                        new PackageFormatConfig { Type = "msix", Arch = ["x64"], Msix = new MsixConfig { IdentityName = "Direct" } },
                        new PackageFormatConfig { Type = "deb", Arch = ["x64"] },
                        new PackageFormatConfig { Type = "msix", Arch = ["x64"], Msix = new MsixConfig { Store = true } }
                    ]
                }
            ]
        };

        var result = PackageOnlyConfigBuilder.Build(config, null, [PackageTarget.Parse("msix:arm64").Value], null);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        var formats = Assert.Single(result.Value.Packages).Formats;
        Assert.Equal(2, formats.Count);
        Assert.All(formats, format => Assert.Equal(["arm64"], format.Arch));
        Assert.Equal("Direct", formats[0].Msix!.IdentityName);
        Assert.True(formats[1].Msix!.Store);
    }
}
