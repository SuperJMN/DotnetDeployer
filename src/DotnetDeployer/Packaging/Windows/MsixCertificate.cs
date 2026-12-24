using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Secrets;
using DotnetDeployer.Configuration.Signing;
using DotnetPackaging.Msix;

namespace DotnetDeployer.Packaging.Windows;

/// <summary>
/// The configured signing certificate, in a temporary file that only lives as long as this object.
/// </summary>
internal sealed class MsixCertificate : IDisposable
{
    private readonly string directory;

    private MsixCertificate(string directory, string subject, SigningOptions signingOptions)
    {
        this.directory = directory;
        Subject = subject;
        SigningOptions = signingOptions;
    }

    public string Subject { get; }

    public SigningOptions SigningOptions { get; }

    public static Result<MsixCertificate> Create(MsixSigningConfig config)
    {
        var secrets = new DefaultSecretsReader();
        var password = config.Password is null
            ? Result.Success("")
            : config.Password.ToValueSource().Bind(new ValueSourceResolver(secrets).Resolve);

        return Result.Success(config.Certificate)
            .Ensure(certificate => certificate is not null, "'certificate' is required.")
            .Bind(certificate => certificate!.ToKeystoreSource())
            .Bind(new KeystoreSourceResolver(secrets).Resolve)
            .Bind(pfx => password.Bind(value => Load(pfx.Bytes, value, config.TimestampUrl)))
            .MapError(error => $"MSIX signing: {error}");
    }

    private static Result<MsixCertificate> Load(byte[] pfx, string password, string? timestampUrl)
    {
        return Result.Try(() =>
            {
                using var certificate = X509CertificateLoader.LoadPkcs12(pfx, password);
                return (certificate.Subject, certificate.HasPrivateKey);
            }, exception => $"The certificate cannot be read: {exception.Message}")
            .Ensure(certificate => certificate.HasPrivateKey, "The certificate has no private key.")
            .MapTry(certificate =>
            {
                var directory = Directory.CreateTempSubdirectory("deployer-msix-").FullName;
                var path = Path.Combine(directory, "certificate.pfx");
                File.WriteAllBytes(path, pfx);
                return new MsixCertificate(directory, certificate.Subject, new SigningOptions
                {
                    PfxPath = path,
                    PfxPassword = password,
                    TimestampUrl = Maybe.From(timestampUrl!)
                });
            }, exception => exception.Message);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup
        }
    }
}
