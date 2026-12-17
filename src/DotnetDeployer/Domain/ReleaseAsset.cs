using Zafiro.DivineBytes;

namespace DotnetDeployer.Domain;

/// <summary>
/// A file uploaded to a release.
/// </summary>
public sealed record ReleaseAsset(string FileName, IByteSource Content, string ContentType);
