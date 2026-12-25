using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Domain;
using DotnetDeployer.Packaging;
using DotnetDeployer.Packaging.Windows;
using Serilog;
using Zafiro.DivineBytes;
using IOPath = System.IO.Path;
using ProjectPackagingContext = DotnetPackaging.ProjectPackagingContext;

namespace DotnetDeployer.Tests.Packaging.Windows;

public sealed class MsixGeneratorTests : IDisposable
{
    private const string CertificateSubject = "CN=Contoso, O=Contoso Ltd";
    private const string UnsignedPublisherField = "OID.2.25.311729368913984317654407730594956997722=1";

    private readonly string directory = Directory.CreateTempSubdirectory("msix-test-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public async Task Manifest_describes_the_application()
    {
        var result = await Generate(new MsixConfig(), version: "1.2.3", description: "Edits photos");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        var manifest = ReadManifest(result.Value);
        var identity = Element(manifest, "Identity");
        Assert.Equal("PhotoEditor", identity.Attribute("Name")!.Value);
        Assert.Equal("1.2.3.0", identity.Attribute("Version")!.Value);
        Assert.Equal("x64", identity.Attribute("ProcessorArchitecture")!.Value);
        Assert.Equal("Photo Editor", Element(manifest, "DisplayName").Value);
        Assert.Equal("Contoso", Element(manifest, "PublisherDisplayName").Value);
        Assert.Equal("PhotoEditor.exe", Element(manifest, "Application").Attribute("Executable")!.Value);
        Assert.Equal("Edits photos", Element(manifest, "VisualElements").Attribute("Description")!.Value);
    }

    [Fact]
    public async Task Manifest_declares_the_configured_languages_in_order()
    {
        var result = await Generate(new MsixConfig { Languages = ["es-ES", "en-US"] });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(["es-ES", "en-US"], Languages(result.Value));
    }

    [Fact]
    public async Task Without_languages_the_manifest_declares_english()
    {
        var result = await Generate(new MsixConfig());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(["en-US"], Languages(result.Value));
    }

    private IEnumerable<string> Languages(GeneratedPackage package) =>
        ReadManifest(package).Descendants()
            .Where(element => element.Name.LocalName == "Resource")
            .Select(element => element.Attribute("Language")!.Value);

    [Fact]
    public async Task Without_certificate_the_package_is_unsigned_and_its_publisher_says_so()
    {
        var result = await Generate(new MsixConfig());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Null(ReadEntry(result.Value, "AppxSignature.p7x"));
        Assert.Equal($"CN=Contoso, {UnsignedPublisherField}", Publisher(result.Value));
    }

    [Fact]
    public async Task With_a_certificate_the_package_is_signed_by_its_publisher()
    {
        var result = await Generate(new MsixConfig { Signing = Signing() });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(CertificateSubject, Publisher(result.Value));
        var cms = new SignedCms();
        cms.Decode(ReadEntry(result.Value, "AppxSignature.p7x")![4..]);
        cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(CertificateSubject, cms.SignerInfos[0].Certificate!.Subject);
    }

    [Fact]
    public async Task Publisher_other_than_the_one_of_the_certificate_is_rejected()
    {
        var result = await Generate(new MsixConfig { Publisher = "CN=Somebody Else", Signing = Signing() });

        Assert.True(result.IsFailure);
        Assert.Contains(CertificateSubject, result.Error);
    }

    [Fact]
    public async Task Wrong_certificate_password_is_an_error()
    {
        var signing = Signing();
        signing.Password = new ValueSourceConfig { From = "literal", Value = "wrong" };

        var result = await Generate(new MsixConfig { Signing = signing });

        Assert.True(result.IsFailure);
        Assert.Contains("MSIX signing", result.Error);
    }

    [Fact]
    public async Task Store_package_has_the_identity_of_partner_center_and_no_signature()
    {
        var result = await Generate(StoreConfig());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.EndsWith("-store.msix", result.Value.FileName);
        Assert.Null(ReadEntry(result.Value, "AppxSignature.p7x"));
        var manifest = ReadManifest(result.Value);
        Assert.Equal("12345Contoso.PhotoEditor", Element(manifest, "Identity").Attribute("Name")!.Value);
        Assert.Equal("CN=0A1B2C3D-0000-0000-0000-000000000000", Publisher(result.Value));
        Assert.Equal("Contoso Apps", Element(manifest, "PublisherDisplayName").Value);
    }

    [Fact]
    public async Task Store_package_needs_the_identity_of_partner_center()
    {
        var result = await Generate(new MsixConfig { Store = true, Publisher = "CN=X" });

        Assert.True(result.IsFailure);
        Assert.Contains("'msix.identityName', 'msix.publisherDisplayName'", result.Error);
    }

    [Fact]
    public async Task Store_package_cannot_be_signed()
    {
        var config = StoreConfig();
        config.Signing = Signing();

        var result = await Generate(config);

        Assert.True(result.IsFailure);
        Assert.Contains("the Store signs it", result.Error);
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("1.2.3.4")]
    public async Task Versions_the_Store_does_not_accept_are_rejected(string version)
    {
        Assert.True((await Generate(StoreConfig(), version)).IsFailure);
        Assert.True((await Generate(new MsixConfig(), version)).IsSuccess);
    }

    [Theory]
    [InlineData("1.2.3-beta.1+build.5", "1.2.3.0")]
    [InlineData("1.2", "1.2.0.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    public async Task Version_has_four_numbers(string version, string expected)
    {
        var result = await Generate(new MsixConfig(), version);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(expected, Element(ReadManifest(result.Value), "Identity").Attribute("Version")!.Value);
    }

    [Theory]
    [InlineData("1.2.70000")]
    [InlineData("1.2.3.4.5")]
    public async Task Version_that_does_not_fit_is_rejected(string version)
    {
        var result = await Generate(new MsixConfig(), version);

        Assert.True(result.IsFailure);
        Assert.Contains(version, result.Error);
    }

    [Fact]
    public async Task Invalid_identity_name_is_rejected()
    {
        var result = await Generate(new MsixConfig { IdentityName = "Photo Editor" });

        Assert.True(result.IsFailure);
        Assert.Contains("'msix.identityName'", result.Error);
    }

    [Fact]
    public async Task Published_project_without_the_executable_is_rejected()
    {
        var result = await Generate(new MsixConfig(), executable: "Other.exe");

        Assert.True(result.IsFailure);
        Assert.Contains("PhotoEditor.exe", result.Error);
    }

    [Fact]
    public async Task Images_the_manifest_names_are_in_the_package()
    {
        var result = await Generate(new MsixConfig());

        var manifest = ReadManifest(result.Value);
        var images = manifest.Descendants().Attributes()
            .Where(attribute => attribute.Value.EndsWith(".png"))
            .Select(attribute => attribute.Value)
            .Append(Element(manifest, "Logo").Value)
            .ToList();
        Assert.NotEmpty(images);
        Assert.All(images, image => Assert.NotNull(ReadEntry(result.Value, image.Replace('\\', '/'))));
    }

    [Fact]
    public void Factory_gives_the_format_its_msix_configuration_only_when_it_is_msix()
    {
        var factory = new PackageGeneratorFactory(command: null);

        var msix = factory.GetGenerator(new PackageFormatConfig { Type = "msix", Msix = StoreConfig() }, Maybe.None);
        var zip = factory.GetGenerator(new PackageFormatConfig { Type = "windows-zip", Msix = StoreConfig() }, Maybe.None);

        Assert.IsType<MsixGenerator>(msix.Value);
        Assert.True(zip.IsFailure);
        Assert.Contains("'msix' is only supported by the msix format", zip.Error);
    }

    [Fact]
    public void Android_signing_on_an_msix_format_points_to_the_right_section()
    {
        var result = new PackageGeneratorFactory(command: null)
            .GetGenerator(new PackageFormatConfig { Type = "msix", Signing = new AndroidSigningConfig() }, Maybe.None);

        Assert.True(result.IsFailure);
        Assert.Contains("'msix.signing'", result.Error);
    }

    [Fact]
    public async Task Configuration_is_read_from_yaml()
    {
        var path = IOPath.Combine(directory, "deployer.yaml");
        await File.WriteAllTextAsync(path, """
            github:
              enabled: true
              packages:
                - project: App.csproj
                  formats:
                    - type: msix
                      arch: [x64]
                      msix:
                        identityName: Contoso.PhotoEditor
                        signing:
                          certificate: { from: env, name: MSIX_CERTIFICATE, encoding: base64 }
                          password: { from: secret, key: msix_password }
                          timestampUrl: none
                    - type: msix
                      arch: [x64]
                      msix:
                        store: true
                        publisher: CN=0A1B2C3D
                        publisherDisplayName: Contoso Apps
            """);

        var result = new ConfigReader().Read(path);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        var formats = result.Value.GitHub!.Packages.Single().Formats;
        Assert.Equal("Contoso.PhotoEditor", formats[0].Msix!.IdentityName);
        Assert.Equal("MSIX_CERTIFICATE", formats[0].Msix!.Signing!.Certificate!.Name);
        Assert.Equal("msix_password", formats[0].Msix!.Signing!.Password!.Key);
        Assert.Equal("none", formats[0].Msix!.Signing!.TimestampUrl);
        Assert.True(formats[1].Msix!.Store);
        Assert.Equal("CN=0A1B2C3D", formats[1].Msix!.Publisher);
        Assert.Equal("Contoso Apps", formats[1].Msix!.PublisherDisplayName);
    }

    private static MsixConfig StoreConfig() => new()
    {
        Store = true,
        IdentityName = "12345Contoso.PhotoEditor",
        Publisher = "CN=0A1B2C3D-0000-0000-0000-000000000000",
        PublisherDisplayName = "Contoso Apps"
    };

    private MsixSigningConfig Signing()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(CertificateSubject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var path = IOPath.Combine(directory, "test.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, "secret"));

        return new MsixSigningConfig
        {
            Certificate = new KeystoreSourceConfig { From = "file", Path = path },
            Password = new ValueSourceConfig { From = "literal", Value = "secret" },
            TimestampUrl = "none"
        };
    }

    private async Task<Result<GeneratedPackage>> Generate(
        MsixConfig config,
        string version = "1.0.0",
        string? description = null,
        string executable = "PhotoEditor.exe")
    {
        var projectPath = IOPath.Combine(directory, "PhotoEditor.csproj");
        await File.WriteAllTextAsync(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var applicationInfo = ApplicationInfoTestFactory.Create(
            projectPath, "PhotoEditor", "Photo Editor", version, company: "Contoso", description: description);
        var published = new RootContainer(
            [new Resource(executable, ByteSource.FromBytes([1, 2, 3]))],
            Enumerable.Empty<INamedContainer>());

        return await new MsixGenerator(config).GenerateFromPublishedProject(
            published,
            ProjectPackagingContext.FromProject(projectPath, Log.Logger).Value,
            projectPath,
            Architecture.X64,
            applicationInfo,
            directory,
            Log.Logger);
    }

    private string Publisher(GeneratedPackage package) => Element(ReadManifest(package), "Identity").Attribute("Publisher")!.Value;

    private static XElement Element(XDocument manifest, string name) =>
        manifest.Descendants().First(element => element.Name.LocalName == name);

    private XDocument ReadManifest(GeneratedPackage package) =>
        XDocument.Load(new MemoryStream(ReadEntry(package, "AppxManifest.xml")!));

    private byte[]? ReadEntry(GeneratedPackage package, string name)
    {
        using var archive = ZipFile.OpenRead(IOPath.Combine(directory, package.FileName));
        using var stream = archive.GetEntry(name)?.Open();
        if (stream is null)
        {
            return null;
        }

        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }
}
