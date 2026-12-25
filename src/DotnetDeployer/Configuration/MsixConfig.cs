using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// Identity and signing of an MSIX package. Everything is optional except for the Microsoft Store.
/// </summary>
public class MsixConfig
{
    /// <summary>
    /// Whether the package is for the Microsoft Store, which assigns the identity and signs the package itself.
    /// </summary>
    [YamlMember(Alias = "store")]
    public bool Store { get; set; }

    /// <summary>
    /// The name that identifies the application in Windows, the same in every version (Package/Identity/Name in Partner Center).
    /// </summary>
    [YamlMember(Alias = "identityName")]
    public string? IdentityName { get; set; }

    /// <summary>
    /// The publisher as a distinguished name (Package/Identity/Publisher in Partner Center). By default, the subject of the certificate.
    /// </summary>
    [YamlMember(Alias = "publisher")]
    public string? Publisher { get; set; }

    /// <summary>
    /// The publisher as users see it (Package/Properties/PublisherDisplayName in Partner Center).
    /// </summary>
    [YamlMember(Alias = "publisherDisplayName")]
    public string? PublisherDisplayName { get; set; }

    /// <summary>
    /// The languages of the application as BCP 47 tags, such as es-ES, with the default one first. By default, en-US.
    /// </summary>
    [YamlMember(Alias = "languages")]
    public List<string>? Languages { get; set; }

    [YamlMember(Alias = "signing")]
    public MsixSigningConfig? Signing { get; set; }
}
