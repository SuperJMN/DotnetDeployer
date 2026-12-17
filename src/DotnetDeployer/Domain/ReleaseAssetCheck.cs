using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;

namespace DotnetDeployer.Domain;

/// <summary>
/// Checks the assets of a release before it is created: no two assets may share a name, and every AppImage whose
/// update information looks for its .zsync among the assets of this release must find its own .zsync and no other.
/// </summary>
public static partial class ReleaseAssetCheck
{
    private const string UpdateFix =
        "Rename the product (its display name) or set 'updateInformation' on the appimage format to a more specific string, or to false.";

    public static Result Check(IReadOnlyCollection<GeneratedPackage> packages, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        var assetNames = packages.SelectMany(package => package.ReleaseAssets).Select(asset => asset.FileName).ToList();
        var lookingInThisRelease = packages
            .Select(package => (Package: package, Pattern: PatternInThisRelease(package, releaseTarget)))
            .Where(item => item.Pattern.HasValue)
            .ToList();

        var errors = DuplicateErrors(assetNames)
            .Concat(lookingInThisRelease
                .SelectMany(item => item.Package.ReleaseAssets.Select(asset => asset.FileName))
                .Where(name => !IsKeptAsIs(name))
                .Select(name => $"'{name}' has characters that update patterns or GitHub do not keep as they are (only letters A-Z and a-z, digits and . _ - + @ are, and no leading dot). {UpdateFix}"))
            .Concat(lookingInThisRelease.SelectMany(item => PatternErrors(item.Package, item.Pattern.Value, assetNames)))
            .ToList();

        return errors.Count == 0
            ? Result.Success()
            : Result.Failure($"Release assets: {string.Join(" ", errors)}");
    }

    private static IEnumerable<string> DuplicateErrors(IEnumerable<string> assetNames)
    {
        return assetNames
            .GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Count()} packages are named '{group.Key}', so they would overwrite each other. Give the projects different display names, or remove the repeated format or architecture.");
    }

    // The pattern of gh-releases-zsync update information that searches the releases of this repository.
    // Other update information (zsync URLs, other repositories) does not depend on the names in this release.
    private static Maybe<string> PatternInThisRelease(GeneratedPackage package, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        if (package.UpdateInformation.HasNoValue || releaseTarget.HasNoValue)
        {
            return Maybe<string>.None;
        }

        var fields = package.UpdateInformation.Value.Split('|');
        return fields.Length == 5 && fields[0] == "gh-releases-zsync" && Targets(releaseTarget.Value, fields[1], fields[2])
            ? fields[4]
            : Maybe<string>.None;
    }

    private static IEnumerable<string> PatternErrors(GeneratedPackage package, string pattern, IReadOnlyList<string> assetNames)
    {
        // AppImageUpdate takes the first asset of the release whose name matches "*" + pattern
        var ownZsync = package.FileName + ".zsync";
        var matches = assetNames.Where(name => FileNamePattern.IsMatch("*" + pattern, name)).Distinct().ToList();

        if (!matches.Contains(ownZsync, StringComparer.Ordinal))
        {
            yield return $"The update pattern '{pattern}' of {package.FileName} does not match its own '{ownZsync}', so updates would not find it. {UpdateFix}";
        }

        var others = matches.Where(name => !string.Equals(name, ownZsync, StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
        {
            yield return $"The update pattern '{pattern}' of {package.FileName} also matches {string.Join(", ", others.Select(name => $"'{name}'"))}, so updates could download the wrong file. {UpdateFix}";
        }
    }

    private static bool Targets(GitHubReleaseTarget releaseTarget, string owner, string repo)
    {
        return string.Equals(owner, releaseTarget.Owner, StringComparison.OrdinalIgnoreCase)
               && string.Equals(repo, releaseTarget.Repo, StringComparison.OrdinalIgnoreCase);
    }

    // GitHub replaces other characters in asset names (spaces and parentheses become dots, names it cannot keep
    // become "default"), and | * ? [ ] \ would be read as part of the update information or its pattern.
    // '+' is kept: GitHub serves an asset named "a+b" at both ".../a+b" and ".../a%2Bb".
    private static bool IsKeptAsIs(string name) => KeptAsIs().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9_+@\-][A-Za-z0-9._+@\-]*$")]
    private static partial Regex KeptAsIs();
}
