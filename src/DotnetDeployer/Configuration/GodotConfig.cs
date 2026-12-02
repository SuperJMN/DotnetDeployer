using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// Godot toolchain configuration for exporting Godot projects.
/// </summary>
public class GodotConfig
{
    /// <summary>
    /// Exact Godot version to use (e.g. "4.5.2"). Optional when inferable from
    /// a sibling <c>.csproj</c> referencing <c>Godot.NET.Sdk/&lt;version&gt;</c>.
    /// </summary>
    [YamlMember(Alias = "version")]
    public string? Version { get; set; }

    /// <summary>
    /// Whether to use the .NET/Mono edition of Godot. Optional; auto-detected from
    /// <c>project.godot</c> (<c>"C#"</c> feature) or a sibling <c>.csproj</c>.
    /// </summary>
    [YamlMember(Alias = "dotnet")]
    public bool? DotNet { get; set; }

    /// <summary>
    /// Optional explicit path to the Godot executable. Also honors the <c>GODOT</c>
    /// environment variable.
    /// </summary>
    [YamlMember(Alias = "binary")]
    public string? Binary { get; set; }

    /// <summary>
    /// Optional explicit path to the Godot export templates directory. Also honors
    /// the <c>GODOT_TEMPLATES</c> environment variable.
    /// </summary>
    [YamlMember(Alias = "templatesDir")]
    public string? TemplatesDir { get; set; }
}
