using Zafiro.DivineBytes;

namespace DotnetDeployer.Domain;

/// <summary>
/// A file that travels with a package and is published beside it, such as the .zsync of an AppImage.
/// </summary>
public sealed record PackageSidecar(string FileName, IByteSource Content);
