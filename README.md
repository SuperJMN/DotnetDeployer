<p align="center">
  <img src="assets/SmallLogo.png" alt="DotnetDeployer logo" width="160" />
</p>

# DotnetDeployer

**Deploy your .NET projects with a single YAML file. No scripts. No ceremony. Just ship it.**

---

## Why?

Let's be honest: CI/CD pipelines are powerful, but they're also *way* too complicated for what most projects need. You want to push a NuGet package or create a GitHub Release with some binaries. That's it. But instead, you end up wrestling with YAML indentation, provider-specific syntax, environment variables, and a dozen moving parts.

Tools like Nuke are fantastic for complex scenarios, but they come with their own learning curve and boilerplate. Sometimes you just want to declare *what* you want to deploy and let something else figure out the *how*.

That's DotnetDeployer. Write a simple `deployer.yaml`, run the tool, and you're done.

---

## What does it do?

DotnetDeployer handles the boring parts of deployment:

- **NuGet packages**: Pack and push all packable projects in your solution
- **GitHub Releases**: Build platform-specific packages (AppImage, DEB, RPM, EXE, DMG, MSIX, APK, AAB) and upload them as release assets
- **GitHub Pages**: Deploy WebAssembly apps directly to GitHub Pages
- **Microsoft Store**: Submit each new version of your Windows app
- **Automatic versioning**: Integrates with GitVersion out of the box
- **CI-friendly**: Outputs `##vso[build.updatebuildnumber]` for Azure Pipelines (and similar patterns for other CI systems)

---

## Quick Start

### 1. Create `deployer.yaml`

```yaml
version: 1

nuget:
  enabled: true
  source: https://api.nuget.org/v3/index.json
  apiKey:
    from: secret
    key: nuget_api_key
```

### 2. Run the tool

```bash
# From source (self-deployment style)
dotnet run --project path/to/DotnetDeployer.Tool.csproj

# Or install as a global tool
dotnet tool install -g DotnetDeployer.Tool
dotnetdeployer secrets set nuget_api_key
dotnetdeployer
```

### 3. That's it

The tool will:
- Detect your solution
- Use GitVersion to determine the version
- Pack all packable projects
- Push to NuGet (or simulate with `--dry-run`)

---

## Full Configuration Example

```yaml
version: 1

nuget:
  enabled: true
  source: https://api.nuget.org/v3/index.json
  apiKey:
    from: secret
    key: nuget_api_key

github:
  enabled: true
  owner: YourGitHubUsername
  repo: YourRepo
  token:
    from: secret
    key: github_token
  outputDir: artifacts
  
  packages:
    - project: src/MyApp.Desktop/MyApp.Desktop.csproj
      formats:
        - type: appimage
          arch: [x64, arm64]
        - type: deb
          arch: [x64]
        - type: exe-setup
          arch: [x64]
        - type: dmg
          arch: [x64, arm64]

githubPages:
  enabled: true
  owner: YourGitHubUsername
  repo: MyApp-Pages
  token:
    from: secret
    key: github_token
  project: src/MyApp.Browser/MyApp.Browser.csproj
```

---

## CLI Options

| Option | Description |
|--------|-------------|
| `--config`, `-c` | Path to deployer.yaml (default: `deployer.yaml`) |
| `--dry-run`, `-n` | Simulate deployment without making changes |
| `--release-version`, `-v` | Override version for the release |
| `--package-only` | Generate packages without publishing NuGet, GitHub Releases, GitHub Pages, or the Microsoft Store |
| `--package-project` | Select one `github.packages[].project` entry when the YAML has multiple package projects |
| `--package-target` | Generate a target in `<type>:<arch>` form, e.g. `exe-setup:x64`; can be repeated |
| `--output-dir` | Override the directory where generated packages are written |

Secrets are managed with a subcommand:

```bash
dotnetdeployer secrets set nuget_api_key
dotnetdeployer secrets check nuget_api_key
dotnetdeployer secrets delete nuget_api_key
```

`secrets set` stores values in the system keyring: Windows Credential Manager, macOS Keychain, or Linux Secret Service through `secret-tool`. A `from: secret` value still reads `deployer.secrets.yaml` first, then falls back to the keyring.

See [Secret Management](docs/secrets.md) for the full keyring, Android signing, and CI guidance.

Generate only selected packages:

```bash
dotnetdeployer --package-only \
  --package-project src/MyApp.Desktop/MyApp.Desktop.csproj \
  --package-target exe-setup:x64 \
  --package-target msix:x64 \
  --output-dir artifacts/manual-build
```

Install the toolchains a repository needs to build, without packaging or publishing anything:

```bash
dotnetdeployer prepare --directory . --env-file toolchain.env
```

When any project targets Android, `prepare` installs a JDK and the Android SDK if they are missing. `--env-file` receives `JAVA_HOME`, `ANDROID_HOME` and `ANDROID_SDK_ROOT` as `KEY=VALUE` lines, so a later plain `dotnet build` or `dotnet test` can use the same toolchain. Build hosts such as Fleet workers run it before building a solution.

---

## Azure Pipelines Integration

DotnetDeployer can deploy itself. Here's how:

```yaml
trigger:
  - master
  - main

variables:
  - group: api-keys
  - name: Agent.Source.Git.ShallowFetchDepth
    value: 0

pool:
  vmImage: 'ubuntu-latest'

steps:
  - checkout: self
    fetchDepth: 0

  - pwsh: dotnet run --project src/DotnetDeployer.Tool/DotnetDeployer.Tool.csproj -- --dry-run
    displayName: Dry run (PRs)
    condition: and(succeeded(), ne(variables['Build.SourceBranch'], 'refs/heads/master'))
    env:
      NUGET_API_KEY: $(NugetApiKey)

  - pwsh: dotnet run --project src/DotnetDeployer.Tool/DotnetDeployer.Tool.csproj
    displayName: Deploy
    condition: and(succeeded(), eq(variables['Build.SourceBranch'], 'refs/heads/master'))
    env:
      NUGET_API_KEY: $(NugetApiKey)
```

The tool automatically outputs `##vso[build.updatebuildnumber]` to set the build name to the detected version.

---

## Supported Package Types

| Platform | Types |
|----------|-------|
| Linux | AppImage, DEB, RPM |
| Windows | Single-file portable EXE, setup EXE, ZIP, MSIX |
| macOS | DMG |
| Android | APK, AAB |

### Linux package metadata

For AppImage and RPM, add screenshot URLs to the application project. Publish
the images at stable HTTPS URLs before building the package. The first image
is the default in AppStream. Leave the property out to omit screenshots.

```xml
<PropertyGroup>
  <AppStreamScreenshots>https://example.org/main.png;https://example.org/settings.png</AppStreamScreenshots>
</PropertyGroup>
```

DotnetDeployer reads the property from MSBuild, including when Fleet runs the
deployment. No change to `deployer.yaml` is needed.

By default, DotnetDeployer reads `MajorMinorPatch` from GitVersion. With
`--release-version 1.2.3-beta.1+build.5`, DEB and RPM use `1.2.3~beta.1` in
the package metadata. The tilde puts the prerelease before `1.2.3` and the
build suffix is omitted. Release tags and asset names keep the original version.

### MSIX packages

Choose how each `msix` format will be installed:

| Use | Configuration | How it is installed |
|-----|---------------|---------------------|
| Direct download, sideloading or company deployment | `msix.signing` | Double click, `Add-AppxPackage`, App Installer or Intune, on computers that trust the certificate |
| Microsoft Store | `msix.store: true` | From the Store, which signs it. See [Microsoft Store](#microsoft-store) |
| Local tests | None | `Add-AppxPackage -AllowUnsigned` from an elevated PowerShell in Windows 11 |

```yaml
formats:
  - type: msix                 # Direct download
    arch: [x64, arm64]
    msix:
      identityName: Contoso.PhotoEditor
      signing:
        certificate:
          from: env
          name: MSIX_CERTIFICATE_BASE64
          encoding: base64
        password:
          from: env
          name: MSIX_CERTIFICATE_PASSWORD
  - type: msix                 # Microsoft Store
    arch: [x64, arm64]
    msix:
      store: true
      identityName: 12345Contoso.PhotoEditor
      publisher: CN=0A1B2C3D-0000-0000-0000-000000000000
      publisherDisplayName: Contoso
      languages: [es-ES]       # Default: en-US
```

For the Store, reserve the name of the application in Partner Center and copy
`identityName`, `publisher` and `publisherDisplayName` from its product identity
page. The version must be `1.0.0` or later.

Windows only installs a signed package if it trusts the certificate. One from a
certification authority that Windows knows works on any computer. With a
self-signed one, an administrator of each computer has to install the
certificate first, in *Local Machine > Trusted People*. To create one, run this
in PowerShell:

```powershell
$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=Contoso" -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(5)
Export-PfxCertificate -Cert $certificate -FilePath contoso.pfx -Password (Read-Host "Password" -AsSecureString)
Export-Certificate -Cert $certificate -FilePath contoso.cer   # The file for the users
[Convert]::ToBase64String([IO.File]::ReadAllBytes("contoso.pfx")) | Set-Clipboard
```

Keep `identityName` and the subject of the certificate the same between
releases, or Windows installs the new version as another application. See
[AGENTS.md](AGENTS.md#msix-packages) for every setting.

### Microsoft Store

Add this section to `deployer.yaml`, and every deployment submits the packages
with `msix.store: true` to the Microsoft Store:

```yaml
microsoftStore:
  tenantId: 00000000-0000-0000-0000-000000000000
  clientId: 00000000-0000-0000-0000-000000000000
  clientSecret:
    from: secret
    key: microsoft_store_client_secret
```

DotnetDeployer finds the application by its `identityName`, replaces its
packages, writes the commits since the previous tag in "What's new in this
version" and sends the update to certification. The rest of the listing stays as
it is in Partner Center. The Store publishes the update when it is certified.

Set it up once:

1. Publish the first version by hand in Partner Center, with the `-store.msix`
   file that `dotnetdeployer --package-only` creates. The Microsoft API only
   accepts updates.
2. In Partner Center, open *Account settings > User management > Microsoft Entra
   applications*, add an application with the *Manager (Windows)* role and create
   a key for it. The tenant ID, the client ID and the key are the three values of
   the section. The page asks for a user of the Microsoft Entra tenant associated
   with the account, which *Account settings > Tenants* can create.
3. Store the key with `dotnetdeployer secrets set microsoft_store_client_secret`,
   or read it from an environment variable in CI.
4. Run `dotnetdeployer --dry-run` to check the credentials and the application
   without submitting anything.

Prerelease versions are not submitted. See
[AGENTS.md](AGENTS.md#microsoft-store) for every setting and what happens when
the previous submission is not finished.

### GitHub release visibility

DotnetDeployer uploads every package and accompanying file to a draft before
publishing the release. If an upload fails, it attempts to delete the draft.
Set `github.draft: true` to keep a successful upload as a draft for manual
publication. Set `github.prerelease: true` to mark the release as a prerelease.

### AppImage updates

With `github.owner` and `github.repo` set, AppImages embed update information
(`gh-releases-zsync|owner|repo|latest|My.App-*-x86_64.AppImage.zsync`, channel
`latest-all` when `github.prerelease: true`) and each one is published with its
`.zsync` file beside it, in the release, in `--dry-run` output and in
`--package-only` output. Run `./My.App-1.2.3-x86_64.AppImage --appimage-updateinformation`
to see what an AppImage carries.

Set `updateInformation` on an `appimage` format to change it: `false` turns it
off, or give a full update information string where `{arch}` stands for the
architecture (required when the format builds several):

```yaml
- type: appimage
  arch: [x64, arm64]
  updateInformation: "gh-releases-zsync|me|other-repo|latest|MyApp-*-{arch}.AppImage.zsync"
```

The release is not created if two packages share a file name, if a pattern
would also match another asset of the release (such as `Calculator-*` and
`FIFOCalculator`), or if an AppImage that updates from this repository has a
name with characters GitHub would rename (only letters, digits and
`. _ - + @` are kept). See [AGENTS.md](AGENTS.md#appimage-updates) for details.

---

## Android Keystore Configuration

Android packages (APK/AAB) can be release-signed. DotnetDeployer supports three keystore sources with an explicit, expanded YAML syntax.

### Source 1: Physical file

```yaml
android:
  signing:
    keystore:
      from: file
      path: ./android/release.keystore
    storePassword:
      from: secret
      key: android_store_pass
    keyAlias: release-key
    keyPassword:
      from: secret
      key: android_key_pass
```

### Source 2: Environment variable (base64)

```yaml
android:
  signing:
    keystore:
      from: env
      name: ANDROID_KEYSTORE_BASE64
      encoding: base64
    storePassword:
      from: secret
      key: android_store_pass
    keyAlias: release-key
    keyPassword:
      from: secret
      key: android_key_pass
```

### Source 3: Named secret (keyring or secrets file)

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
    keyAlias: release-key
    keyPassword:
      from: secret
      key: android_key_pass
```

Store these values with `dotnetdeployer secrets set <key>`, or use a `deployer.secrets.yaml` in the repo root (add it to `.gitignore`):

```yaml
android_keystore_base64: <base64-encoded-keystore-content>
android_store_pass: <store-password>
android_key_pass: <key-password>
```

### Encoding your keystore

```bash
base64 -w 0 < your-release.keystore
```

### Keystore source reference

| Property | `from: file` | `from: env` | `from: secret` |
|----------|:---:|:---:|:---:|
| `path` | ✅ Required | — | — |
| `name` | — | ✅ Required | — |
| `key` | — | — | ✅ Required |
| `encoding` | — | `base64` | `base64` |

### Per-format signing (alternative)

You can also configure signing per package format instead of at the top level:

```yaml
github:
  packages:
    - project: src/MyApp.Android/MyApp.Android.csproj
      formats:
        - type: apk
          signing:
            keystore:
              from: env
              name: ANDROID_KEYSTORE_BASE64
              encoding: base64
            storePassword:
              from: secret
              key: android_store_pass
            keyAlias: release-key
            keyPassword:
              from: secret
              key: android_key_pass
```
