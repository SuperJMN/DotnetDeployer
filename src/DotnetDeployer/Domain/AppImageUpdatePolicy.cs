using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage;

namespace DotnetDeployer.Domain;

/// <summary>
/// Decides the update information each AppImage embeds, which tells update tools such as AppImageUpdate where to
/// find newer versions.
/// </summary>
public sealed class AppImageUpdatePolicy
{
    /// <summary>
    /// Replaced in a custom update information string by the architecture as AppImage names spell it.
    /// </summary>
    public const string ArchPlaceholder = "{arch}";

    private readonly Func<string, Architecture, Result<Maybe<UpdateInformation>>> resolve;

    private AppImageUpdatePolicy(Func<string, Architecture, Result<Maybe<UpdateInformation>>> resolve)
    {
        this.resolve = resolve;
    }

    /// <summary>
    /// AppImages carry no update information.
    /// </summary>
    public static AppImageUpdatePolicy Disabled { get; } = new((_, _) => Result.Success(Maybe<UpdateInformation>.None));

    /// <summary>
    /// AppImages released on GitHub point to the release channel of their repository:
    /// <c>gh-releases-zsync|owner|repo|channel|{Name}-*-{arch}.AppImage.zsync</c>. Without a release target they
    /// carry no update information.
    /// </summary>
    public static AppImageUpdatePolicy Automatic(Maybe<GitHubReleaseTarget> releaseTarget) => new((productName, arch) =>
        releaseTarget.HasValue
            ? UpdateInformation.GitHubReleases(
                    releaseTarget.Value.Owner,
                    releaseTarget.Value.Repo,
                    releaseTarget.Value.UpdateChannel,
                    PackageNaming.GetAppImageZsyncPattern(productName, arch))
                .Map(Maybe.From)
            : Result.Success(Maybe<UpdateInformation>.None));

    /// <summary>
    /// AppImages carry the given update information, with <see cref="ArchPlaceholder"/> replaced by their architecture.
    /// </summary>
    public static AppImageUpdatePolicy Custom(string template) => new((_, arch) => Fill(template, arch).Map(Maybe.From));

    /// <summary>
    /// Reads a custom update information string for one architecture.
    /// </summary>
    public static Result<UpdateInformation> Fill(string template, Architecture arch)
    {
        return UpdateInformation.Parse(template.Replace(ArchPlaceholder, PackageNaming.GetAppImageArchName(arch), StringComparison.Ordinal));
    }

    /// <summary>
    /// The update information of the AppImage of a product for one architecture, if it carries any.
    /// </summary>
    public Result<Maybe<UpdateInformation>> For(string productName, Architecture arch) => resolve(productName, arch);
}
