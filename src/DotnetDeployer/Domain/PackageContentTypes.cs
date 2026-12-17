namespace DotnetDeployer.Domain;

/// <summary>
/// Media types of the packages uploaded to releases.
/// </summary>
public static class PackageContentTypes
{
    public static string For(PackageType type) => type switch
    {
        PackageType.AppImage => "application/octet-stream",
        PackageType.Deb => "application/vnd.debian.binary-package",
        PackageType.Rpm => "application/x-rpm",
        PackageType.ExeSfx or PackageType.ExeSetup or PackageType.WindowsSingleFile => "application/vnd.microsoft.portable-executable",
        PackageType.Msix => "application/msix",
        PackageType.WindowsZip => "application/zip",
        PackageType.Dmg => "application/x-apple-diskimage",
        PackageType.Apk => "application/vnd.android.package-archive",
        PackageType.Aab => "application/octet-stream",
        _ => "application/octet-stream"
    };
}
