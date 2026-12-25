using DotnetDeployer.Configuration.Signing;
using YamlDotNet.Serialization;

namespace DotnetDeployer.Configuration;

/// <summary>
/// Submission of the MSIX packages with <c>msix.store: true</c> to the Microsoft Store.
/// The credentials are those of a Microsoft Entra application with the Manager role in Partner Center.
/// </summary>
public class MicrosoftStoreConfig
{
    [YamlMember(Alias = "enabled")]
    public bool Enabled { get; set; } = true;

    [YamlMember(Alias = "tenantId")]
    public ValueSourceConfig? TenantId { get; set; }

    [YamlMember(Alias = "clientId")]
    public ValueSourceConfig? ClientId { get; set; }

    [YamlMember(Alias = "clientSecret")]
    public ValueSourceConfig? ClientSecret { get; set; }

    /// <summary>
    /// Whether the Store publishes the update as soon as it is certified, or waits for someone to publish it in Partner Center.
    /// </summary>
    [YamlMember(Alias = "autoPublish")]
    public bool AutoPublish { get; set; } = true;

    /// <summary>
    /// Whether "What's new in this version" lists the commits since the previous tag, or keeps the text it had.
    /// </summary>
    [YamlMember(Alias = "releaseNotes")]
    public bool ReleaseNotes { get; set; } = true;
}
