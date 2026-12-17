using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;

namespace DotnetDeployer.Domain;

/// <summary>
/// Checks, before a release is created, that every AppImage with update information can find its own .zsync in the
/// release and no other.
/// </summary>
public static partial class ReleaseAssetCheck
{
    private const string Fix =
        "Rename the product (its display name) or set 'updateInformation' on the appimage format to a more specific string, or to false.";

    public static Result Check(IReadOnlyCollection<GeneratedPackage> packages, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        var updatable = packages.Where(package => package.UpdateInformation.HasValue).ToList();
        var assetNames = packages.SelectMany(package => package.ReleaseAssets).Select(asset => asset.FileName).ToList();

        var errors = updatable
            .SelectMany(package => package.ReleaseAssets.Select(asset => asset.FileName))
            .Where(name => !IsKeptAsIs(name))
            .Select(name => $"'{name}' has characters that update patterns or GitHub do not keep as they are (only letters A-Z and a-z, digits and . _ - + @ are, and no leading dot). {Fix}")
            .Concat(updatable.SelectMany(package => PatternErrors(package, assetNames, releaseTarget)))
            .ToList();

        return errors.Count == 0
            ? Result.Success()
            : Result.Failure($"AppImage update information: {string.Join(" ", errors)}");
    }

    private static IEnumerable<string> PatternErrors(GeneratedPackage package, IReadOnlyList<string> assetNames, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        var fields = package.UpdateInformation.Value.Split('|');
        if (releaseTarget.HasNoValue || fields.Length != 5 || fields[0] != "gh-releases-zsync" || !Targets(releaseTarget.Value, fields[1], fields[2]))
        {
            yield break;
        }

        // AppImageUpdate looks for "*" + pattern among the assets of the release
        var pattern = fields[4];
        var ownZsync = package.FileName + ".zsync";
        var matches = assetNames.Where(name => FileNamePattern.IsMatch("*" + pattern, name)).ToList();

        if (!matches.Contains(ownZsync, StringComparer.Ordinal))
        {
            yield return $"the pattern '{pattern}' of {package.FileName} does not match its own '{ownZsync}', so updates would not find it. {Fix}";
        }

        var others = matches.Where(name => !string.Equals(name, ownZsync, StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
        {
            yield return $"the pattern '{pattern}' of {package.FileName} also matches {string.Join(", ", others.Select(name => $"'{name}'"))}, so updates could download another application. {Fix}";
        }
    }

    private static bool Targets(GitHubReleaseTarget releaseTarget, string owner, string repo)
    {
        return string.Equals(owner, releaseTarget.Owner, StringComparison.OrdinalIgnoreCase)
               && string.Equals(repo, releaseTarget.Repo, StringComparison.OrdinalIgnoreCase);
    }

    // GitHub replaces other characters in asset names (spaces and parentheses become dots, names it cannot keep
    // become "default"), and | * ? [ ] \ would be read as part of the update information or its pattern
    private static bool IsKeptAsIs(string name) => KeptAsIs().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9_+@\-][A-Za-z0-9._+@\-]*$")]
    private static partial Regex KeptAsIs();
}
