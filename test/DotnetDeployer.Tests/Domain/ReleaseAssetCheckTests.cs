using CSharpFunctionalExtensions;
using DotnetDeployer.Domain;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Tests.Domain;

public class ReleaseAssetCheckTests
{
    private static readonly Maybe<GitHubReleaseTarget> Release = new GitHubReleaseTarget("SuperJMN", "Tools", Prerelease: false);

    [Fact]
    public void AppImages_whose_patterns_only_match_their_own_zsync_are_accepted()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("Calculator-1.0-aarch64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-aarch64.AppImage.zsync"),
            Package("calculator-1.0-linux-x86_64.deb", PackageType.Deb)
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    [Fact]
    public void A_pattern_that_also_matches_a_longer_name_ending_in_the_same_text_is_rejected()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("FIFOCalculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|FIFOCalculator-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains("Calculator-*-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
        Assert.Contains("FIFOCalculator-1.0-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
        Assert.Contains("updateInformation", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pattern_whose_wildcard_also_covers_another_product_name_is_rejected()
    {
        var packages = new[]
        {
            UpdatableAppImage("MyApp-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|MyApp-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("MyApp-Pro-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|MyApp-Pro-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains("MyApp-*-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
        Assert.Contains("MyApp-Pro-1.0-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pattern_that_does_not_match_its_own_zsync_is_rejected()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calc-*-aarch64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains("Calculator-1.0-x86_64.AppImage.zsync", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Repository_names_are_compared_without_case()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|superjmn|tools|latest|Calculator-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("FIFOCalculator-1.0-x86_64.AppImage", "gh-releases-zsync|superjmn|tools|latest|FIFOCalculator-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Patterns_that_point_to_another_repository_are_not_matched_against_this_release()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Elsewhere|latest|Calculator-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("FIFOCalculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|FIFOCalculator-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    [Fact]
    public void A_custom_pattern_that_also_matches_the_AppImage_of_another_package_is_rejected()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calc-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|[zZ]*"),
            Package("Zed-1.0-x86_64.AppImage", PackageType.AppImage)
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains("'Zed-1.0-x86_64.AppImage'", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_pattern_that_also_matches_its_own_AppImage_is_rejected()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calc-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calc-*")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains("'Calc-1.0-x86_64.AppImage'", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_packages_with_the_same_file_name_are_rejected()
    {
        var packages = new[]
        {
            Package("calculator-1.0-android.apk", PackageType.Apk),
            Package("calculator-1.0-android.apk", PackageType.Apk)
        };

        var result = ReleaseAssetCheck.Check(packages, Maybe<GitHubReleaseTarget>.None);

        Assert.True(result.IsFailure);
        Assert.Contains("calculator-1.0-android.apk", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("My[App]-1.0-x86_64.AppImage")]
    [InlineData("My*App-1.0-x86_64.AppImage")]
    [InlineData("My?App-1.0-x86_64.AppImage")]
    [InlineData("My\\App-1.0-x86_64.AppImage")]
    [InlineData("Calculadora.Básica-1.0-x86_64.AppImage")]
    [InlineData("My.App.(Beta)-1.0-x86_64.AppImage")]
    public void Names_that_patterns_or_GitHub_cannot_keep_as_they_are_are_rejected(string appImageName)
    {
        var packages = new[]
        {
            UpdatableAppImage(appImageName, "gh-releases-zsync|SuperJMN|Tools|latest|*-1.0-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsFailure);
        Assert.Contains(appImageName, result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zsync|https://example.com/downloads/app.AppImage.zsync")]
    [InlineData("gh-releases-zsync|SuperJMN|Elsewhere|latest|Calculadora.*.zsync")]
    public void Names_are_free_when_the_update_information_does_not_look_for_this_release(string updateInformation)
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculadora.Básica (Beta)-1.0-x86_64.AppImage", updateInformation)
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    [Fact]
    public void Plus_and_at_signs_are_kept_in_names()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calc+Plus@Home-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calc+Plus@Home-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    [Fact]
    public void AppImages_without_update_information_are_not_checked()
    {
        var packages = new[]
        {
            Package("Calculadora.Básica-1.0-x86_64.AppImage", PackageType.AppImage)
        };

        var result = ReleaseAssetCheck.Check(packages, Release);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    [Fact]
    public void Without_a_release_target_patterns_are_not_matched()
    {
        var packages = new[]
        {
            UpdatableAppImage("Calculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|Calculator-*-x86_64.AppImage.zsync"),
            UpdatableAppImage("FIFOCalculator-1.0-x86_64.AppImage", "gh-releases-zsync|SuperJMN|Tools|latest|FIFOCalculator-*-x86_64.AppImage.zsync")
        };

        var result = ReleaseAssetCheck.Check(packages, Maybe<GitHubReleaseTarget>.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    private static GeneratedPackage UpdatableAppImage(string fileName, string updateInformation)
    {
        return new GeneratedPackage
        {
            FileName = fileName,
            Type = PackageType.AppImage,
            Architecture = Architecture.X64,
            Content = ByteSource.FromString("appimage"),
            UpdateInformation = updateInformation,
            Sidecars = [new PackageSidecar(fileName + ".zsync", ByteSource.FromString("zsync"))]
        };
    }

    private static GeneratedPackage Package(string fileName, PackageType type)
    {
        return new GeneratedPackage
        {
            FileName = fileName,
            Type = type,
            Architecture = Architecture.X64,
            Content = ByteSource.FromString(fileName)
        };
    }
}
