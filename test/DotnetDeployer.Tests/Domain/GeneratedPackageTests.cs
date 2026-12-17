using CSharpFunctionalExtensions;
using DotnetDeployer.Domain;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Tests.Domain;

public class GeneratedPackageTests
{
    [Fact]
    public void Disposing_a_package_releases_its_sidecars_too()
    {
        var zsync = new DisposableByteSource();
        var package = new GeneratedPackage
        {
            FileName = "Calculator-1.0-x86_64.AppImage",
            Type = PackageType.AppImage,
            Architecture = Architecture.X64,
            Content = ByteSource.FromString("appimage"),
            Sidecars = [new PackageSidecar("Calculator-1.0-x86_64.AppImage.zsync", zsync)]
        };

        package.Dispose();

        Assert.True(zsync.IsDisposed);
    }

    private sealed class DisposableByteSource : IByteSource, IDisposable
    {
        public bool IsDisposed { get; private set; }
        public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => AsyncEnumerable.Empty<ReadOnlyMemory<byte>>();
        public Maybe<long> Length => 0L;
        public void Dispose() => IsDisposed = true;
    }
}
