using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Domain;

/// <summary>
/// Represents a generated package ready for deployment.
/// </summary>
public sealed class GeneratedPackage : IDisposable
{
    private bool isDisposed;

    public required string FileName { get; init; }
    public required PackageType Type { get; init; }
    public required Architecture Architecture { get; init; }
    public required IByteSource Content { get; init; }

    /// <summary>
    /// Files published beside the package, such as the .zsync of an AppImage. They are disposed with the package.
    /// </summary>
    public IReadOnlyList<PackageSidecar> Sidecars { get; init; } = [];

    /// <summary>
    /// The update information embedded in the package, for AppImages that carry it.
    /// </summary>
    public Maybe<string> UpdateInformation { get; init; } = Maybe<string>.None;

    /// <summary>
    /// The identity of the package in the Microsoft Store, for those that are meant for it.
    /// </summary>
    public Maybe<StoreIdentity> StoreIdentity { get; init; } = Maybe<StoreIdentity>.None;

    /// <summary>
    /// The files to publish for this package, in upload order: the package itself, then its sidecars.
    /// </summary>
    public IEnumerable<ReleaseAsset> ReleaseAssets =>
        Sidecars
            .Select(sidecar => new ReleaseAsset(sidecar.FileName, sidecar.Content, "application/octet-stream"))
            .Prepend(new ReleaseAsset(FileName, Content, PackageContentTypes.For(Type)));

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;

        foreach (var content in Sidecars.Select(sidecar => sidecar.Content).Prepend(Content))
        {
            if (content is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
