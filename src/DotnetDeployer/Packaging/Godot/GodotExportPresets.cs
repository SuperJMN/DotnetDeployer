using System.Text;
using System.Text.RegularExpressions;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging.Android;

namespace DotnetDeployer.Packaging.Godot;

public enum GodotExportPlatform
{
    Linux,
    Windows,
    Android
}

public sealed record GodotExportTarget(
    GodotExportPlatform Platform,
    Architecture Architecture,
    PackageType PackageType,
    string DisplayName,
    string Version,
    string ExportOutputRelativePath,
    string? AndroidPackageName,
    bool RequiresGradleBuild,
    bool EmbedPck,
    bool HostIsWindows);

public sealed record GodotPreparedPreset(
    string PresetName,
    string PresetsFileContent,
    bool UsesGradleBuild,
    bool ShowInAndroidTv,
    string? AndroidPackageName);

/// <summary>
/// Parses, merges and synthesizes Godot <c>export_presets.cfg</c> files without
/// mutating user presets or storing secrets on disk.
/// </summary>
public static class GodotExportPresets
{
    public const string ManagedPresetName = "DotnetDeployer";

    private static readonly Regex PresetSectionRegex = new(@"^preset\.(\d+)$", RegexOptions.Compiled);
    private static readonly Regex PresetOptionsSectionRegex = new(@"^preset\.(\d+)\.options$", RegexOptions.Compiled);

    public static GodotPreparedPreset Prepare(string? existingContent, GodotExportTarget target)
    {
        var parsedPresets = Parse(existingContent);
        var basePreset = parsedPresets.FirstOrDefault(p => MatchesPlatform(p.Platform, target.Platform));

        var header = basePreset is not null
            ? new Dictionary<string, string>(basePreset.Header, StringComparer.Ordinal)
            : CreateDefaultHeader(target.Platform);

        var options = basePreset is not null
            ? new Dictionary<string, string>(basePreset.Options, StringComparer.Ordinal)
            : CreateDefaultOptions(target.Platform);

        header["name"] = Quote(ManagedPresetName);
        header["platform"] = Quote(GetGodotPlatformName(target.Platform));
        header["runnable"] = "true";
        header.TryAdd("dedicated_server", "false");
        header.TryAdd("custom_features", Quote(""));
        header.TryAdd("export_filter", Quote("all_resources"));
        header.TryAdd("include_filter", Quote(""));
        header.TryAdd("exclude_filter", Quote(""));
        header["export_path"] = Quote(target.ExportOutputRelativePath.Replace('\\', '/'));

        var usesGradleBuild = false;
        var showInAndroidTv = false;
        string? androidPackageName = null;

        switch (target.Platform)
        {
            case GodotExportPlatform.Linux:
                options["binary_format/architecture"] = Quote(ToGodotDesktopArch(target.Architecture));
                options["binary_format/embed_pck"] = target.EmbedPck ? "true" : "false";
                break;

            case GodotExportPlatform.Windows:
                options["binary_format/architecture"] = Quote(ToGodotDesktopArch(target.Architecture));
                options["binary_format/embed_pck"] = target.EmbedPck ? "true" : "false";
                if (!target.HostIsWindows && !options.ContainsKey("application/modify_resources"))
                {
                    options["application/modify_resources"] = "false";
                }
                if (!string.IsNullOrWhiteSpace(target.Version))
                {
                    var winVersion = NormalizeWindowsVersion(target.Version);
                    options["application/file_version"] = Quote(winVersion);
                    options["application/product_version"] = Quote(winVersion);
                }
                break;

            case GodotExportPlatform.Android:
                var existingGradle = IsTrue(options.GetValueOrDefault("gradle_build/use_gradle_build"));
                usesGradleBuild = existingGradle
                                  || target.RequiresGradleBuild
                                  || target.PackageType == PackageType.Aab;
                options["gradle_build/use_gradle_build"] = usesGradleBuild ? "true" : "false";
                options["gradle_build/export_format"] = target.PackageType == PackageType.Aab ? "1" : "0";

                // Default to arm64-v8a + armeabi-v7a when no ABI is configured so the APK installs
                // on both phones/tablets and 32-bit Android TVs.
                var hasAnyArch = options.Keys.Any(k => k.StartsWith("architectures/", StringComparison.Ordinal));
                if (!hasAnyArch)
                {
                    options["architectures/armeabi-v7a"] = "true";
                    options["architectures/arm64-v8a"] = "true";
                    options["architectures/x86"] = "false";
                    options["architectures/x86_64"] = "false";
                }

                var existingPackageName = UnquoteOrNull(options.GetValueOrDefault("package/unique_name"));
                androidPackageName = !string.IsNullOrWhiteSpace(target.AndroidPackageName)
                    ? target.AndroidPackageName
                    : !string.IsNullOrWhiteSpace(existingPackageName)
                        ? existingPackageName
                        : $"com.godot.{GodotProjectParser.ToAndroidPackageSegment(target.DisplayName)}";
                options["package/unique_name"] = Quote(androidPackageName);

                if (!options.ContainsKey("package/name"))
                {
                    options["package/name"] = Quote(target.DisplayName);
                }

                options["package/signed"] = "true";

                var versionCode = Math.Max(1, AndroidVersionHelper.ToVersionCode(target.Version));
                options["version/code"] = versionCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
                options["version/name"] = Quote(target.Version);

                // Never carry hardcoded keystore paths/passwords from an existing preset;
                // signing is injected via GODOT_ANDROID_KEYSTORE_* environment variables.
                options.Remove("keystore/release");
                options.Remove("keystore/release_user");
                options.Remove("keystore/release_password");

                showInAndroidTv = IsTrue(options.GetValueOrDefault("package/show_in_android_tv"));
                break;
        }

        var content = SerializeSinglePreset(header, options);
        return new GodotPreparedPreset(
            PresetName: ManagedPresetName,
            PresetsFileContent: content,
            UsesGradleBuild: usesGradleBuild,
            ShowInAndroidTv: showInAndroidTv,
            AndroidPackageName: androidPackageName);
    }

    public static bool HasAndroidPreset(string? existingContent)
    {
        return Parse(existingContent).Any(p => MatchesPlatform(p.Platform, GodotExportPlatform.Android));
    }

    public static string ToGodotDesktopArch(Architecture arch) => arch switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86_32",
        _ => "x86_64"
    };

    private static string GetGodotPlatformName(GodotExportPlatform platform) => platform switch
    {
        GodotExportPlatform.Linux => "Linux",
        GodotExportPlatform.Windows => "Windows Desktop",
        GodotExportPlatform.Android => "Android",
        _ => throw new ArgumentOutOfRangeException(nameof(platform))
    };

    private static bool MatchesPlatform(string? rawPlatform, GodotExportPlatform target)
    {
        if (string.IsNullOrWhiteSpace(rawPlatform))
        {
            return false;
        }

        return target switch
        {
            GodotExportPlatform.Linux =>
                string.Equals(rawPlatform, "Linux", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawPlatform, "Linux/X11", StringComparison.OrdinalIgnoreCase),
            GodotExportPlatform.Windows =>
                string.Equals(rawPlatform, "Windows Desktop", StringComparison.OrdinalIgnoreCase),
            GodotExportPlatform.Android =>
                string.Equals(rawPlatform, "Android", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static Dictionary<string, string> CreateDefaultHeader(GodotExportPlatform platform) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = Quote(ManagedPresetName),
            ["platform"] = Quote(GetGodotPlatformName(platform)),
            ["runnable"] = "true",
            ["dedicated_server"] = "false",
            ["custom_features"] = Quote(""),
            ["export_filter"] = Quote("all_resources"),
            ["include_filter"] = Quote(""),
            ["exclude_filter"] = Quote("")
        };

    private static Dictionary<string, string> CreateDefaultOptions(GodotExportPlatform platform) =>
        platform switch
        {
            GodotExportPlatform.Linux => new(StringComparer.Ordinal)
            {
                ["binary_format/embed_pck"] = "false",
                ["binary_format/architecture"] = Quote("x86_64")
            },
            GodotExportPlatform.Windows => new(StringComparer.Ordinal)
            {
                ["binary_format/embed_pck"] = "false",
                ["binary_format/architecture"] = Quote("x86_64")
            },
            GodotExportPlatform.Android => new(StringComparer.Ordinal)
            {
                ["architectures/armeabi-v7a"] = "true",
                ["architectures/arm64-v8a"] = "true",
                ["architectures/x86"] = "false",
                ["architectures/x86_64"] = "false",
                ["package/signed"] = "true"
            },
            _ => new(StringComparer.Ordinal)
        };

    private static List<ParsedPreset> Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var byIndex = new SortedDictionary<int, ParsedPreset>();
        int? currentIndex = null;
        var inOptions = false;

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
                var section = line[1..^1].Trim();
                var headerMatch = PresetSectionRegex.Match(section);
                if (headerMatch.Success)
                {
                    var index = int.Parse(headerMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    currentIndex = index;
                    inOptions = false;
                    if (!byIndex.ContainsKey(index))
                    {
                        byIndex[index] = new ParsedPreset();
                    }
                    continue;
                }

                var optionsMatch = PresetOptionsSectionRegex.Match(section);
                if (optionsMatch.Success)
                {
                    var index = int.Parse(optionsMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    currentIndex = index;
                    inOptions = true;
                    if (!byIndex.ContainsKey(index))
                    {
                        byIndex[index] = new ParsedPreset();
                    }
                    continue;
                }

                currentIndex = null;
                inOptions = false;
                continue;
            }

            if (currentIndex is null)
            {
                continue;
            }

            var eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            var key = line[..eqIndex].Trim();
            var value = line[(eqIndex + 1)..].Trim();
            var targetDict = inOptions ? byIndex[currentIndex.Value].Options : byIndex[currentIndex.Value].Header;
            targetDict[key] = value;
        }

        return byIndex.Values.ToList();
    }

    private static string SerializeSinglePreset(
        IReadOnlyDictionary<string, string> header,
        IReadOnlyDictionary<string, string> options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[preset.0]");
        sb.AppendLine();
        foreach (var (key, value) in header)
        {
            sb.Append(key).Append('=').AppendLine(value);
        }

        sb.AppendLine();
        sb.AppendLine("[preset.0.options]");
        sb.AppendLine();
        foreach (var (key, value) in options)
        {
            sb.Append(key).Append('=').AppendLine(value);
        }

        return sb.ToString();
    }

    private static string NormalizeWindowsVersion(string version)
    {
        var numericPart = version.Split('-', '+')[0];
        var segments = numericPart.Split('.');
        var parts = new int[4];
        for (var i = 0; i < Math.Min(4, segments.Length); i++)
        {
            int.TryParse(segments[i], out parts[i]);
        }

        return $"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3]}";
    }

    private static bool IsTrue(string? raw) =>
        string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static string Quote(string value) =>
        $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    private static string? UnquoteOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return trimmed;
    }

    private sealed class ParsedPreset
    {
        public Dictionary<string, string> Header { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
        public string? Platform => UnquoteOrNull(Header.GetValueOrDefault("platform"));
    }
}
