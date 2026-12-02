using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// Packages configuration for a specific project.
/// </summary>
public class ProjectPackagesConfig
{
    [YamlMember(Alias = "project")]
    public string Project { get; set; } = "";

    [YamlMember(Alias = "formats")]
    public List<PackageFormatConfig> Formats { get; set; } = new();

    /// <summary>
    /// Optional shell commands run from the repository root (the directory containing
    /// <c>deployer.yaml</c>) before exporting the project (e.g. packing game assets).
    /// </summary>
    [YamlMember(Alias = "beforeExport")]
    public List<string>? BeforeExport { get; set; }

    /// <summary>
    /// Optional Android package identifier (e.g. <c>com.example.myapp</c>) used when
    /// exporting a Godot project to Android without a <c>package/unique_name</c> preset.
    /// </summary>
    [YamlMember(Alias = "androidPackageName")]
    public string? AndroidPackageName { get; set; }
}
