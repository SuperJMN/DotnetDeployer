using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Domain;
using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// GitHub release deployment configuration.
/// </summary>
public class GitHubConfig
{
    [YamlMember(Alias = "enabled")]
    public bool Enabled { get; set; } = true;

    [YamlMember(Alias = "owner")]
    public string Owner { get; set; } = "";

    [YamlMember(Alias = "repo")]
    public string Repo { get; set; } = "";

    [YamlMember(Alias = "token")]
    public ValueSourceConfig? Token { get; set; }

    [YamlMember(Alias = "draft")]
    public bool Draft { get; set; }

    [YamlMember(Alias = "prerelease")]
    public bool Prerelease { get; set; }

    /// <summary>
    /// Output directory for generated packages. Relative to config file location.
    /// </summary>
    [YamlMember(Alias = "outputDir")]
    public string? OutputDir { get; set; }

    [YamlMember(Alias = "packages")]
    public List<ProjectPackagesConfig> Packages { get; set; } = new();

    /// <summary>
    /// The repository whose releases receive the packages, when both owner and repo are set.
    /// </summary>
    public Maybe<GitHubReleaseTarget> GetReleaseTarget()
    {
        return string.IsNullOrWhiteSpace(Owner) || string.IsNullOrWhiteSpace(Repo)
            ? Maybe<GitHubReleaseTarget>.None
            : new GitHubReleaseTarget(Owner, Repo, Prerelease);
    }
}
