using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Secrets;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Domain;
using DotnetDeployer.Orchestration;
using Octokit;
using Serilog;
using Zafiro.DivineBytes;
using DeployerReleaseAsset = DotnetDeployer.Domain.ReleaseAsset;

namespace DotnetDeployer.Deployment;

/// <summary>
/// Creates GitHub releases and uploads packages.
/// </summary>
public class GitHubReleaseDeployer : IGitHubReleaseDeployer
{
    private readonly IPhaseReporter phases;
    private readonly Uri apiAddress;

    public GitHubReleaseDeployer(IPhaseReporter? phaseReporter = null) : this(phaseReporter, GitHubClient.GitHubApiUrl)
    {
    }

    /// <param name="phaseReporter">Receives the phases of the deployment.</param>
    /// <param name="apiAddress">The GitHub API to talk to; tests point it to a local server.</param>
    internal GitHubReleaseDeployer(IPhaseReporter? phaseReporter, Uri apiAddress)
    {
        this.phases = phaseReporter ?? NullPhaseReporter.Instance;
        this.apiAddress = apiAddress;
    }

    public async Task<Result> Deploy(
        GitHubConfig config,
        string version,
        IAsyncEnumerable<GeneratedPackage> packages,
        bool dryRun,
        ILogger logger)
    {
        logger.Information("Starting GitHub release deployment for {Owner}/{Repo} v{Version}",
            config.Owner, config.Repo, version);

        return await Result.Try(async () =>
        {
            string? token = null;
            if (config.Token is not null)
            {
                var resolver = new ValueSourceResolver(new DefaultSecretsReader());
                var resolved = config.Token.ToValueSource().Bind(resolver.Resolve);
                if (resolved.IsFailure && !dryRun)
                    throw new InvalidOperationException($"Failed to resolve GitHub token: {resolved.Error}");
                token = resolved.IsSuccess ? resolved.Value : null;
            }
            else if (!dryRun)
            {
                throw new InvalidOperationException("GitHub 'token' is not configured.");
            }

            if (dryRun)
            {
                var dryTagName = $"v{version}";
                logger.Information("[DRY-RUN] Would delete existing release for {Tag} if it exists", dryTagName);
                logger.Information("[DRY-RUN] Would create draft release v{Version}", version);

                await foreach (var package in packages)
                {
                    foreach (var asset in package.ReleaseAssets)
                    {
                        logger.Information("[DRY-RUN] Would upload: {FileName}", asset.FileName);
                    }

                    package.Dispose();
                }

                if (!config.Draft)
                    logger.Information("[DRY-RUN] Would publish release v{Version}", version);

                return;
            }

            var client = new GitHubClient(new ProductHeaderValue("DotnetDeployer"), apiAddress)
            {
                Credentials = new Credentials(token)
            };

            // Keep the release out of update checks until every asset is available.
            var tagName = $"v{version}";
            var releaseRequest = new NewRelease(tagName)
            {
                Name = $"Release {version}",
                Draft = true,
                Prerelease = config.Prerelease,
                GenerateReleaseNotes = true
            };

            await EnsureNoExistingRelease(client, config, tagName, logger);

            logger.Debug("Creating release {Tag}", tagName);
            Release release;
            using (phases.BeginPhase("github.release.create",
                       ("owner", config.Owner ?? ""),
                       ("repo", config.Repo ?? ""),
                       ("tag", tagName)))
            {
                release = await client.Repository.Release.Create(config.Owner, config.Repo, releaseRequest);
            }
            logger.Information("Created draft release: {Url}", release.HtmlUrl);

            // Upload packages as they are generated, tracking count for validation
            var uploadedCount = 0;

            try
            {
                await foreach (var package in packages)
                {
                    try
                    {
                        // A package goes up together with its sidecars, such as the .zsync of an AppImage
                        foreach (var asset in package.ReleaseAssets)
                        {
                            await Upload(client, release, asset, logger);
                            uploadedCount++;
                        }
                    }
                    finally
                    {
                        package.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                await DeleteReleaseSafely(client, config, release, logger);
                throw;
            }

            if (uploadedCount == 0)
            {
                await DeleteReleaseSafely(client, config, release, logger);
                throw new InvalidOperationException("All package generations failed. No assets were uploaded.");
            }

            if (!config.Draft)
            {
                using var publishPhase = phases.BeginPhase("github.release.publish", ("tag", tagName));
                release = await client.Repository.Release.Edit(config.Owner, config.Repo, release.Id,
                    new ReleaseUpdate { Draft = false, Prerelease = config.Prerelease });
            }

            logger.Information("GitHub release completed: {Url} ({Count} asset(s) uploaded)", release.HtmlUrl, uploadedCount);
        });
    }

    private async Task Upload(GitHubClient client, Release release, DeployerReleaseAsset asset, ILogger logger)
    {
        using var uploadPhase = phases.BeginPhase("github.release.upload", ("asset", asset.FileName));
        try
        {
            logger.Information("Uploading {FileName}...", asset.FileName);

            using var ms = new MemoryStream();
            var read = await asset.Content.WriteTo(ms);
            if (read.IsFailure)
                throw new InvalidOperationException($"Failed to read {asset.FileName}: {read.Error}");

            ms.Position = 0;
            uploadPhase.AddEndAttribute("size_bytes", ms.Length);

            var assetUpload = new ReleaseAssetUpload
            {
                FileName = asset.FileName,
                ContentType = asset.ContentType,
                RawData = ms
            };

            var uploaded = await client.Repository.Release.UploadAsset(release, assetUpload);
            logger.Information("Uploaded {FileName}: {Url}", asset.FileName, uploaded.BrowserDownloadUrl);
        }
        catch
        {
            uploadPhase.MarkFailure();
            throw;
        }
    }

    private static async Task EnsureNoExistingRelease(GitHubClient client, GitHubConfig config, string tagName, ILogger logger)
    {
        try
        {
            var existing = await client.Repository.Release.Get(config.Owner, config.Repo, tagName);
            logger.Warning("Release {Tag} already exists (id={Id}). Deleting it before recreating...", tagName, existing.Id);
            await client.Repository.Release.Delete(config.Owner, config.Repo, existing.Id);
            logger.Information("Deleted existing release {Tag}", tagName);
        }
        catch (NotFoundException)
        {
            // No existing release — nothing to do.
        }
    }

    private static async Task DeleteReleaseSafely(GitHubClient client, GitHubConfig config, Release release, ILogger logger)
    {
        try
        {
            logger.Warning("Deleting incomplete draft release {Tag}...", release.TagName);
            await client.Repository.Release.Delete(config.Owner, config.Repo, release.Id);
            logger.Information("Deleted release {Tag}", release.TagName);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Failed to delete incomplete draft release {Tag}. Please delete it manually.", release.TagName);
        }
    }
}
