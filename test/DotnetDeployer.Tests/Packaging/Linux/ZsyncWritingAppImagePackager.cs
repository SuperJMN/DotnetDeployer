using CSharpFunctionalExtensions;
using DotnetDeployer.Packaging.Linux;
using DotnetPackaging.AppImage;
using Serilog;
using Zafiro.DivineBytes;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Tests.Packaging.Linux;

/// <summary>
/// Stands in for DotnetPackaging's AppImage packager, which downloads the AppImage runtime. Like the real one, it
/// writes the AppImage and, when the AppImage carries update information, the .zsync beside it as &lt;output&gt;.zsync.
/// </summary>
internal sealed class ZsyncWritingAppImagePackager : IAppImagePublishedProjectPackager
{
    private readonly List<string?> updateInformation = [];

    public IReadOnlyList<string?> UpdateInformation => updateInformation;

    public async Task<Result> PackPublishedProject(
        IContainer publishedProject,
        ProjectPackagingContext context,
        string outputPath,
        AppImagePackagerMetadata metadata,
        ILogger logger)
    {
        var embedded = metadata.AppImageOptions.UpdateInformation.Map(information => information.ToString());
        updateInformation.Add(embedded.GetValueOrDefault());

        await File.WriteAllTextAsync(outputPath, "appimage");
        if (embedded.HasValue)
        {
            await File.WriteAllTextAsync(outputPath + ".zsync", "zsync for " + System.IO.Path.GetFileName(outputPath));
        }

        return Result.Success();
    }
}
