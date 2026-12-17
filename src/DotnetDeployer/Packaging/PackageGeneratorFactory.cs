using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Android;
using DotnetDeployer.Packaging.Linux;
using DotnetDeployer.Packaging.Mac;
using DotnetDeployer.Packaging.Windows;
using Serilog;
using Zafiro.Commands;
using ICommand = Zafiro.Commands.ICommand;

namespace DotnetDeployer.Packaging;

/// <summary>
/// Factory for creating package generators.
/// </summary>
public class PackageGeneratorFactory
{
    private readonly Dictionary<PackageType, IPackageGenerator> generators;
    private readonly ICommand cmd;
    private readonly IAppImagePublishedProjectPackager? appImagePackager;

    public PackageGeneratorFactory(ICommand? command = null) : this(command, null)
    {
    }

    internal PackageGeneratorFactory(ICommand? command, IAppImagePublishedProjectPackager? appImagePackager)
    {
        cmd = command ?? new Command(Maybe<ILogger>.None);
        this.appImagePackager = appImagePackager;

        generators = new Dictionary<PackageType, IPackageGenerator>
        {
            // Linux
            [PackageType.AppImage] = new AppImageGenerator(),
            [PackageType.Deb] = new DebGenerator(),
            [PackageType.Rpm] = new RpmGenerator(),

            // Windows
            [PackageType.ExeSfx] = new ExeSfxGenerator(),
            [PackageType.ExeSetup] = new ExeSetupGenerator(),
            [PackageType.Msix] = new MsixGenerator(),
            [PackageType.WindowsZip] = new WindowsZipGenerator(),
            [PackageType.WindowsSingleFile] = new WindowsSingleFileGenerator(),

            // Mac
            [PackageType.Dmg] = new DmgGenerator(),

            // Android (these use ICommand)
            [PackageType.Apk] = new ApkGenerator(cmd),
            [PackageType.Aab] = new AabGenerator(cmd)
        };
    }

    public virtual IPackageGenerator GetGenerator(PackageType type)
    {
        if (!generators.TryGetValue(type, out var generator))
        {
            throw new ArgumentException($"No generator registered for package type: {type}");
        }

        return generator;
    }

    /// <param name="formatConfig">The configured format.</param>
    /// <param name="releaseTarget">The GitHub repository whose releases receive the packages, if known; AppImages point their update information to it.</param>
    public virtual IPackageGenerator GetGenerator(PackageFormatConfig formatConfig, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        var type = formatConfig.GetPackageType();

        if (formatConfig.Signing is not null)
        {
            return type switch
            {
                PackageType.Apk => new ApkGenerator(cmd, formatConfig.Signing),
                PackageType.Aab => new AabGenerator(cmd, formatConfig.Signing),
                _ => throw new ArgumentException($"Signing configuration is only supported for Android package types (Apk, Aab), not '{type}'.")
            };
        }

        if (type == PackageType.AppImage)
        {
            var updatePolicy = formatConfig.GetAppImageUpdatePolicy(releaseTarget);
            if (updatePolicy.IsFailure)
            {
                throw new ArgumentException(updatePolicy.Error);
            }

            return new AppImageGenerator(updatePolicy.Value, publisher: null, appImagePackager);
        }

        return GetGenerator(type);
    }

    public IEnumerable<PackageType> SupportedTypes => generators.Keys;
}
