using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Godot;

namespace DotnetDeployer.Tests.Packaging.Godot;

public sealed class GodotExportPresetsTests
{
    private const string ExistingPresets = """
        [preset.0]

        name="Android"
        platform="Android"
        runnable=true
        include_filter="*.suppapack"
        export_path="build/suppabattle-arena.apk"

        [preset.0.options]

        gradle_build/use_gradle_build=true
        architectures/armeabi-v7a=true
        architectures/arm64-v8a=true
        package/unique_name="com.superjmn.suppabattle.arena"
        package/name="SuppaBattle Arena"
        package/show_in_android_tv=true
        screen/immersive_mode=true
        keystore/release="/secret/local.keystore"
        keystore/release_password="leaked"

        [preset.1]

        name="Linux"
        platform="Linux"
        runnable=true
        include_filter="*.suppapack"
        export_path="build/linux/suppabattle-arena.x86_64"

        [preset.1.options]

        binary_format/embed_pck=false
        binary_format/architecture="x86_64"
        """;

    [Fact]
    public void Android_preset_preserves_custom_options_updates_version_and_strips_keystore_secrets()
    {
        var prepared = GodotExportPresets.Prepare(
            ExistingPresets,
            new GodotExportTarget(
                Platform: GodotExportPlatform.Android,
                Architecture: Architecture.X64,
                PackageType: PackageType.Aab,
                DisplayName: "SuppaBattle Arena",
                Version: "2.3.4",
                ExportOutputRelativePath: "/tmp/out.aab",
                AndroidPackageName: null,
                RequiresGradleBuild: true,
                EmbedPck: false,
                HostIsWindows: false));

        Assert.True(prepared.UsesGradleBuild);
        Assert.True(prepared.ShowInAndroidTv);
        Assert.Equal("com.superjmn.suppabattle.arena", prepared.AndroidPackageName);
        Assert.Contains("include_filter=\"*.suppapack\"", prepared.PresetsFileContent);
        Assert.Contains("screen/immersive_mode=true", prepared.PresetsFileContent);
        Assert.Contains("gradle_build/export_format=1", prepared.PresetsFileContent);
        Assert.Contains("version/name=\"2.3.4\"", prepared.PresetsFileContent);
        Assert.Contains("version/code=20304", prepared.PresetsFileContent);
        Assert.DoesNotContain("keystore/release", prepared.PresetsFileContent);
        Assert.DoesNotContain("leaked", prepared.PresetsFileContent);
    }

    [Fact]
    public void Linux_preset_overrides_target_architecture_while_preserving_include_filter()
    {
        var prepared = GodotExportPresets.Prepare(
            ExistingPresets,
            new GodotExportTarget(
                Platform: GodotExportPlatform.Linux,
                Architecture: Architecture.Arm64,
                PackageType: PackageType.AppImage,
                DisplayName: "SuppaBattle Arena",
                Version: "1.0.0",
                ExportOutputRelativePath: "/tmp/suppabattle-arena",
                AndroidPackageName: null,
                RequiresGradleBuild: false,
                EmbedPck: false,
                HostIsWindows: false));

        Assert.Contains("include_filter=\"*.suppapack\"", prepared.PresetsFileContent);
        Assert.Contains("binary_format/architecture=\"arm64\"", prepared.PresetsFileContent);
        Assert.Contains("binary_format/embed_pck=false", prepared.PresetsFileContent);
    }

    [Fact]
    public void Synthesizes_windows_and_android_presets_when_no_export_presets_file_exists()
    {
        var windows = GodotExportPresets.Prepare(
            existingContent: null,
            new GodotExportTarget(
                Platform: GodotExportPlatform.Windows,
                Architecture: Architecture.X64,
                PackageType: PackageType.WindowsZip,
                DisplayName: "Tanky Reloaded",
                Version: "0.4.1",
                ExportOutputRelativePath: "/tmp/tanky-reloaded.exe",
                AndroidPackageName: null,
                RequiresGradleBuild: false,
                EmbedPck: false,
                HostIsWindows: false));

        Assert.Contains("platform=\"Windows Desktop\"", windows.PresetsFileContent);
        Assert.Contains("application/modify_resources=false", windows.PresetsFileContent);
        Assert.Contains("application/file_version=\"0.4.1.0\"", windows.PresetsFileContent);

        var android = GodotExportPresets.Prepare(
            existingContent: null,
            new GodotExportTarget(
                Platform: GodotExportPlatform.Android,
                Architecture: Architecture.X64,
                PackageType: PackageType.Apk,
                DisplayName: "Tanky Reloaded",
                Version: "0.4.1",
                ExportOutputRelativePath: "/tmp/tanky.apk",
                AndroidPackageName: "com.superjmn.tanky",
                RequiresGradleBuild: false,
                EmbedPck: false,
                HostIsWindows: false));

        Assert.False(android.UsesGradleBuild);
        Assert.Equal("com.superjmn.tanky", android.AndroidPackageName);
        Assert.Contains("architectures/armeabi-v7a=true", android.PresetsFileContent);
        Assert.Contains("architectures/arm64-v8a=true", android.PresetsFileContent);
        Assert.Contains("package/unique_name=\"com.superjmn.tanky\"", android.PresetsFileContent);
        Assert.Contains("gradle_build/export_format=0", android.PresetsFileContent);
    }
}
