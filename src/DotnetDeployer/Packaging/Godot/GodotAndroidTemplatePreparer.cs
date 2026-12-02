using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using Serilog;
using IOPath = System.IO.Path;

namespace DotnetDeployer.Packaging.Godot;

/// <summary>
/// Prepares the Godot Android Gradle build template (<c>android/build</c>),
/// patches Android TV Leanback manifest entries when requested, and ensures
/// a debug keystore exists for unsigned local builds.
/// </summary>
public static class GodotAndroidTemplatePreparer
{
    private static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";

    private static readonly string[] AndroidTvOptionalFeatures =
    [
        "android.hardware.touchscreen",
        "android.hardware.faketouch",
        "android.software.leanback"
    ];

    private static readonly Regex CompileSdkRegex = new(@"compileSdk\s*:\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex BuildToolsRegex = new(@"buildTools\s*:\s*'([^']+)'", RegexOptions.Compiled);

    public static Result PrepareGradleTemplate(
        string projectDir,
        string templatesDir,
        bool showInAndroidTv,
        ILogger logger)
    {
        var versionFile = IOPath.Combine(templatesDir, "version.txt");
        var sourceZip = IOPath.Combine(templatesDir, "android_source.zip");
        if (!File.Exists(sourceZip))
        {
            return Result.Failure($"Godot Android Gradle template not found at '{sourceZip}'.");
        }

        var androidDir = IOPath.Combine(projectDir, "android");
        var buildDir = IOPath.Combine(androidDir, "build");
        var buildVersionPath = IOPath.Combine(androidDir, ".build_version");

        var expectedVersion = File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : "";
        var currentVersion = File.Exists(buildVersionPath) ? File.ReadAllText(buildVersionPath).Trim() : "";

        var needsExtract = !Directory.Exists(buildDir)
                           || string.IsNullOrEmpty(currentVersion)
                           || (!string.IsNullOrEmpty(expectedVersion) && !string.Equals(expectedVersion, currentVersion, StringComparison.Ordinal));

        if (needsExtract)
        {
            try
            {
                logger.Information("Installing Godot Android Gradle build template into {BuildDir}…", buildDir);
                Directory.CreateDirectory(buildDir);
                ZipFile.ExtractToDirectory(sourceZip, buildDir, overwriteFiles: true);
                if (!string.IsNullOrEmpty(expectedVersion))
                {
                    File.WriteAllText(buildVersionPath, expectedVersion + Environment.NewLine);
                }

                var gdignorePath = IOPath.Combine(buildDir, ".gdignore");
                if (!File.Exists(gdignorePath))
                {
                    File.WriteAllText(gdignorePath, "");
                }

                // Ensure gradlew is executable on Unix hosts (zip extraction drops +x).
                if (!OperatingSystem.IsWindows())
                {
                    var gradlew = IOPath.Combine(buildDir, "gradlew");
                    if (File.Exists(gradlew))
                    {
                        try
                        {
                            File.SetUnixFileMode(gradlew,
                                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                        }
                        catch
                        {
                            // best effort
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                return Result.Failure($"Failed to extract Godot Android build template: {ex.Message}");
            }
        }

        if (showInAndroidTv)
        {
            var manifestPath = IOPath.Combine(buildDir, "AndroidManifest.xml");
            if (File.Exists(manifestPath))
            {
                try
                {
                    var original = File.ReadAllText(manifestPath);
                    var patched = PatchAndroidTvManifest(original);
                    if (!string.Equals(original, patched, StringComparison.Ordinal))
                    {
                        logger.Information("Patching AndroidManifest.xml with Android TV Leanback launcher & optional touchscreen features");
                        File.WriteAllText(manifestPath, patched);
                    }
                }
                catch (Exception ex)
                {
                    return Result.Failure($"Failed to patch AndroidManifest.xml for Android TV: {ex.Message}");
                }
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Ensures <c>AndroidManifest.xml</c> declares optional touchscreen/faketouch/leanback
    /// features and adds <c>LEANBACK_LAUNCHER</c> alongside the main <c>LAUNCHER</c> category
    /// so the APK is discoverable on both phones/tablets and Android TV.
    /// </summary>
    public static string PatchAndroidTvManifest(string manifestXml)
    {
        var doc = XDocument.Parse(manifestXml, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new InvalidOperationException("AndroidManifest.xml has no root element.");

        var existingFeatures = root.Elements("uses-feature")
            .Select(el => el.Attribute(AndroidNs + "name")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToHashSet(StringComparer.Ordinal);

        var insertAnchor = root.Elements().FirstOrDefault();
        foreach (var feature in AndroidTvOptionalFeatures)
        {
            if (existingFeatures.Contains(feature))
            {
                continue;
            }

            var element = new XElement("uses-feature",
                new XAttribute(AndroidNs + "name", feature),
                new XAttribute(AndroidNs + "required", "false"));

            if (insertAnchor is not null)
            {
                insertAnchor.AddAfterSelf(new XText("\n    "), element);
                insertAnchor = element;
            }
            else
            {
                root.Add(element);
            }
        }

        var application = root.Element("application");
        if (application is not null)
        {
            foreach (var activity in application.Elements("activity"))
            {
                foreach (var intentFilter in activity.Elements("intent-filter"))
                {
                    var categories = intentFilter.Elements("category")
                        .Select(c => c.Attribute(AndroidNs + "name")?.Value)
                        .ToHashSet(StringComparer.Ordinal);

                    if (categories.Contains("android.intent.category.LAUNCHER")
                        && !categories.Contains("android.intent.category.LEANBACK_LAUNCHER"))
                    {
                        intentFilter.Add(
                            new XText("\n                "),
                            new XElement("category",
                                new XAttribute(AndroidNs + "name", "android.intent.category.LEANBACK_LAUNCHER")));
                    }
                }
            }
        }

        return doc.Declaration is not null
            ? doc.Declaration + Environment.NewLine + doc.Root
            : doc.ToString();
    }

    public static (int? CompileSdk, string? BuildTools) ReadGradleSdkRequirements(string configGradleContent)
    {
        var sdkMatch = CompileSdkRegex.Match(configGradleContent);
        var btMatch = BuildToolsRegex.Match(configGradleContent);
        int? compileSdk = sdkMatch.Success && int.TryParse(sdkMatch.Groups[1].Value, out var sdk) ? sdk : null;
        var buildTools = btMatch.Success ? btMatch.Groups[1].Value : null;
        return (compileSdk, buildTools);
    }

    /// <summary>
    /// Builds a minimal Godot 4 <c>editor_settings-*.tres</c> pointing Godot's Android
    /// exporter at the exact SDK, JDK and optional debug keystore managed by DotnetDeployer.
    /// </summary>
    public static string BuildEditorSettingsContent(
        string? androidSdkPath,
        string? javaHome,
        string? debugKeystorePath = null)
    {
        var lines = new List<string>
        {
            "[gd_resource type=\"EditorSettings\" format=3]",
            "",
            "[resource]"
        };

        if (!string.IsNullOrWhiteSpace(androidSdkPath))
        {
            lines.Add($"export/android/android_sdk_path = \"{EscapeTres(androidSdkPath)}\"");
        }

        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            lines.Add($"export/android/java_sdk_path = \"{EscapeTres(javaHome)}\"");
        }

        if (!string.IsNullOrWhiteSpace(debugKeystorePath))
        {
            lines.Add($"export/android/debug_keystore = \"{EscapeTres(debugKeystorePath)}\"");
            lines.Add("export/android/debug_keystore_user = \"androiddebugkey\"");
            lines.Add("export/android/debug_keystore_pass = \"android\"");
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>
    /// Writes isolated <c>editor_settings-*.tres</c> files under <paramref name="xdgConfigRoot"/>
    /// so Godot uses the exact Android SDK/JDK provisioned for this run on both clean CI workers
    /// (where no editor settings exist) and developer machines (where global editor settings may
    /// point to a different Android SDK path than <c>ANDROID_HOME</c>).
    /// </summary>
    public static string WriteIsolatedEditorSettings(
        string xdgConfigRoot,
        string godotVersion,
        string? androidSdkPath,
        string? javaHome,
        string? debugKeystorePath = null)
    {
        var godotConfigDir = IOPath.Combine(xdgConfigRoot, "godot");
        Directory.CreateDirectory(godotConfigDir);

        var content = BuildEditorSettingsContent(androidSdkPath, javaHome, debugKeystorePath);
        var parts = godotVersion.Split('.');
        var major = parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0] : "4";
        var minor = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : null;

        File.WriteAllText(IOPath.Combine(godotConfigDir, $"editor_settings-{major}.tres"), content);
        if (minor is not null)
        {
            File.WriteAllText(IOPath.Combine(godotConfigDir, $"editor_settings-{major}.{minor}.tres"), content);
        }

        return xdgConfigRoot;
    }

    private static string EscapeTres(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>
    /// Ensures a standard Android debug keystore exists at <c>$HOME/.android/debug.keystore</c>
    /// (used when exporting unsigned/debug APKs without release signing configured).
    /// </summary>
    public static async Task<Result<string>> EnsureDebugKeystoreAsync(string? javaHome, ILogger logger)
    {
        var home = Environment.GetEnvironmentVariable("HOME")
                   ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var debugKeystore = IOPath.Combine(home, ".android", "debug.keystore");
        if (File.Exists(debugKeystore))
        {
            return Result.Success(debugKeystore);
        }

        Directory.CreateDirectory(IOPath.GetDirectoryName(debugKeystore)!);
        var keytoolName = OperatingSystem.IsWindows() ? "keytool.exe" : "keytool";
        var keytoolPath = !string.IsNullOrWhiteSpace(javaHome)
            ? IOPath.Combine(javaHome, "bin", keytoolName)
            : keytoolName;

        logger.Information("Generating Android debug keystore at {Path}…", debugKeystore);
        var psi = new ProcessStartInfo(
            keytoolPath,
            $"-genkey -v -keystore \"{debugKeystore}\" -storepass android -alias androiddebugkey -keypass android -keyalg RSA -keysize 2048 -validity 10000 -dname \"CN=Android Debug,O=Android,C=US\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return Result.Failure<string>($"Failed to start '{keytoolPath}' to create debug keystore.");
            }

            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode != 0)
            {
                var err = await stderrTask;
                var outStr = await stdoutTask;
                return Result.Failure<string>($"keytool failed (exit {process.ExitCode}): {(string.IsNullOrWhiteSpace(err) ? outStr : err).Trim()}");
            }

            return Result.Success(debugKeystore);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>($"Failed to generate debug keystore: {ex.Message}");
        }
    }
}
