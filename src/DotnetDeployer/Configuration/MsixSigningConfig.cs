using DotnetDeployer.Configuration.Signing;
using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// The certificate that signs an MSIX package.
/// </summary>
public class MsixSigningConfig
{
    /// <summary>
    /// The certificate with its private key, as a PFX (PKCS#12) file.
    /// </summary>
    [YamlMember(Alias = "certificate")]
    public KeystoreSourceConfig? Certificate { get; set; }

    [YamlMember(Alias = "password")]
    public ValueSourceConfig? Password { get; set; }

    /// <summary>
    /// RFC 3161 server that timestamps the signature, or "none". By default, the one of DotnetPackaging.
    /// </summary>
    [YamlMember(Alias = "timestampUrl")]
    public string? TimestampUrl { get; set; }
}
