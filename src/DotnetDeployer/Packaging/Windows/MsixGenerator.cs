using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Godot;
using DotnetPackaging.Msix;
using DotnetPackaging.Msix.Core.Manifest;
using DotnetPackaging.Publish;
using DotnetProjectKit;
using Serilog;
using Zafiro.DivineBytes;
using IOPath = System.IO.Path;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Packaging.Windows;

/// <summary>
/// Generates MSIX packages: signed with a certificate to be installed directly, or with the identity the
/// Microsoft Store assigned to the application, to be uploaded to it.
/// </summary>
public class MsixGenerator : IPublishedProjectPackageGenerator
{
    private const int MaxDisplayNameLength = 256;
    private const int MaxDescriptionLength = 2048;
    private const int MaxShortNameLength = 40;

    private readonly MsixConfig config;

    public MsixGenerator(MsixConfig? config = null)
    {
        this.config = config ?? new MsixConfig();
    }

    public PackageType Type => PackageType.Msix;

    public async Task<Result<GeneratedPackage>> Generate(
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        logger.Debug("Generating MSIX for {Project} ({Arch})", projectPath, arch);

        var publishRequest = CreatePublishPlan(projectPath, arch, applicationInfo).ToPublishRequest();
        var publishResult = await new DotnetPublisher(Maybe.From(logger)).Publish(publishRequest);
        if (publishResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(publishResult.Error);
        }

        using var publishedProject = publishResult.Value;
        return await Pack(publishedProject, projectPath, arch, applicationInfo, outputPath, logger);
    }

    public PackagePublishPlan CreatePublishPlan(string projectPath, Architecture arch, ApplicationInfo applicationInfo) =>
        PackagePublishPlans.Windows(projectPath, arch, applicationInfo);

    public Task<Result<GeneratedPackage>> GenerateFromPublishedProject(
        IContainer publishedProject,
        ProjectPackagingContext context,
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        return Pack(publishedProject, projectPath, arch, applicationInfo, outputPath, logger);
    }

    private async Task<Result<GeneratedPackage>> Pack(
        IContainer publishedProject,
        string projectPath,
        Architecture arch,
        ApplicationInfo applicationInfo,
        string outputPath,
        ILogger logger)
    {
        var executable = $"{applicationInfo.ExecutableName.Value}.exe";
        if (!publishedProject.Resources.Any(resource => string.Equals(resource.Name, executable, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure<GeneratedPackage>($"The published project has no '{executable}' for the MSIX to start.");
        }

        var certificateResult = config.Signing is null || config.Store
            ? Result.Success(Maybe<MsixCertificate>.None)
            : MsixCertificate.Create(config.Signing).Map(Maybe.From);
        if (certificateResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(certificateResult.Error);
        }

        using var certificate = certificateResult.Value.GetValueOrDefault();
        var signing = certificateResult.Value.Map(value => value.SigningOptions);
        var identityResult = MsixIdentity.Create(config, applicationInfo, certificateResult.Value.Map(value => value.Subject));
        if (identityResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(identityResult.Error);
        }

        var identity = identityResult.Value;
        var fileName = GetFileName(applicationInfo, arch);
        var outputFile = IOPath.Combine(outputPath, fileName);
        LogUse(fileName, identity, applicationInfo, logger);

        var iconResult = await ReadIcon(projectPath, applicationInfo, logger);
        if (iconResult.IsFailure)
        {
            return Result.Failure<GeneratedPackage>(iconResult.Error);
        }

        var result = await new MsixPackager().PackPublishedProject(
            publishedProject,
            outputFile,
            manifest => Configure(manifest, identity, config.Languages, executable, arch, applicationInfo),
            signing,
            iconResult.Value,
            logger);

        return result.Map(() => new GeneratedPackage
        {
            FileName = fileName,
            Type = PackageType.Msix,
            Architecture = arch,
            Content = PackageContent.FromFile(outputFile),
            StoreIdentity = config.Store ? new StoreIdentity(identity.Name, identity.Version) : Maybe<StoreIdentity>.None
        });
    }

    // The package for the Store cannot be installed directly, so its name tells it from the one that can
    private string GetFileName(ApplicationInfo applicationInfo, Architecture arch)
    {
        var fileName = PackageNaming.GetFileName(applicationInfo.DisplayName.Value, applicationInfo.Version.Value, PackageType.Msix, arch);
        return config.Store
            ? $"{IOPath.GetFileNameWithoutExtension(fileName)}-store{IOPath.GetExtension(fileName)}"
            : fileName;
    }

    private static void Configure(
        AppManifestMetadata manifest,
        MsixIdentity identity,
        IReadOnlyCollection<string>? languages,
        string executable,
        Architecture arch,
        ApplicationInfo applicationInfo)
    {
        var displayName = Truncate(applicationInfo.DisplayName.Value, MaxDisplayNameLength);
        var description = applicationInfo.Description?.Value;

        manifest.Name = identity.Name;
        manifest.Publisher = identity.Publisher;
        manifest.PublisherDisplayName = identity.PublisherDisplayName;
        manifest.Version = identity.Version;
        manifest.ProcessorArchitecture = arch.ToRidSuffix();
        manifest.Executable = executable;
        manifest.DisplayName = displayName;
        manifest.AppDisplayName = displayName;
        manifest.AppDescription = Truncate(string.IsNullOrWhiteSpace(description) ? displayName : description, MaxDescriptionLength);
        manifest.ShortName = Truncate(displayName, MaxShortNameLength);
        if (languages is { Count: > 0 })
        {
            manifest.Languages = languages.ToList();
        }
    }

    private void LogUse(string fileName, MsixIdentity identity, ApplicationInfo applicationInfo, ILogger logger)
    {
        logger.Information("{FileName} has the identity {Name} {Version}, published by {Publisher}", fileName, identity.Name, identity.Version, identity.Publisher);

        if (applicationInfo.Version.Value.Contains('-'))
        {
            logger.Warning("MSIX versions have no prerelease label, so {FileName} has the same version, {MsixVersion}, as the final release", fileName, identity.Version);
        }

        if (!config.Store && config.Signing is null)
        {
            logger.Warning("{FileName} is not signed, so it can only be installed from an elevated PowerShell in Windows 11, with Add-AppxPackage -AllowUnsigned. Set 'msix.signing' to distribute it, or 'msix.store' to upload it to the Microsoft Store", fileName);
        }
    }

    private static async Task<Result<Maybe<byte[]>>> ReadIcon(string projectPath, ApplicationInfo applicationInfo, ILogger logger)
    {
        var icon = ResolveIcon(projectPath, applicationInfo);
        if (icon.HasNoValue)
        {
            // DotnetPackaging warns that it uses placeholders
            return Maybe<byte[]>.None;
        }

        logger.Information("Using MSIX icon {IconPath}", icon.Value);
        return await Result.Try(() => File.ReadAllBytesAsync(icon.Value), exception => $"Unable to read the MSIX icon '{icon.Value}': {exception.Message}")
            .Map(Maybe.From);
    }

    private static Maybe<string> ResolveIcon(string projectPath, ApplicationInfo applicationInfo)
    {
        var resolved = Maybe<string>.From(applicationInfo.Icon?.Path!).Where(path => HasExtension(path, ".png") || HasExtension(path, ".ico"));
        if (GodotProjectDetector.IsGodotProject(projectPath))
        {
            return resolved;
        }

        // PNG first, because it is usually larger than the images of an .ico
        return Find(".png").Or(() => Find(".ico")).Or(resolved);

        Maybe<string> Find(string extension) => Maybe<string>.From(new ProjectAssetResolver()
            .ResolveIcon(new FileInfo(projectPath), applicationInfo.Metadata, path => HasExtension(path, extension))?.Path!);
    }

    private static bool HasExtension(string path, string extension) =>
        string.Equals(IOPath.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
