# AGENTS.md - DotnetDeployer Integration Guide

This guide explains how to set up DotnetDeployer for any .NET project. Follow these steps to create the necessary configuration files.

---

## Quick Reference

To deploy a .NET project using DotnetDeployer, you need:

1. **`deployer.yaml`** - Configuration file in the repository root
2. **`azure-pipelines.yml`** (or equivalent CI config) - Pipeline that invokes the tool
3. **`GitVersion.yml`** (optional) - For automatic semantic versioning

---

## Step 1: Create `deployer.yaml`

Place this file in the **repository root** (same directory as the `.sln` or `.slnx` file).

### Minimal Example (NuGet only)

```yaml
version: 1

nuget:
  enabled: true
  source: https://api.nuget.org/v3/index.json
  apiKey:
    from: env
    name: NUGET_API_KEY
```

### Full Example (NuGet + GitHub Releases + GitHub Pages)

```yaml
version: 1

# NuGet deployment - packs and pushes all packable projects
# Each generated .nupkg automatically includes a README.md with a
# changelog of git commits between the previous tag and HEAD.
nuget:
  enabled: true
  source: https://api.nuget.org/v3/index.json
  apiKey:
    from: env
    name: NUGET_API_KEY

# GitHub Releases - builds platform-specific packages and uploads as assets
github:
  enabled: true
  owner: YourGitHubUsername      # GitHub username or org
  repo: YourRepoName             # Repository name
  token:                         # Flexible value source
    from: env
    name: GITHUB_TOKEN
  outputDir: artifacts           # Optional: where to save packages locally
  
  packages:
    - project: src/MyApp.Desktop/MyApp.Desktop.csproj
      formats:
        - type: appimage
          arch: [x64, arm64]
        - type: deb
          arch: [x64]
        - type: rpm
          arch: [x64]
        - type: exe-setup
          arch: [x64]
        - type: dmg
          arch: [x64, arm64]

# GitHub Pages - deploys WebAssembly apps
githubPages:
  enabled: true
  owner: YourGitHubUsername
  repo: MyApp-Pages              # Dedicated repo for GitHub Pages
  token:
    from: env
    name: GITHUB_TOKEN
  branch: main                   # Branch to push to (default: main)
  customDomain: myapp.example.com  # Optional: custom domain
  project: src/MyApp.Browser/MyApp.Browser.csproj
```

### Configuration Reference

| Section | Property | Description |
|---------|----------|-------------|
| `nuget` | `enabled` | Enable/disable NuGet deployment |
| `nuget` | `source` | NuGet feed URL |
| `nuget` | `apiKey` | NuGet API key — flexible value source |
| `github` | `enabled` | Enable/disable GitHub Releases |
| `github` | `owner` | GitHub username or organization |
| `github` | `repo` | Repository name |
| `github` | `token` | GitHub token — flexible value source |
| `github` | `outputDir` | Local directory for generated packages |
| `github` | `prerelease` | Mark the release as a prerelease; AppImages then follow the `latest-all` update channel instead of `latest` |
| `github.packages[].formats[].type` | Package type: `appimage`, `deb`, `rpm`, `windows-single-file`, `windows-zip`, `exe-sfx`, `exe-setup`, `msix`, `dmg`, `apk`, `aab` |
| `github.packages[].formats[].arch` | Architectures: `x64`, `arm64`, `x86` |
| `github.packages[].formats[].updateInformation` | `appimage` only. Unset: automatic update information when `owner` and `repo` are set. `false`: none. Otherwise a full update information string, where `{arch}` stands for `x86_64`, `aarch64` or `i686` (required when the format has several architectures). See [AppImage updates](#appimage-updates) |
| `github.packages[].formats[].msix` | `msix` only. Identity and signing of the package. See [MSIX packages](#msix-packages) |
| `githubPages` | `enabled` | Enable/disable GitHub Pages deployment |
| `githubPages` | `project` | Path to the WebAssembly project to deploy |
| `githubPages` | `token` | GitHub token — flexible value source |
| `githubPages` | `customDomain` | Optional custom domain for the site |
| `microsoftStore` | | Submission to the Microsoft Store. See [Microsoft Store](#microsoft-store) |
| `android` | `signing` | Top-level Android signing configuration |
| `android.signing` | `keystore` | Keystore source block (see below) |
| `android.signing.keystore` | `from` | Source type: `file`, `env`, `secret` |
| `android.signing.keystore` | `path` | File path (when `from: file`) |
| `android.signing.keystore` | `name` | Env var name (when `from: env`) |
| `android.signing.keystore` | `key` | Secret key name (when `from: secret`) |
| `android.signing.keystore` | `encoding` | Encoding: `raw`, `base64` |
| `android.signing` | `storePassword` | Store password — flexible value source |
| `android.signing` | `keyAlias` | Key alias — flexible value source |
| `android.signing` | `keyPassword` | Key password — flexible value source |
| `godot` | `version` | Exact Godot version (e.g. `4.5.2`); optional when inferable from `Godot.NET.Sdk/<version>` in a sibling `.csproj` |
| `godot` | `dotnet` | Force `.NET`/Mono (`true`) or Standard (`false`); auto-detected from `project.godot` / `.csproj` |
| `godot` | `binary` | Optional explicit path to the Godot executable (also honors `GODOT`) |
| `godot` | `templatesDir` | Optional explicit path to Godot export templates (also honors `GODOT_TEMPLATES`) |
| `github.packages[].beforeExport` | Optional list of shell commands run from the repo root before exporting (e.g. asset packers) |
| `github.packages[].androidPackageName` | Optional Android package ID (e.g. `com.example.game`) when no `export_presets.cfg` defines `package/unique_name` |

`windows-single-file` publishes one portable `.exe` with the .NET runtime and
native libraries bundled; users can run it without a .NET installation or a
setup wizard. .NET extracts the bundle to a temporary directory when the
executable runs, preserving assembly locations for applications that load
plugins or inspect their files at runtime.
`windows-zip` contains the multi-file self-contained publish output and must be
extracted before use. `exe-setup` creates a graphical installer. The legacy
`exe-sfx` generator currently uses that same graphical installer and should not
be chosen for a command-line tool.

### MSIX packages

An `msix` format accepts these settings under `msix`. All are optional unless
`store` is `true`:

| Setting | Description |
|---------|-------------|
| `store` | `true` for a package to upload to the Microsoft Store. It is left unsigned, because the Store signs it, and its file name ends in `-store.msix` |
| `identityName` | Package identity name, from 3 to 50 letters, digits, dots and dashes. Default: the application id or the assembly name. Required for the Store |
| `publisher` | Publisher as a distinguished name. Default: the subject of the certificate, which it must match when there is one. Required for the Store |
| `publisherDisplayName` | Publisher that users see. Default: `Company`, `Authors` or the display name. Required for the Store |
| `languages` | Languages of the application as BCP 47 tags, such as `[es-ES, en-US]`, with the default one first. Default: `en-US` |
| `signing.certificate` | PFX file with the private key, as a keystore source (`from: file`, `env` or `secret`). Not allowed with `store` |
| `signing.password` | Password of the PFX, as a flexible value source |
| `signing.timestampUrl` | RFC 3161 server, or `none`. The default server is DigiCert's, and if it fails the package goes without timestamp; failing to reach a server set here is an error |

- A project can have one `msix` format for direct download and another for the
  Store. `--package-target msix:x64` builds both.
- Without `signing` or `store`, the package is unsigned. Windows 11 installs it
  only from an elevated PowerShell with `Add-AppxPackage -AllowUnsigned`, which
  requires the special publisher that DotnetDeployer sets by default.
- MSIX versions are four numbers: `1.2.3-beta.1` becomes `1.2.3.0`, so Windows
  does not tell a prerelease from its final release. The Store requires the first
  number to be at least 1 and the last one to be 0.
- The images come from the icon of the project (`.png` preferred, then `.ico`).
  Without one, they are plain placeholders, not meant for a published application.
- The `microsoftStore` section submits the packages for the Store. Without it, they
  go to the GitHub release, to be uploaded to Partner Center by hand.

### Microsoft Store

```yaml
microsoftStore:
  tenantId: 00000000-0000-0000-0000-000000000000
  clientId: 00000000-0000-0000-0000-000000000000
  clientSecret:
    from: env
    name: MICROSOFT_STORE_CLIENT_SECRET
```

| Setting | Description |
|---------|-------------|
| `enabled` | Enable/disable the submission. Default: `true` |
| `tenantId`, `clientId`, `clientSecret` | Credentials of a Microsoft Entra application with the Manager role in Partner Center — flexible value sources |
| `autoPublish` | `true` (default) publishes the update when it is certified. `false` leaves it certified until someone publishes it in Partner Center |
| `releaseNotes` | `true` (default) lists the commits since the previous tag in "What's new in this version", in every language of the listing, up to 1500 characters. `false` keeps the text of the previous version |

- It submits every `msix` format with `msix.store: true` in `github.packages`,
  also when `github.enabled` is `false`. The application is the one whose identity
  name in Partner Center is `msix.identityName`.
- The first submission of an application must be made by hand in Partner Center.
- A submission starts as a copy of the published one. DotnetDeployer replaces the
  packages for the same architectures and any bundle; the other packages stay.
- Prerelease versions, and versions that are already in the Store, are not submitted.
- The Store accepts one submission at a time. If the previous one is still in
  certification or waiting to be published, DotnetDeployer logs a warning, does
  not submit this version and the deployment goes on. Deploy again later.
- An unfinished submission made in Partner Center is an error, because
  DotnetDeployer does not delete the work of a person. Its own unfinished
  submissions are replaced.
- The deployment ends when the Store accepts the submission. Certification can
  take days, and its result is only in Partner Center.
- `--dry-run` signs in and looks for the application, but changes nothing. Without
  credentials it only logs what it would submit.

### AppImage updates

When `github.owner` and `github.repo` are set, every AppImage embeds update
information so that AppImageUpdate and compatible launchers can update it from
the GitHub releases of that repository:

```
gh-releases-zsync|<owner>|<repo>|latest|<Name>-*-<arch>.AppImage.zsync
```

`<Name>-*-<arch>` is the AppImage file name with the version replaced by `*`
(for `My App 1.2.3` on x64: `My.App-*-x86_64.AppImage.zsync`). The channel is
`latest-all` instead of `latest` when `github.prerelease` is `true`, so
prerelease AppImages also update to later prereleases. Check what an AppImage
carries with `./My.App-1.2.3-x86_64.AppImage --appimage-updateinformation`.

Each AppImage with update information gets its `.zsync` file next to it:
`My.App-1.2.3-x86_64.AppImage.zsync` is uploaded right after the AppImage,
listed by `--dry-run`, and written beside it by `--package-only`.

Per format, `updateInformation` changes this:

```yaml
formats:
  - type: appimage
    arch: [x64]
    updateInformation: false          # embed nothing, upload no .zsync
  - type: appimage
    arch: [x64, arm64]
    # custom string; {arch} is required with several architectures
    updateInformation: "gh-releases-zsync|me|other-repo|latest|MyApp-*-{arch}.AppImage.zsync"
```

Before creating the release (and in `--package-only` runs, after packaging),
DotnetDeployer stops with an error when:

- two packages have the same file name (for example two projects with the same
  display name), because one would overwrite the other;
- an AppImage pattern pointing to this repository matches another asset of the
  release (for example `Calculator-*-x86_64.AppImage.zsync` also matches
  `FIFOCalculator-1.0-x86_64.AppImage.zsync`), or does not match its own `.zsync`;
- an AppImage whose `gh-releases-zsync` update information points to this
  repository has a file name with characters other than letters `A-Z`/`a-z`,
  digits and `. _ - + @`, or starting with a dot. GitHub renames such assets
  (spaces and parentheses become dots), so the pattern would no longer find
  them, and `| * ? [ ] \` would be read as part of the pattern. Update
  information that looks elsewhere (a `zsync|` URL or another repository) does
  not depend on the names in this release and is not checked.

Fix the update errors by renaming the product (its display name), by setting a
more specific `updateInformation`, or by turning updates off with
`updateInformation: false`.

`apk` and `aab` packages contain every Android ABI in a single file; the `arch`
list does not split them. When the Android project does not set
`RuntimeIdentifiers` or `RuntimeIdentifier`, DotnetDeployer publishes for
`android-arm;android-arm64;android-x64` instead of the SDK default
(`android-arm64;android-x64`), so the same APK installs on phones and on Android
TV devices with a 32-bit ARM userland. Projects that set their own runtime
identifiers, or that use CoreCLR or NativeAOT (no 32-bit Android runtime), keep
their own choice.

---

## Step 2: Create `azure-pipelines.yml`

Place this file in the **repository root**.

### Standard Template

```yaml
trigger:
  - master
  - main

variables:
  - group: api-keys                              # Variable group with secrets
  - name: Agent.Source.Git.ShallowFetchDepth
    value: 0                                     # Required for GitVersion

pool:
  vmImage: 'ubuntu-latest'

steps:
  - checkout: self
    fetchDepth: 0                                # Required for GitVersion

  # Dry run for PRs (no actual deployment)
  - pwsh: |
      dotnet tool install -g DotnetDeployer.Tool
      dotnetdeployer --dry-run
    displayName: Dry run (PRs)
    condition: and(succeeded(), ne(variables['Build.SourceBranch'], 'refs/heads/master'))
    env:
      NUGET_API_KEY: $(NugetApiKey)
      GITHUB_TOKEN: $(GitHubToken)
      ANDROID_KEYSTORE_BASE64: $(AndroidKeystoreBase64)
      ANDROID_STORE_PASS: $(AndroidStorePass)
      ANDROID_KEY_PASS: $(AndroidKeyPass)

  # Actual deployment for master/main branch
  - pwsh: |
      dotnet tool install -g DotnetDeployer.Tool
      dotnetdeployer
    displayName: Deploy
    condition: and(succeeded(), eq(variables['Build.SourceBranch'], 'refs/heads/master'))
    env:
      NUGET_API_KEY: $(NugetApiKey)
      GITHUB_TOKEN: $(GitHubToken)
      ANDROID_KEYSTORE_BASE64: $(AndroidKeystoreBase64)
      ANDROID_STORE_PASS: $(AndroidStorePass)
      ANDROID_KEY_PASS: $(AndroidKeyPass)
```

### Key Points

- **`fetchDepth: 0`**: Required for GitVersion to calculate the version correctly
- **`Agent.Source.Git.ShallowFetchDepth: 0`**: Ensures full history is fetched
- **Variable group `api-keys`**: Must contain secrets like `NugetApiKey`, `GitHubToken`
- **Condition**: Only deploys on `master` or `main` branch; PRs do a dry run

### Alternative: Run from Source (for DotnetDeployer itself)

If the project IS DotnetDeployer or you want to run from source:

```yaml
  - pwsh: dotnet run --project src/DotnetDeployer.Tool/DotnetDeployer.Tool.csproj
    displayName: Deploy
    env:
      NUGET_API_KEY: $(NugetApiKey)
```

---

## Step 3: Create `GitVersion.yml` (Optional)

Place this file in the **repository root** for semantic versioning configuration.

### Recommended Configuration

```yaml
mode: ContinuousDelivery
branches:
  master:
    regex: ^master$|^main$
    tag: ''
    increment: Patch
  feature:
    regex: ^feature[/-]
    tag: alpha
    increment: Minor
  hotfix:
    regex: ^hotfix[/-]
    tag: beta
    increment: Patch
  pull-request:
    regex: ^(pull|pr)[/-]
    tag: pr
    increment: Inherit
```

If not present, GitVersion uses sensible defaults.

---

## Step 4: Configure Azure DevOps Variable Group

In Azure DevOps, create a variable group named `api-keys` with:

| Variable | Description | Secret? |
|----------|-------------|---------|
| `NugetApiKey` | NuGet.org API key | Yes |
| `GitHubToken` | GitHub Personal Access Token with `repo` scope | Yes |
| `AndroidKeystoreBase64` | Android keystore file encoded in base64 | Yes |
| `AndroidStorePass` | Android keystore store password | Yes |
| `AndroidKeyPass` | Android signing key password | Yes |

Only define the variables needed for your configuration. NuGet-only projects only need `NugetApiKey`.

---

## How It Works

1. **DotnetDeployer** reads `deployer.yaml` from the repository root
2. **GitVersion** calculates the semantic version from git history
3. The tool packs/builds with the calculated version
4. Packages are pushed to configured destinations
5. Azure Pipelines build number is updated via `##vso[build.updatebuildnumber]`

---

## Common Scenarios

### NuGet Library Only

```yaml
version: 1

nuget:
  enabled: true
  source: https://api.nuget.org/v3/index.json
  apiKey:
    from: env
    name: NUGET_API_KEY
```

### Desktop App with Multi-Platform Releases

```yaml
version: 1

github:
  enabled: true
  owner: MyOrg
  repo: MyDesktopApp
  token:
    from: env
    name: GITHUB_TOKEN
  packages:
    - project: src/MyApp/MyApp.csproj
      formats:
        - type: exe-setup
          arch: [x64]
        - type: appimage
          arch: [x64, arm64]
        - type: dmg
          arch: [x64, arm64]
```

### Desktop + Android App (with signing)

```yaml
version: 1

github:
  enabled: true
  owner: MyOrg
  repo: MyApp
  token:
    from: env
    name: GITHUB_TOKEN
  outputDir: artifacts
  packages:
    - project: src/MyApp.Desktop/MyApp.Desktop.csproj
      formats:
        - type: appimage
          arch: [x64, arm64]
        - type: windows-zip
          arch: [x64]
        - type: exe-setup
          arch: [x64]
    - project: src/MyApp.Android/MyApp.Android.csproj
      formats:
        - type: apk
          arch: [x64]
          signing:
            keystore:
              from: env
              name: ANDROID_KEYSTORE_BASE64
              encoding: base64
            storePassword:
              from: env
              name: ANDROID_STORE_PASS
            keyAlias: release-key
            keyPassword:
              from: env
              name: ANDROID_KEY_PASS

android:
  signing:
    keystore:
      from: env
      name: ANDROID_KEYSTORE_BASE64
      encoding: base64
    storePassword:
      from: env
      name: ANDROID_STORE_PASS
    keyAlias: release-key
    keyPassword:
      from: env
      name: ANDROID_KEY_PASS
```

### WebAssembly App to GitHub Pages

```yaml
version: 1

githubPages:
  enabled: true
  owner: MyOrg
  repo: myapp-demo
  token:
    from: env
    name: GITHUB_TOKEN
  project: src/MyApp.Browser/MyApp.Browser.csproj
```

### Godot Project (GDScript or .NET/C#) for Linux, Windows & Android

Point `github.packages[].project` at `project.godot`. DotnetDeployer downloads and caches the matching Godot executable and export templates (and `dotnetdeployer prepare` provisions them too), preserves existing `export_presets.cfg` options while injecting GitVersion and signing without modifying git state, and feeds Linux/Windows exports into the standard desktop packagers (`appimage`, `deb`, `rpm`, `windows-zip`, `exe-setup`, plus `windows-single-file` for GDScript).

```yaml
version: 1

godot:
  version: "4.5.2"             # Optional for Godot .NET when .csproj uses Godot.NET.Sdk/<version>

github:
  enabled: true
  owner: MyOrg
  repo: MyGame
  token:
    from: env
    name: GITHUB_TOKEN
  packages:
    - project: src/MyGame.Godot/project.godot
      beforeExport:            # Optional commands run from repo root before --import / export
        - "dotnet run --project tools/Packer/Packer.csproj -- --output src/MyGame.Godot/data.pack"
      androidPackageName: com.myorg.mygame
      formats:
        - type: appimage
          arch: [x64, arm64]
        - type: deb
          arch: [x64]
        - type: windows-zip
          arch: [x64]
        - type: exe-setup
          arch: [x64]
        - type: apk

android:
  signing:
    keystore:
      from: env
      name: ANDROID_KEYSTORE_BASE64
      encoding: base64
    storePassword:
      from: env
      name: ANDROID_STORE_PASS
    keyAlias: release-key
    keyPassword:
      from: env
      name: ANDROID_KEY_PASS
```

---

## Flexible Value Sources

All sensitive or configurable tokens (`nuget.apiKey`, `github.token`, `githubPages.token`, `microsoftStore.tenantId`, `microsoftStore.clientId`, `microsoftStore.clientSecret`, `android.signing.storePassword`, `android.signing.keyAlias`, `android.signing.keyPassword`) use the same **flexible value source** model. Each accepts either:

- A **plain string** (shorthand for a literal value): `keyAlias: release-key`
- An **expanded block** specifying the source type:

| `from` | Required field | Description |
|--------|---------------|-------------|
| `literal` | `value` | Value written directly in YAML |
| `env` | `name` | Read from an environment variable |
| `secret` | `key` | Read from `deployer.secrets.yaml`; if missing, read from the system keyring |
| `file` | `path` | Read from a file on disk |

All sources except `literal` and `file` support an optional `encoding` field (`raw` or `base64`).

### Examples

```yaml
# Plain string → literal
keyAlias: release-key

# Environment variable
token:
  from: env
  name: GITHUB_TOKEN

# Secret from deployer.secrets.yaml
keyPassword:
  from: secret
  key: android_key_pass

# File on disk
apiKey:
  from: file
  path: ./secrets/nuget-key.txt

# Base64-encoded env var (decoded at runtime)
storePassword:
  from: env
  name: ENCODED_PASS
  encoding: base64
```

---

## Android Signing Configuration

All signing parameters (`storePassword`, `keyAlias`, `keyPassword`) use the flexible value source model described above.

### File keystore + env passwords

```yaml
android:
  signing:
    keystore:
      from: file
      path: ./android/release.keystore
    storePassword:
      from: env
      name: ANDROID_STORE_PASS
    keyAlias: release-key
    keyPassword:
      from: env
      name: ANDROID_KEY_PASS
```

### Environment variable keystore (base64)

```yaml
android:
  signing:
    keystore:
      from: env
      name: ANDROID_KEYSTORE_BASE64
      encoding: base64
    storePassword:
      from: env
      name: ANDROID_STORE_PASS
    keyAlias: release-key
    keyPassword:
      from: env
      name: ANDROID_KEY_PASS
```

### Secrets file (all from secrets)

```yaml
android:
  signing:
    keystore:
      from: secret
      key: android_keystore_base64
      encoding: base64
    storePassword:
      from: secret
      key: android_store_pass
    keyAlias:
      from: secret
      key: android_key_alias
    keyPassword:
      from: secret
      key: android_key_pass
```

### Mixed sources

```yaml
android:
  signing:
    keystore:
      from: env
      name: ANDROID_KEYSTORE_BASE64
      encoding: base64
    storePassword:
      from: env
      name: ANDROID_STORE_PASS
    keyAlias: release-key                  # literal shorthand
    keyPassword:
      from: secret
      key: android_key_pass
```

### All literal (for local development)

```yaml
android:
  signing:
    keystore:
      from: file
      path: ./android/debug.keystore
    storePassword: android
    keyAlias: androiddebugkey
    keyPassword: android
```

The secrets file (`deployer.secrets.yaml`) is a flat YAML file in the repo root:

```yaml
android_keystore_base64: <base64-encoded-keystore>
android_key_alias: myalias
android_key_pass: secretpassword
android_store_pass: secretpassword
```

**Important**: Add `deployer.secrets.yaml` to `.gitignore`.

Secrets can also be stored in the system keyring and referenced with the same `from: secret` syntax:

```bash
dotnetdeployer secrets set nuget_api_key
dotnetdeployer secrets check nuget_api_key
dotnetdeployer secrets delete nuget_api_key
```

The keyring backend is Windows Credential Manager, macOS Keychain, or Linux Secret Service via `secret-tool`. `from: secret` resolves `deployer.secrets.yaml` first for backward compatibility, then falls back to the system keyring.

To encode a keystore as base64:

```bash
base64 -w 0 < your-release.keystore
```

---

## Troubleshooting

| Issue | Solution |
|-------|----------|
| Version resolution fails | Fetch full history (`fetchDepth: 0`) and use a named branch at the exact commit, or pass an explicit version override |
| GitVersion not found | Tool auto-installs, but ensure .NET SDK 8.0+ is available |
| NuGet push fails | Check `NUGET_API_KEY` is set correctly in variable group |
| GitHub release fails | Ensure `GITHUB_TOKEN` has `repo` scope |
| Android keystore invalid base64 | Re-encode with `base64 -w 0 < your.keystore` |
| Android signing env var missing | Check all `ANDROID_*` vars are mapped in pipeline `env:` block |
| AppImage update information error | Rename the product, set a more specific `updateInformation` on the `appimage` format, or set it to `false` (see [AppImage updates](#appimage-updates)) |
| `packages are named '...', so they would overwrite each other` | Give the projects different display names, or remove the repeated format or architecture (`apk` and `aab` names do not include the architecture) |
| Secret key not found | Ensure `deployer.secrets.yaml` contains the key, or store it with `dotnetdeployer secrets set <key>` |
