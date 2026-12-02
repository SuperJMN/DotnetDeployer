using DotnetDeployer.Packaging.Godot;

namespace DotnetDeployer.Tests.Packaging.Godot;

public sealed class GodotProjectParserTests
{
    [Fact]
    public void Parses_gdscript_project_without_csproj()
    {
        var projectGodot = """
            config_version=5

            [application]
            config/name="Tanky Reloaded"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.5")
            """;

        var metadata = GodotProjectParser.ParseContent("/repo/Tanky/project.godot", projectGodot);

        Assert.Equal("Tanky Reloaded", metadata.DisplayName);
        Assert.Equal("tanky-reloaded", metadata.ExecutableName);
        Assert.Equal("tanky-reloaded", metadata.AssemblyName);
        Assert.Equal("4.5", metadata.FeatureVersion);
        Assert.False(metadata.UsesDotNet);
        Assert.Null(metadata.SdkVersion);
        Assert.False(metadata.RequiresNet10AndroidWorkarounds);
        Assert.Null(metadata.IconPath);
    }

    [Fact]
    public void Parses_dotnet_project_with_sdk_version_icon_and_net10_flag()
    {
        var projectGodot = """
            config_version=5

            [application]
            config/name="SuppaBattle Arena"
            config/features=PackedStringArray("4.5", "C#", "GL Compatibility")
            config/icon="res://Assets/icon.png"

            [dotnet]
            project/assembly_name="SuppaBattle.Arena.Godot"
            """;

        var csproj = """
            <Project Sdk="Godot.NET.Sdk/4.5.2">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """;

        var metadata = GodotProjectParser.ParseContent(
            "/repo/src/SuppaBattle.Arena.Godot/project.godot",
            projectGodot,
            csproj);

        Assert.Equal("SuppaBattle Arena", metadata.DisplayName);
        Assert.Equal("suppabattle-arena", metadata.ExecutableName);
        Assert.Equal("SuppaBattle.Arena.Godot", metadata.AssemblyName);
        Assert.True(metadata.UsesDotNet);
        Assert.Equal("4.5.2", metadata.SdkVersion);
        Assert.Equal("net10.0", metadata.TargetFramework);
        Assert.True(metadata.RequiresNet10AndroidWorkarounds);
        Assert.Equal(Path.GetFullPath("/repo/src/SuppaBattle.Arena.Godot/Assets/icon.png"), metadata.IconPath);

        var appInfo = metadata.ToApplicationInfo();
        Assert.Equal("SuppaBattle Arena", appInfo.DisplayName.Value);
        Assert.Equal("suppabattle-arena", appInfo.ExecutableName.Value);
        Assert.Equal(metadata.IconPath, appInfo.Icon?.Path);
    }

    [Fact]
    public void Detector_finds_project_godot_and_ignores_build_directories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"godot-detect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "src", "Game"));
        Directory.CreateDirectory(Path.Combine(root, "src", "Game", "android", "build"));
        Directory.CreateDirectory(Path.Combine(root, "build"));

        try
        {
            var realProject = Path.Combine(root, "src", "Game", "project.godot");
            File.WriteAllText(realProject, "config_version=5");
            File.WriteAllText(Path.Combine(root, "src", "Game", "android", "build", "project.godot"), "ignored");
            File.WriteAllText(Path.Combine(root, "build", "project.godot"), "ignored");

            var found = GodotProjectDetector.FindProjects(root);

            Assert.Equal([realProject], found);
            Assert.True(GodotProjectDetector.IsGodotProject(realProject));
            Assert.False(GodotProjectDetector.IsGodotProject(Path.Combine(root, "App.csproj")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EnsureAndroidEtc2Compression_enables_setting_only_when_missing_or_disabled()
    {
        const string withoutEtc2 = "[application]\nconfig/name=\"Tanky\"\n\n[rendering]\n\ntextures/default_filters=false\n";
        var (added, modifiedAdded) = GodotProjectParser.EnsureAndroidEtc2Compression(withoutEtc2);
        Assert.True(modifiedAdded);
        Assert.Contains("textures/vram_compression/import_etc2_astc=true", added);

        var (unchanged, modifiedAgain) = GodotProjectParser.EnsureAndroidEtc2Compression(added);
        Assert.False(modifiedAgain);
        Assert.Equal(added, unchanged);

        const string disabled = "[rendering]\ntextures/vram_compression/import_etc2_astc=false\n";
        var (enabled, modifiedDisabled) = GodotProjectParser.EnsureAndroidEtc2Compression(disabled);
        Assert.True(modifiedDisabled);
        Assert.Contains("textures/vram_compression/import_etc2_astc=true", enabled);
    }
}
