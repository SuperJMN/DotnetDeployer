using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;

namespace DotnetDeployer.Tests.Domain;

public class AppImageUpdateInformationTests
{
    private static readonly Maybe<GitHubReleaseTarget> Stable = new GitHubReleaseTarget("SuperJMN", "Calculator", Prerelease: false);
    private static readonly Maybe<GitHubReleaseTarget> Prerelease = new GitHubReleaseTarget("SuperJMN", "Calculator", Prerelease: true);

    [Theory]
    [InlineData(Architecture.X64, "Angor.Avalonia-*-x86_64.AppImage.zsync")]
    [InlineData(Architecture.Arm64, "Angor.Avalonia-*-aarch64.AppImage.zsync")]
    public void Zsync_pattern_matches_the_AppImage_name_with_the_version_as_wildcard(Architecture arch, string expected)
    {
        var pattern = PackageNaming.GetAppImageZsyncPattern("Angor Avalonia", arch);

        Assert.Equal(expected, pattern);
    }

    [Fact]
    public void Releases_on_GitHub_get_update_information_for_the_latest_release()
    {
        var policy = new PackageFormatConfig { Type = "appimage" }.GetAppImageUpdatePolicy(Stable).Value;

        var updateInformation = policy.For("My Calculator", Architecture.X64);

        Assert.Equal(
            "gh-releases-zsync|SuperJMN|Calculator|latest|My.Calculator-*-x86_64.AppImage.zsync",
            updateInformation.Value.Value.ToString());
    }

    [Fact]
    public void Prereleases_follow_every_release_including_later_stable_ones()
    {
        var policy = new PackageFormatConfig { Type = "appimage" }.GetAppImageUpdatePolicy(Prerelease).Value;

        var updateInformation = policy.For("Calculator", Architecture.Arm64);

        Assert.Equal(
            "gh-releases-zsync|SuperJMN|Calculator|latest-all|Calculator-*-aarch64.AppImage.zsync",
            updateInformation.Value.Value.ToString());
    }

    [Fact]
    public void Without_a_GitHub_release_target_AppImages_carry_no_update_information()
    {
        var policy = new PackageFormatConfig { Type = "appimage" }.GetAppImageUpdatePolicy(Maybe<GitHubReleaseTarget>.None).Value;

        var updateInformation = policy.For("Calculator", Architecture.X64);

        Assert.True(updateInformation.Value.HasNoValue);
    }

    [Theory]
    [InlineData("SuperJMN", "")]
    [InlineData("", "Calculator")]
    [InlineData(" ", "Calculator")]
    public void GitHub_configuration_without_owner_and_repo_is_no_release_target(string owner, string repo)
    {
        var target = new GitHubConfig { Owner = owner, Repo = repo }.GetReleaseTarget();

        Assert.True(target.HasNoValue);
    }

    [Fact]
    public void GitHub_configuration_names_the_release_target()
    {
        var target = new GitHubConfig { Owner = "SuperJMN", Repo = "Calculator", Prerelease = true }.GetReleaseTarget();

        Assert.Equal(new GitHubReleaseTarget("SuperJMN", "Calculator", true), target.Value);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("False")]
    public void Update_information_can_be_turned_off(string setting)
    {
        var policy = new PackageFormatConfig { Type = "appimage", UpdateInformation = setting }.GetAppImageUpdatePolicy(Stable).Value;

        var updateInformation = policy.For("Calculator", Architecture.X64);

        Assert.True(updateInformation.Value.HasNoValue);
    }

    [Theory]
    [InlineData(Architecture.X64, "gh-releases-zsync|Someone|Elsewhere|latest|Calc-*-x86_64.AppImage.zsync")]
    [InlineData(Architecture.Arm64, "gh-releases-zsync|Someone|Elsewhere|latest|Calc-*-aarch64.AppImage.zsync")]
    public void A_custom_string_replaces_the_automatic_one_with_the_architecture_filled_in(Architecture arch, string expected)
    {
        var format = new PackageFormatConfig
        {
            Type = "appimage",
            Arch = ["x64", "arm64"],
            UpdateInformation = "gh-releases-zsync|Someone|Elsewhere|latest|Calc-*-{arch}.AppImage.zsync"
        };
        var policy = format.GetAppImageUpdatePolicy(Stable).Value;

        var updateInformation = policy.For("Calculator", arch);

        Assert.Equal(expected, updateInformation.Value.Value.ToString());
    }

    [Fact]
    public void A_custom_string_is_used_even_without_a_GitHub_release_target()
    {
        var format = new PackageFormatConfig { Type = "appimage", UpdateInformation = "zsync|https://example.com/Calc-x86_64.AppImage.zsync" };
        var policy = format.GetAppImageUpdatePolicy(Maybe<GitHubReleaseTarget>.None).Value;

        var updateInformation = policy.For("Calculator", Architecture.X64);

        Assert.Equal("zsync|https://example.com/Calc-x86_64.AppImage.zsync", updateInformation.Value.Value.ToString());
    }

    [Fact]
    public void A_custom_string_without_the_architecture_is_rejected_for_several_architectures()
    {
        var format = new PackageFormatConfig
        {
            Type = "appimage",
            Arch = ["x64", "arm64"],
            UpdateInformation = "gh-releases-zsync|SuperJMN|Calculator|latest|Calc-*-x86_64.AppImage.zsync"
        };

        var policy = format.GetAppImageUpdatePolicy(Stable);

        Assert.True(policy.IsFailure);
        Assert.Contains("{arch}", policy.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_string_without_the_architecture_is_accepted_for_one_architecture()
    {
        var format = new PackageFormatConfig
        {
            Type = "appimage",
            Arch = ["x64"],
            UpdateInformation = "gh-releases-zsync|SuperJMN|Calculator|latest|Calc-*-x86_64.AppImage.zsync"
        };

        var policy = format.GetAppImageUpdatePolicy(Stable);

        Assert.True(policy.IsSuccess, policy.IsFailure ? policy.Error : "");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("gh-releases-zsync|SuperJMN|Calculator|latest")]
    [InlineData("http://example.com/Calc.AppImage.zsync")]
    public void Settings_that_are_neither_false_nor_valid_update_information_are_rejected(string setting)
    {
        var format = new PackageFormatConfig { Type = "appimage", UpdateInformation = setting };

        var policy = format.GetAppImageUpdatePolicy(Stable);

        Assert.True(policy.IsFailure);
        Assert.Contains("updateInformation", policy.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_information_is_only_accepted_for_AppImages()
    {
        var format = new PackageFormatConfig { Type = "deb", UpdateInformation = "false" };

        var policy = format.GetAppImageUpdatePolicy(Stable);

        Assert.True(policy.IsFailure);
        Assert.Contains("appimage", policy.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_information_setting_is_read_from_yaml()
    {
        var configPath = Path.Combine(Path.GetTempPath(), $"dotnet-deployer-update-info-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(configPath, """
            github:
              owner: SuperJMN
              repo: Calculator
              packages:
                - project: src/Calculator/Calculator.csproj
                  formats:
                    - type: appimage
                      updateInformation: false
                    - type: appimage
                      arch: [arm64]
                      updateInformation: "gh-releases-zsync|SuperJMN|Calculator|latest|Calc-*-{arch}.AppImage.zsync"
            """);

        var config = new ConfigReader().Read(configPath);
        File.Delete(configPath);

        var formats = config.Value.GitHub!.Packages[0].Formats;
        Assert.Equal("false", formats[0].UpdateInformation);
        Assert.Equal("gh-releases-zsync|SuperJMN|Calculator|latest|Calc-*-{arch}.AppImage.zsync", formats[1].UpdateInformation);
    }
}
