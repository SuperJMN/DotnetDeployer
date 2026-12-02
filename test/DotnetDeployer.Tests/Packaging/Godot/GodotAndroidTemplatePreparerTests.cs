using System.Xml.Linq;
using DotnetDeployer.Packaging.Godot;

namespace DotnetDeployer.Tests.Packaging.Godot;

public sealed class GodotAndroidTemplatePreparerTests
{
    private static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";

    [Fact]
    public void PatchAndroidTvManifest_adds_leanback_launcher_and_optional_features_idempotently()
    {
        const string manifest = """
            <?xml version="1.0" encoding="utf-8"?>
            <manifest xmlns:android="http://schemas.android.com/apk/res/android" package="com.example.game">
                <supports-screens android:smallScreens="true" />
                <application android:label="Game">
                    <activity android:name=".GodotApp">
                        <intent-filter>
                            <action android:name="android.intent.action.MAIN" />
                            <category android:name="android.intent.category.LAUNCHER" />
                        </intent-filter>
                    </activity>
                </application>
            </manifest>
            """;

        var patchedOnce = GodotAndroidTemplatePreparer.PatchAndroidTvManifest(manifest);
        var patchedTwice = GodotAndroidTemplatePreparer.PatchAndroidTvManifest(patchedOnce);

        var doc = XDocument.Parse(patchedTwice);
        var features = doc.Root!.Elements("uses-feature")
            .Select(el => (Name: el.Attribute(AndroidNs + "name")?.Value, Required: el.Attribute(AndroidNs + "required")?.Value))
            .ToList();

        Assert.Contains(("android.hardware.touchscreen", "false"), features);
        Assert.Contains(("android.hardware.faketouch", "false"), features);
        Assert.Contains(("android.software.leanback", "false"), features);
        Assert.Equal(3, features.Count);

        var categories = doc.Descendants("category")
            .Select(el => el.Attribute(AndroidNs + "name")?.Value)
            .ToList();

        Assert.Equal(1, categories.Count(c => c == "android.intent.category.LEANBACK_LAUNCHER"));
    }

    [Fact]
    public void Reads_compile_sdk_and_build_tools_from_godot_config_gradle()
    {
        const string gradle = """
            ext.versions = [
                androidGradlePlugin: '8.6.1',
                compileSdk         : 35,
                minSdk             : 24,
                targetSdk          : 35,
                buildTools         : '35.0.1',
            ]
            """;

        var (compileSdk, buildTools) = GodotAndroidTemplatePreparer.ReadGradleSdkRequirements(gradle);

        Assert.Equal(35, compileSdk);
        Assert.Equal("35.0.1", buildTools);
    }

    [Fact]
    public void Builds_isolated_editor_settings_with_android_sdk_and_jdk_paths()
    {
        var content = GodotAndroidTemplatePreparer.BuildEditorSettingsContent(
            "/home/jmn/.android-sdk",
            "/home/jmn/.dotnet-android-jdk/jdk-17",
            "/home/jmn/.android/debug.keystore");

        Assert.Contains("export/android/android_sdk_path = \"/home/jmn/.android-sdk\"", content);
        Assert.Contains("export/android/java_sdk_path = \"/home/jmn/.dotnet-android-jdk/jdk-17\"", content);
        Assert.Contains("export/android/debug_keystore = \"/home/jmn/.android/debug.keystore\"", content);
    }
}
