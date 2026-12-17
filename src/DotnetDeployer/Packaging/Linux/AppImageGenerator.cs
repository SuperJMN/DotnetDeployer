using CSharpFunctionalExtensions;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging;
using DotnetDeployer.Versioning;
using DotnetProjectKit;
using DotnetPackaging.AppImage;
using DotnetPackaging.Publish;
using Serilog;
using Zafiro.DivineBytes;
using IOPath = System.IO.Path;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Packaging.Linux;

/// <summary>
/// Generates AppImage packages.
/// </summary>
public class AppImageGenerator : IPublishedProjectPackageGenerator
{
    private readonly AppImageUpdatePolicy updatePolicy;
    private readonly IPublisher? publisher;
    private readonly IAppImagePublishedProjectPackager packager;

    public AppImageGenerator() : this(AppImageUpdatePolicy.Disabled)
    {
    }

    /// <param name="updatePolicy">Decides the update information each AppImage embeds; AppImages that carry it get their .zsync as a sidecar.</param>
    public AppImageGenerator(AppImageUpdatePolicy updatePolicy) : this(updatePolicy, null, null)
    {
    }

    internal AppImageGenerator(IPublisher? publisher, IAppImagePublishedProjectPackager? packager)
        : this(AppImageUpdatePolicy.Disabled, publisher, packager)
    {
    }

    internal AppImageGenerator(
        AppImageUpdatePolicy updatePolicy,
        IPublisher? publisher,
        IAppImagePublishedProjectPackager? packager)
    {
        this.updatePolicy = updatePolicy;
        this.publisher = publisher;
        this.packager = packager ?? new AppImagePublishedProjectPackager();
    }

    public PackageType Type => PackageType.AppImage;

    public async Task<Result<GeneratedPackage>> Generate(
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        logger.Debug("Generating AppImage for {Project} ({Arch})", projectPath, arch);

        var contextResult = ProjectPackagingContext.FromProject(projectPath, logger);
        if (contextResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(contextResult.Error);
        }

        var publishResult = await GetPublisher(logger).Publish(CreatePublishRequest(projectPath, arch, applicationInfo));
        if (publishResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(publishResult.Error);
        }

        using var publishedProject = publishResult.Value;
        return await Pack(publishedProject, contextResult.Value, projectPath, arch, applicationInfo, outputPath, logger);
    }

    public PackagePublishPlan CreatePublishPlan(string projectPath, Architecture arch, ApplicationInfo applicationInfo) =>
        PackagePublishPlans.Linux(projectPath, arch, applicationInfo);

    public async Task<Result<GeneratedPackage>> GenerateFromPublishedProject(
        IContainer publishedProject,
        ProjectPackagingContext context,
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        return await Pack(publishedProject, context, projectPath, arch, applicationInfo, outputPath, logger);
    }

    private async Task<Result<GeneratedPackage>> Pack(
        IContainer publishedProject,
        ProjectPackagingContext context,
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        var fileName = PackageNaming.GetFileName(applicationInfo.DisplayName.Value, applicationInfo.Version.Value, PackageType.AppImage, arch);
        var outputFile = IOPath.Combine(outputPath, fileName);
        var updateInformation = updatePolicy.For(applicationInfo.DisplayName.Value, arch);
        if (updateInformation.IsFailure)
        {
            return Result.Failure<GeneratedPackage>($"Invalid AppImage update information for {fileName}: {updateInformation.Error}");
        }

        var containerResult = await AppImageIconContainer.AddResolvedIcon(publishedProject, projectPath, applicationInfo, logger);
        if (containerResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(containerResult.Error);
        }

        var metadata = CreatePackagerMetadata(applicationInfo);
        metadata.AppImageOptions.UpdateInformation = updateInformation.Value;
        if (updateInformation.Value.HasValue)
        {
            logger.Information("{FileName} embeds update information {UpdateInformation}", fileName, updateInformation.Value.Value.ToString());
        }

        var result = await packager.PackPublishedProject(containerResult.Value, context, outputFile, metadata, logger);
        if (result.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(result.Error);
        }

        // DotnetPackaging writes the .zsync beside the AppImage whenever the AppImage carries update information
        var zsyncFile = outputFile + ".zsync";
        if (updateInformation.Value.HasValue && !File.Exists(zsyncFile))
        {
            return Result.Failure<GeneratedPackage>($"The AppImage {fileName} carries update information, but its .zsync was not written to {zsyncFile}.");
        }

        return Result.Success(new GeneratedPackage
        {
            FileName = fileName,
            Type = PackageType.AppImage,
            Architecture = arch,
            Content = PackageContent.FromFile(outputFile),
            UpdateInformation = updateInformation.Value.Map(information => information.ToString()),
            Sidecars = updateInformation.Value.HasValue
                ? [new PackageSidecar(IOPath.GetFileName(zsyncFile), PackageContent.FromFile(zsyncFile))]
                : []
        });
    }

    private IPublisher GetPublisher(ILogger logger)
    {
        return publisher ?? new DotnetPublisher(Maybe<ILogger>.From(logger));
    }

    private static ProjectPublishRequest CreatePublishRequest(string projectPath, Architecture arch, ApplicationInfo applicationInfo)
    {
        return new ProjectPublishRequest(projectPath)
        {
            SelfContained = true,
            Configuration = "Release",
            Rid = arch.ToLinuxRid(),
            MsBuildProperties = PublishVersionProperties.For(applicationInfo.Version.Value)
        };
    }

    private static AppImagePackagerMetadata CreatePackagerMetadata(ApplicationInfo applicationInfo)
    {
        var packagerMetadata = new AppImagePackagerMetadata();
        packagerMetadata.PackageOptions.ApplyApplicationInfo(applicationInfo);
        PreferExecutableStartupWmClassForConvention(packagerMetadata, applicationInfo);
        return packagerMetadata;
    }

    private static void PreferExecutableStartupWmClassForConvention(AppImagePackagerMetadata metadata, ApplicationInfo applicationInfo)
    {
        var startupWmClass = applicationInfo.StartupWmClass;
        var executableName = applicationInfo.ExecutableName.Value;
        if (startupWmClass?.Source != ApplicationInfoSource.Convention ||
            string.IsNullOrWhiteSpace(executableName) ||
            string.Equals(startupWmClass.Value, executableName, StringComparison.Ordinal))
        {
            return;
        }

        metadata.PackageOptions.WithStartupWmClass(executableName);
    }
}
