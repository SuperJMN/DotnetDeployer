using System.Text;
using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;
using DotnetProjectKit;

namespace DotnetDeployer.Packaging.Godot;

/// <summary>
/// Metadata parsed from a Godot <c>project.godot</c> file and any sibling <c>.csproj</c>.
/// </summary>
public sealed record GodotProjectMetadata(
    string ProjectFilePath,
    string ProjectDirectory,
    string DisplayName,
    string ExecutableName,
    string AssemblyName,
    string Version,
    string? Description,
    string? IconPath,
    bool UsesDotNet,
    string? FeatureVersion,
    string? SdkVersion,
    string? TargetFramework)
{
    public int? TargetFrameworkMajor
    {
        get
        {
            if (string.IsNullOrWhiteSpace(TargetFramework))
            {
                return null;
            }

            var match = Regex.Match(TargetFramework, @"^net(\d+)", RegexOptions.IgnoreCase);
            return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : null;
        }
    }

    /// <summary>
    /// Godot 4.5's prebuilt Android APK template only targets up to net9.0; net10.0+
    /// projects require the Gradle build template and <c>UseMonoRuntime=true</c> for 32-bit ARM.
    /// </summary>
    public bool RequiresNet10AndroidWorkarounds => UsesDotNet && (TargetFrameworkMajor ?? 0) >= 10;

    public ApplicationInfo ToApplicationInfo()
    {
        var values = new Dictionary<string, string>
        {
            ["AssemblyName"] = AssemblyName,
            ["Product"] = DisplayName,
            ["Version"] = Version
        };

        if (!string.IsNullOrWhiteSpace(Description))
        {
            values["Description"] = Description;
        }

        return new ApplicationInfo
        {
            ProjectPath = ProjectFilePath,
            Metadata = ProjectMetadata.FromValues(values),
            AssemblyName = new ResolvedValue<string>(AssemblyName, ApplicationInfoSource.Convention),
            ExecutableName = new ResolvedValue<string>(ExecutableName, ApplicationInfoSource.Convention),
            DisplayName = new ResolvedValue<string>(DisplayName, ApplicationInfoSource.Convention),
            PackageName = new ResolvedValue<string>(ExecutableName, ApplicationInfoSource.Convention),
            Version = new ResolvedValue<string>(Version, ApplicationInfoSource.Convention),
            StartupWmClass = new ResolvedValue<string>(DisplayName, ApplicationInfoSource.Convention),
            Description = string.IsNullOrWhiteSpace(Description)
                ? null
                : new ResolvedValue<string>(Description, ApplicationInfoSource.Convention),
            Icon = string.IsNullOrWhiteSpace(IconPath)
                ? null
                : new ResolvedProjectAsset(IconPath, ApplicationInfoSource.Convention)
        };
    }
}

/// <summary>
/// Parses <c>project.godot</c> and sibling <c>.csproj</c> metadata.
/// </summary>
public static class GodotProjectParser
{
    private static readonly Regex SdkVersionRegex = new(
        @"Sdk\s*=\s*""Godot\.NET\.Sdk/([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TargetFrameworkRegex = new(
        @"<TargetFramework[^>]*>\s*([^<\s]+)\s*</TargetFramework>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex QuotedStringRegex = new(
        @"""((?:[^""\\]|\\.)*)""",
        RegexOptions.Compiled);

    public static Result<GodotProjectMetadata> Parse(string projectGodotPath)
    {
        var fullPath = Path.GetFullPath(projectGodotPath);
        if (!File.Exists(fullPath))
        {
            return Result.Failure<GodotProjectMetadata>($"Godot project file not found: {fullPath}");
        }

        var projectDir = Path.GetDirectoryName(fullPath)!;
        var content = File.ReadAllText(fullPath);

        string? csprojContent = null;
        var csprojFiles = Directory.GetFiles(projectDir, "*.csproj");
        if (csprojFiles.Length > 0)
        {
            Array.Sort(csprojFiles, StringComparer.Ordinal);
            csprojContent = File.ReadAllText(csprojFiles[0]);
        }

        var metadata = ParseContent(fullPath, content, csprojContent);
        if (metadata.IconPath is not null && !File.Exists(metadata.IconPath))
        {
            metadata = metadata with { IconPath = null };
        }

        return Result.Success(metadata);
    }

    public static GodotProjectMetadata ParseContent(
        string projectGodotPath,
        string content,
        string? csprojContent = null)
    {
        var fullPath = Path.GetFullPath(projectGodotPath);
        var projectDir = Path.GetDirectoryName(fullPath) ?? ".";
        var folderName = Path.GetFileName(projectDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = "godot-game";
        }

        string? currentSection = null;
        string? appName = null;
        string? appVersion = null;
        string? appDescription = null;
        string? appIcon = null;
        string? assemblyName = null;
        var features = new List<string>();

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            var eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            var key = line[..eqIndex].Trim();
            var value = line[(eqIndex + 1)..].Trim();

            if (string.Equals(currentSection, "application", StringComparison.Ordinal))
            {
                switch (key)
                {
                    case "config/name":
                        appName = Unquote(value);
                        break;
                    case "config/version":
                        appVersion = Unquote(value);
                        break;
                    case "config/description":
                        appDescription = Unquote(value);
                        break;
                    case "config/icon":
                        appIcon = Unquote(value);
                        break;
                    case "config/features":
                        features.AddRange(ParsePackedStringArray(value));
                        break;
                }
            }
            else if (string.Equals(currentSection, "dotnet", StringComparison.Ordinal))
            {
                if (key == "project/assembly_name")
                {
                    assemblyName = Unquote(value);
                }
            }
        }

        string? sdkVersion = null;
        string? targetFramework = null;
        var hasGodotNetSdk = false;

        if (!string.IsNullOrWhiteSpace(csprojContent))
        {
            var sdkMatch = SdkVersionRegex.Match(csprojContent);
            if (sdkMatch.Success)
            {
                sdkVersion = sdkMatch.Groups[1].Value.Trim();
                hasGodotNetSdk = true;
            }

            var tfmMatch = TargetFrameworkRegex.Match(csprojContent);
            if (tfmMatch.Success)
            {
                targetFramework = tfmMatch.Groups[1].Value.Trim();
            }
        }

        var usesDotNet = hasGodotNetSdk
                         || features.Any(f => string.Equals(f, "C#", StringComparison.OrdinalIgnoreCase))
                         || !string.IsNullOrWhiteSpace(assemblyName);

        var featureVersion = features.FirstOrDefault(f => Regex.IsMatch(f, @"^\d+\.\d+(?:\.\d+)?$"));

        var displayName = !string.IsNullOrWhiteSpace(appName) ? appName : folderName;
        var executableName = ToExecutableSlug(displayName);
        var resolvedAssemblyName = !string.IsNullOrWhiteSpace(assemblyName) ? assemblyName : executableName;
        var resolvedVersion = !string.IsNullOrWhiteSpace(appVersion) ? appVersion : "1.0.0";
        var resolvedIconPath = ResolveResPath(appIcon, projectDir);

        return new GodotProjectMetadata(
            ProjectFilePath: fullPath,
            ProjectDirectory: projectDir,
            DisplayName: displayName,
            ExecutableName: executableName,
            AssemblyName: resolvedAssemblyName,
            Version: resolvedVersion,
            Description: string.IsNullOrWhiteSpace(appDescription) ? null : appDescription,
            IconPath: resolvedIconPath,
            UsesDotNet: usesDotNet,
            FeatureVersion: featureVersion,
            SdkVersion: sdkVersion,
            TargetFramework: targetFramework);
    }

    public static string ToExecutableSlug(string name)
    {
        var sb = new StringBuilder(name.Length);
        var lastWasDash = false;

        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        var result = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(result) ? "godot-game" : result;
    }

    public static string ToAndroidPackageSegment(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        var result = sb.ToString();
        if (string.IsNullOrEmpty(result) || char.IsDigit(result[0]))
        {
            result = "app" + result;
        }

        return result;
    }

    /// <summary>
    /// Godot 4 requires <c>textures/vram_compression/import_etc2_astc=true</c> under
    /// <c>[rendering]</c> for Android export. Returns the updated <c>project.godot</c>
    /// content when missing or disabled, or the original content unchanged when already enabled.
    /// </summary>
    public static (string Content, bool Modified) EnsureAndroidEtc2Compression(string projectGodotContent)
    {
        var existingMatch = Regex.Match(
            projectGodotContent,
            @"^textures/vram_compression/import_etc2_astc\s*=\s*(true|false)\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        if (existingMatch.Success)
        {
            if (string.Equals(existingMatch.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return (projectGodotContent, false);
            }

            var replaced = Regex.Replace(
                projectGodotContent,
                @"^textures/vram_compression/import_etc2_astc\s*=\s*false\s*$",
                "textures/vram_compression/import_etc2_astc=true",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return (replaced, true);
        }

        var renderingHeader = Regex.Match(projectGodotContent, @"^\[rendering\]\s*$", RegexOptions.Multiline);
        if (renderingHeader.Success)
        {
            var insertPos = renderingHeader.Index + renderingHeader.Length;
            var updated = projectGodotContent.Insert(insertPos, "\n\ntextures/vram_compression/import_etc2_astc=true");
            return (updated, true);
        }

        var separator = projectGodotContent.EndsWith('\n') ? "\n" : "\n\n";
        return (projectGodotContent + separator + "[rendering]\n\ntextures/vram_compression/import_etc2_astc=true\n", true);
    }

    private static string? ResolveResPath(string? resPath, string projectDir)
    {
        if (string.IsNullOrWhiteSpace(resPath))
        {
            return null;
        }

        if (resPath.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
        {
            var relative = resPath["res://".Length..].TrimStart('/');
            if (string.IsNullOrWhiteSpace(relative))
            {
                return null;
            }

            return Path.GetFullPath(Path.Combine(projectDir, relative.Replace('/', Path.DirectorySeparatorChar)));
        }

        return null;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return value;
    }

    private static IEnumerable<string> ParsePackedStringArray(string value)
    {
        foreach (Match match in QuotedStringRegex.Matches(value))
        {
            yield return match.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }
    }
}
