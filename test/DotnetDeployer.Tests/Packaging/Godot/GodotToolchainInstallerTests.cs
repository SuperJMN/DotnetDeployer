using System.Runtime.InteropServices;
using DotnetDeployer.Configuration;
using DotnetDeployer.Packaging.Godot;
using RuntimeArch = System.Runtime.InteropServices.Architecture;

namespace DotnetDeployer.Tests.Packaging.Godot;

public sealed class GodotToolchainInstallerTests
{
    [Fact]
    public void Version_resolution_prefers_config_over_csproj_sdk_and_fails_when_only_minor_exists()
    {
        var dotnetMetadata = GodotProjectParser.ParseContent(
            "/repo/project.godot",
            "[application]\nconfig/name=\"Game\"\nconfig/features=PackedStringArray(\"4.5\", \"C#\")",
            "<Project Sdk=\"Godot.NET.Sdk/4.5.2\" />");

        var fromSdk = GodotToolchainInstaller.ResolveVersion(dotnetMetadata, config: null);
        Assert.True(fromSdk.IsSuccess);
        Assert.Equal("4.5.2", fromSdk.Value);

        var fromOverride = GodotToolchainInstaller.ResolveVersion(dotnetMetadata, new GodotConfig { Version = "4.5.3" });
        Assert.True(fromOverride.IsSuccess);
        Assert.Equal("4.5.3", fromOverride.Value);

        var gdscriptMetadata = GodotProjectParser.ParseContent(
            "/repo/project.godot",
            "[application]\nconfig/name=\"Tanky\"\nconfig/features=PackedStringArray(\"4.5\")");

        var missingExact = GodotToolchainInstaller.ResolveVersion(gdscriptMetadata, config: null);
        Assert.True(missingExact.IsFailure);
        Assert.Contains("godot.version", missingExact.Error);
    }

    [Fact]
    public void Builds_official_download_specs_for_linux_standard_and_mono()
    {
        var monoX64 = GodotToolchainInstaller.BuildDownloadSpec("4.5.2", "stable", isDotNet: true, OSPlatform.Linux, RuntimeArch.X64);
        Assert.True(monoX64.IsSuccess);
        Assert.Equal("https://github.com/godotengine/godot/releases/download/4.5.2-stable/Godot_v4.5.2-stable_mono_linux_x86_64.zip", monoX64.Value.BinaryUrl);
        Assert.Equal("https://github.com/godotengine/godot/releases/download/4.5.2-stable/Godot_v4.5.2-stable_mono_export_templates.tpz", monoX64.Value.TemplatesUrl);
        Assert.Equal("4.5.2.stable.mono", monoX64.Value.TemplatesSubdirectoryName);
        Assert.Equal("godot-4.5.2-mono", monoX64.Value.InstallSubdirectoryName);

        var standardArm64 = GodotToolchainInstaller.BuildDownloadSpec("4.5.2", "stable", isDotNet: false, OSPlatform.Linux, RuntimeArch.Arm64);
        Assert.True(standardArm64.IsSuccess);
        Assert.Equal("https://github.com/godotengine/godot/releases/download/4.5.2-stable/Godot_v4.5.2-stable_linux.arm64.zip", standardArm64.Value.BinaryUrl);
        Assert.Equal("https://github.com/godotengine/godot/releases/download/4.5.2-stable/Godot_v4.5.2-stable_export_templates.tpz", standardArm64.Value.TemplatesUrl);
        Assert.Equal("4.5.2.stable", standardArm64.Value.TemplatesSubdirectoryName);
    }
}
