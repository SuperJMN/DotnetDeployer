using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Domain;
using Serilog;

namespace DotnetDeployer.Deployment;

/// <summary>
/// Submits updates of applications to the Microsoft Store.
/// </summary>
public interface IMicrosoftStoreDeployer
{
    /// <param name="config">The credentials and how to publish.</param>
    /// <param name="version">The version being deployed.</param>
    /// <param name="packages">The packages with a <see cref="GeneratedPackage.StoreIdentity"/>. The caller disposes them.</param>
    /// <param name="dryRun">Whether to only check what would be submitted.</param>
    /// <param name="configDir">The directory of the repository, to list its changes.</param>
    /// <param name="logger">Receives the progress.</param>
    Task<Result> Deploy(
        MicrosoftStoreConfig config,
        string version,
        IReadOnlyCollection<GeneratedPackage> packages,
        bool dryRun,
        string configDir,
        ILogger logger);
}
