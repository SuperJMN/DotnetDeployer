namespace DotnetDeployer.Domain;

/// <summary>
/// The GitHub repository whose releases receive the packages.
/// </summary>
public sealed record GitHubReleaseTarget(string Owner, string Repo, bool Prerelease)
{
    /// <summary>
    /// The release AppImageUpdate looks for: <c>latest</c>, or <c>latest-all</c> for prereleases, which also
    /// considers prereleases, so their users move on to the next release, stable or not.
    /// </summary>
    public string UpdateChannel => Prerelease ? "latest-all" : "latest";
}
