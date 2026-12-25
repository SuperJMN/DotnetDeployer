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
            // Linux (AppImage generators depend on the format's update information, see GetGenerator)
            [PackageType.Deb] = new DebGenerator(),
            [PackageType.Rpm] = new RpmGenerator(),

            // Windows (MSIX generators depend on the format's identity and signing, see GetGenerator)
            [PackageType.ExeSfx] = new ExeSfxGenerator(),
            [PackageType.ExeSetup] = new ExeSetupGenerator(),
            [PackageType.WindowsZip] = new WindowsZipGenerator(),
            [PackageType.WindowsSingleFile] = new WindowsSingleFileGenerator(),

            // Mac
            [PackageType.Dmg] = new DmgGenerator(),

            // Android (these use ICommand)
            [PackageType.Apk] = new ApkGenerator(cmd),
            [PackageType.Aab] = new AabGenerator(cmd)
        };
    }

    /// <param name="formatConfig">The configured format.</param>
    /// <param name="releaseTarget">The GitHub repository whose releases receive the packages, if known; AppImages point their update information to it.</param>
    /// <returns>The generator for the format, or why the format cannot be generated as configured.</returns>
    public virtual Result<IPackageGenerator> GetGenerator(PackageFormatConfig formatConfig, Maybe<GitHubReleaseTarget> releaseTarget)
    {
        var type = formatConfig.GetPackageType();

        if (formatConfig.Signing is not null)
        {
            return type switch
            {
                PackageType.Apk => new ApkGenerator(cmd, formatConfig.Signing),
                PackageType.Aab => new AabGenerator(cmd, formatConfig.Signing),
                _ => Result.Failure<IPackageGenerator>($"Signing configuration is only supported for Android package types (Apk, Aab), not '{type}'.{(type == PackageType.Msix ? " Sign MSIX packages with 'msix.signing'." : "")}")
            };
        }

        if (formatConfig.Msix is not null && type != PackageType.Msix)
        {
            return Result.Failure<IPackageGenerator>($"'msix' is only supported by the msix format, not by '{type}'.");
        }

        if (type == PackageType.Msix)
        {
            return new MsixGenerator(formatConfig.Msix);
        }

        if (type == PackageType.AppImage)
        {
            return formatConfig.GetAppImageUpdatePolicy(releaseTarget)
                .Map(IPackageGenerator (policy) => new AppImageGenerator(policy, publisher: null, appImagePackager));
        }

        return generators.TryGetValue(type, out var generator)
            ? Result.Success(generator)
            : Result.Failure<IPackageGenerator>($"No generator registered for package type: {type}");
    }
}
