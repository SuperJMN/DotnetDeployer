using CSharpFunctionalExtensions;
using YamlDotNet.Serialization;
using DotnetDeployer.Domain;

namespace DotnetDeployer.Configuration;

/// <summary>
/// Package format configuration.
/// </summary>
public class PackageFormatConfig
{
    [YamlMember(Alias = "type")]
    public string Type { get; set; } = "";

    [YamlMember(Alias = "arch")]
    public List<string>? Arch { get; set; }

    [YamlMember(Alias = "signing")]
    public AndroidSigningConfig? Signing { get; set; }

    [YamlMember(Alias = "msix")]
    public MsixConfig? Msix { get; set; }

    /// <summary>
    /// AppImage update information: unset for the automatic one when the GitHub owner and repo are known,
    /// <c>false</c> to embed none, or a full update information string, where <c>{arch}</c> stands for the
    /// architecture (required with several architectures).
    /// </summary>
    [YamlMember(Alias = "updateInformation")]
    public string? UpdateInformation { get; set; }

    public PackageType GetPackageType()
    {
        return Type.ToLowerInvariant() switch
        {
            "appimage" => PackageType.AppImage,
            "deb" => PackageType.Deb,
            "rpm" => PackageType.Rpm,
            "exe-sfx" or "exesfx" or "sfx" => PackageType.ExeSfx,
            "exe-setup" or "exesetup" or "setup" => PackageType.ExeSetup,
            "msix" => PackageType.Msix,
            "windows-zip" => PackageType.WindowsZip,
            "windows-single-file" => PackageType.WindowsSingleFile,
            "dmg" => PackageType.Dmg,
            "apk" => PackageType.Apk,
            "aab" => PackageType.Aab,
            _ => throw new ArgumentException($"Unknown package type: {Type}")
        };
    }

    /// <summary>
    /// Reads <see cref="UpdateInformation"/> into the policy that decides what each AppImage of this format embeds.
    /// </summary>
    public Result<AppImageUpdatePolicy> GetAppImageUpdatePolicy(Maybe<GitHubReleaseTarget> releaseTarget)
    {
        if (UpdateInformation is null)
        {
            return AppImageUpdatePolicy.Automatic(releaseTarget);
        }

        var setting = UpdateInformation.Trim();
        return Result.Try(GetPackageType, exception => exception.Message)
            .Ensure(type => type == PackageType.AppImage,
                $"'updateInformation' is only supported by the appimage format, not by '{Type}'.")
            .Bind(_ => ReadUpdateInformation(setting));
    }

    private Result<AppImageUpdatePolicy> ReadUpdateInformation(string setting)
    {
        if (string.Equals(setting, "false", StringComparison.OrdinalIgnoreCase))
        {
            return AppImageUpdatePolicy.Disabled;
        }

        var architectures = Result.Try(() => GetArchitectures().Distinct().ToList(), exception => exception.Message);
        if (architectures.IsFailure)
        {
            return Result.Failure<AppImageUpdatePolicy>(architectures.Error);
        }

        if (architectures.Value.Count > 1 && !setting.Contains(AppImageUpdatePolicy.ArchPlaceholder, StringComparison.Ordinal))
        {
            return Result.Failure<AppImageUpdatePolicy>(
                $"'updateInformation' of the appimage format must contain '{AppImageUpdatePolicy.ArchPlaceholder}' because the format builds several architectures ({string.Join(", ", Arch ?? [])}); otherwise every AppImage would point to the same file.");
        }

        return architectures.Value
            .Select(arch => AppImageUpdatePolicy.Fill(setting, arch))
            .Combine("; ")
            .Map(_ => AppImageUpdatePolicy.Custom(setting))
            .MapError(error => $"'updateInformation' of the appimage format must be false or a full update information string such as 'gh-releases-zsync|owner|repo|latest|Name-*-{AppImageUpdatePolicy.ArchPlaceholder}.AppImage.zsync': {error}");
    }

    public IEnumerable<Architecture> GetArchitectures()
    {
        if (Arch == null || Arch.Count == 0)
        {
            // Default architectures based on package type
            var packageType = GetPackageType();
            return packageType switch
            {
                PackageType.Apk or PackageType.Aab => [Architecture.X64], // Android uses universal
                _ => [Architecture.X64]
            };
        }

        return Arch.Select(a => a.ToLowerInvariant() switch
        {
            "x64" or "amd64" => Architecture.X64,
            "x86" or "i386" or "i686" => Architecture.X86,
            "arm64" or "aarch64" => Architecture.Arm64,
            "arm" or "armhf" => Architecture.Arm64, // Fallback to arm64
            _ => throw new ArgumentException($"Unknown architecture: {a}")
        });
    }
}
