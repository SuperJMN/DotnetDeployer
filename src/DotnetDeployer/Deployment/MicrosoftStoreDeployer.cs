using System.IO.Compression;
using System.Text.Json.Nodes;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Secrets;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Domain;
using DotnetDeployer.Orchestration;
using DotnetDeployer.Versioning;
using Serilog;
using Zafiro.Commands;
using Zafiro.DivineBytes;
using ICommand = Zafiro.Commands.ICommand;
using IOPath = System.IO.Path;

namespace DotnetDeployer.Deployment;

/// <summary>
/// Submits updates to the Microsoft Store. Each submission starts as a copy of the published one, so the listing, the
/// price and the rest of the settings of the application stay as they are in Partner Center.
/// </summary>
public class MicrosoftStoreDeployer : IMicrosoftStoreDeployer
{
    private const int MaxReleaseNotesLength = 1500;
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollingTimeout = TimeSpan.FromMinutes(30);

    private static readonly HashSet<string> InProgress = new(StringComparer.OrdinalIgnoreCase)
    {
        "CommitStarted", "PreProcessing", "Certification", "Release", "PendingPublication", "Publishing"
    };

    private readonly ChangelogService changelog;
    private readonly IPhaseReporter phases;
    private readonly Func<HttpMessageHandler> createHandler;
    private readonly Func<TimeSpan, Task> delay;

    public MicrosoftStoreDeployer(ICommand? command = null, IPhaseReporter? phaseReporter = null)
        : this(command, phaseReporter, () => new HttpClientHandler(), Task.Delay)
    {
    }

    internal MicrosoftStoreDeployer(ICommand? command, IPhaseReporter? phaseReporter, Func<HttpMessageHandler> createHandler, Func<TimeSpan, Task> delay)
    {
        changelog = new ChangelogService(command ?? new Command(Maybe<ILogger>.None));
        phases = phaseReporter ?? NullPhaseReporter.Instance;
        this.createHandler = createHandler;
        this.delay = delay;
    }

    public async Task<Result> Deploy(
        MicrosoftStoreConfig config,
        string version,
        IReadOnlyCollection<GeneratedPackage> packages,
        bool dryRun,
        string configDir,
        ILogger logger)
    {
        var credentials = ResolveCredentials(config);
        if (credentials.IsFailure)
        {
            if (!dryRun)
            {
                return Result.Failure(credentials.Error);
            }

            logger.Warning("[DRY-RUN] The Microsoft Store is not checked: {Error}", credentials.Error);
            foreach (var package in packages)
            {
                logger.Information("[DRY-RUN] Would submit to the Microsoft Store: {FileName}", package.FileName);
            }

            return Result.Success();
        }

        return await Result.Try(async () =>
        {
            using var http = new HttpClient(createHandler()) { Timeout = TimeSpan.FromMinutes(5) };
            var (tenantId, clientId, clientSecret) = credentials.Value;
            var client = await MicrosoftStoreClient.SignIn(http, tenantId, clientId, clientSecret);
            var applications = await client.GetApplications();

            var errors = new List<string>();
            foreach (var group in packages.GroupBy(package => package.StoreIdentity.Value.Name))
            {
                var submission = await Result.Try(() => Submit(client, applications, group.Key, group.ToList(), config, version, dryRun, configDir, logger), exception => exception.Message);
                if (submission.IsFailure)
                {
                    errors.Add($"{group.Key}: {submission.Error}");
                }
            }

            return errors;
        }, exception => exception.Message)
            .Bind(errors => Result.SuccessIf(errors.Count == 0, string.Join("; ", errors)));
    }

    private async Task Submit(
        MicrosoftStoreClient client,
        IReadOnlyList<JsonNode> applications,
        string identityName,
        IReadOnlyList<GeneratedPackage> packages,
        MicrosoftStoreConfig config,
        string version,
        bool dryRun,
        string configDir,
        ILogger logger)
    {
        var application = applications.FirstOrDefault(candidate => string.Equals(Text(candidate, "packageIdentityName"), identityName, StringComparison.OrdinalIgnoreCase))
                          ?? throw new InvalidOperationException("The account has no application with this identity name. Check 'msix.identityName' and the tenant.");
        var applicationId = Text(application, "id")!;
        var publishedId = Text(application["lastPublishedApplicationSubmission"], "id")
                          ?? throw new InvalidOperationException("The application has not been published yet. Microsoft requires the first submission to be made by hand in Partner Center; DotnetDeployer submits the updates that follow.");

        if (Contains(await client.GetSubmission(applicationId, publishedId), packages))
        {
            logger.Information("{Name} {Version} is already in the Microsoft Store", identityName, version);
            return;
        }

        var pendingId = Text(application["pendingApplicationSubmission"], "id");
        if (pendingId is not null)
        {
            var pending = await client.GetSubmission(applicationId, pendingId);
            var status = Text(pending, "status") ?? "";
            if (InProgress.Contains(status))
            {
                if (Contains(pending, packages))
                {
                    logger.Information("{Name} {Version} was already submitted to the Microsoft Store ({Status})", identityName, version, status);
                }
                else
                {
                    logger.Warning("{Name} {Version} was NOT submitted: the Microsoft Store accepts one submission at a time and the previous one is not finished ({Status}). Deploy again when it is", identityName, version, status);
                }

                return;
            }

            // Only the API leaves packages waiting for their upload. Anything else can be the work of a person.
            if (!Packages(pending).Any(package => HasStatus(package, "PendingUpload")))
            {
                throw new InvalidOperationException($"There is an unfinished submission in Partner Center ({status}). Submit it or delete it there, and deploy again.");
            }
        }

        if (dryRun)
        {
            foreach (var package in packages)
            {
                logger.Information("[DRY-RUN] Would submit to the Microsoft Store: {FileName}", package.FileName);
            }

            return;
        }

        if (pendingId is not null)
        {
            logger.Information("Deleting the submission that a previous deployment left unfinished");
            await client.DeleteSubmission(applicationId, pendingId);
        }

        var releaseNotes = config.ReleaseNotes ? await GetReleaseNotes(configDir, version, logger) : Maybe<string>.None;
        var submissionId = await Prepare(client, applicationId, packages, config, releaseNotes, logger);
        await Commit(client, applicationId, submissionId, identityName, version, config, logger);
    }

    private async Task<string> Prepare(
        MicrosoftStoreClient client,
        string applicationId,
        IReadOnlyList<GeneratedPackage> packages,
        MicrosoftStoreConfig config,
        Maybe<string> releaseNotes,
        ILogger logger)
    {
        var submission = await client.CreateSubmission(applicationId);
        var submissionId = Text(submission, "id")!;
        try
        {
            ReplacePackages(submission, packages, logger);
            submission["targetPublishMode"] = config.AutoPublish ? "Immediate" : "Manual";
            releaseNotes.Tap(notes => SetReleaseNotes(submission, notes));
            await client.UpdateSubmission(applicationId, submissionId, submission);

            using var phase = phases.BeginPhase("microsoft.store.upload", ("app", applicationId));
            await Upload(client, Text(submission, "fileUploadUrl")!, packages, logger);
            return submissionId;
        }
        catch (Exception)
        {
            await DeleteSafely(client, applicationId, submissionId, logger);
            throw;
        }
    }

    private async Task Commit(
        MicrosoftStoreClient client,
        string applicationId,
        string submissionId,
        string identityName,
        string version,
        MicrosoftStoreConfig config,
        ILogger logger)
    {
        using var phase = phases.BeginPhase("microsoft.store.commit", ("app", applicationId));
        await client.CommitSubmission(applicationId, submissionId);
        logger.Information("Waiting for the Microsoft Store to accept the submission...");

        for (var waited = TimeSpan.Zero; waited < PollingTimeout; waited += PollingInterval)
        {
            await delay(PollingInterval);

            JsonNode response;
            try
            {
                response = await client.GetStatus(applicationId, submissionId);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                logger.Debug("The status of the submission is not available: {Error}", exception.Message);
                continue;
            }

            var status = Text(response, "status") ?? "";
            if (status.EndsWith("Failed", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "Canceled", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"The Microsoft Store rejected the submission ({status}). {string.Join(" ", Details(response, "errors"))}".TrimEnd());
            }

            if (status is "" or "None" or "PendingCommit" or "CommitStarted")
            {
                continue;
            }

            foreach (var warning in Details(response, "warnings"))
            {
                logger.Warning("Microsoft Store: {Warning}", warning);
            }

            logger.Information(
                config.AutoPublish
                    ? "{Name} {Version} submitted to the Microsoft Store. It will be published when Microsoft certifies it"
                    : "{Name} {Version} submitted to the Microsoft Store. When Microsoft certifies it, publish it in Partner Center",
                identityName, version);
            return;
        }

        logger.Warning("{Name} {Version} was sent to the Microsoft Store, which is still processing it. Check the result in Partner Center", identityName, version);
    }

    /// <summary>
    /// The new packages take the place of those for the same architectures and of bundles, which cover several.
    /// </summary>
    private static void ReplacePackages(JsonNode submission, IReadOnlyList<GeneratedPackage> packages, ILogger logger)
    {
        foreach (var existing in Packages(submission))
        {
            var fileName = Text(existing, "fileName") ?? "";
            if (IsBundle(fileName) || packages.Any(package => IsFor(existing, package)))
            {
                existing["fileStatus"] = "PendingDelete";
            }
            else
            {
                logger.Information("The Microsoft Store keeps {FileName}, for an architecture that is not deployed now", fileName);
            }
        }

        if (submission["applicationPackages"] is not JsonArray all)
        {
            submission["applicationPackages"] = all = [];
        }

        foreach (var package in packages)
        {
            all.Add((JsonNode)new JsonObject
            {
                ["fileName"] = package.FileName,
                ["fileStatus"] = "PendingUpload",
                ["minimumDirectXVersion"] = "None",
                ["minimumSystemRam"] = "None"
            });
        }
    }

    private static void SetReleaseNotes(JsonNode submission, string notes)
    {
        foreach (var listing in submission["listings"]?.AsObject().Select(entry => entry.Value) ?? [])
        {
            if (listing?["baseListing"] is JsonObject baseListing)
            {
                baseListing["releaseNotes"] = notes;
            }
        }
    }

    private async Task<Maybe<string>> GetReleaseNotes(string configDir, string version, ILogger logger)
    {
        var changes = await changelog.GetChanges(configDir, version, logger);
        if (changes.IsFailure)
        {
            logger.Warning("The Microsoft Store keeps its release notes, because the changes cannot be listed: {Error}", changes.Error);
            return Maybe<string>.None;
        }

        var notes = new List<string>();
        var length = 0;
        foreach (var line in changes.Value.Select(change => $"- {change}"))
        {
            length += line.Length + 1;
            if (length > MaxReleaseNotesLength)
            {
                break;
            }

            notes.Add(line);
        }

        return notes.Count == 0 ? Maybe<string>.None : string.Join('\n', notes);
    }

    private static async Task Upload(MicrosoftStoreClient client, string uploadUrl, IReadOnlyList<GeneratedPackage> packages, ILogger logger)
    {
        await using var archiveFile = new FileStream(
            IOPath.Combine(IOPath.GetTempPath(), $"deployer-store-{Guid.NewGuid():N}.zip"),
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose
            });

        using (var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var package in packages)
            {
                logger.Information("Uploading {FileName} to the Microsoft Store", package.FileName);
                await using var entry = archive.CreateEntry(package.FileName, CompressionLevel.NoCompression).Open();
                var written = await package.Content.WriteTo(entry);
                if (written.IsFailure)
                {
                    throw new InvalidOperationException($"Unable to read '{package.FileName}': {written.Error}");
                }
            }
        }

        archiveFile.Position = 0;
        await client.Upload(uploadUrl, archiveFile);
    }

    private static async Task DeleteSafely(MicrosoftStoreClient client, string applicationId, string submissionId, ILogger logger)
    {
        try
        {
            await client.DeleteSubmission(applicationId, submissionId);
        }
        catch (Exception exception)
        {
            logger.Warning("The unfinished submission could not be deleted; the next deployment will try again: {Error}", exception.Message);
        }
    }

    private static Result<(string TenantId, string ClientId, string ClientSecret)> ResolveCredentials(MicrosoftStoreConfig config)
    {
        var resolver = new ValueSourceResolver(new DefaultSecretsReader());

        return Resolve("tenantId", config.TenantId)
            .Bind(tenantId => Resolve("clientId", config.ClientId)
                .Bind(clientId => Resolve("clientSecret", config.ClientSecret)
                    .Map(clientSecret => (tenantId, clientId, clientSecret))));

        Result<string> Resolve(string name, ValueSourceConfig? source) => source is null
            ? Result.Failure<string>($"'microsoftStore.{name}' is not configured.")
            : source.ToValueSource().Bind(resolver.Resolve).MapError(error => $"Failed to resolve 'microsoftStore.{name}': {error}");
    }

    private static bool Contains(JsonNode submission, IEnumerable<GeneratedPackage> packages) =>
        packages.All(package => Packages(submission).Any(existing =>
            !HasStatus(existing, "PendingDelete")
            && IsFor(existing, package)
            && Text(existing, "version") == package.StoreIdentity.Value.Version));

    private static bool IsFor(JsonNode existing, GeneratedPackage package) =>
        string.Equals(Text(existing, "architecture"), package.Architecture.ToRidSuffix(), StringComparison.OrdinalIgnoreCase);

    private static bool IsBundle(string fileName) =>
        IOPath.GetExtension(fileName).ToLowerInvariant() is ".msixbundle" or ".appxbundle" or ".msixupload" or ".appxupload";

    private static bool HasStatus(JsonNode package, string status) =>
        string.Equals(Text(package, "fileStatus"), status, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<JsonNode> Packages(JsonNode submission) =>
        (submission["applicationPackages"] as JsonArray ?? []).OfType<JsonNode>().ToList();

    private static IEnumerable<string> Details(JsonNode response, string kind) =>
        (response["statusDetails"]?[kind] as JsonArray ?? [])
        .Select(detail => $"{Text(detail, "code")}: {Text(detail, "details")}");

    private static string? Text(JsonNode? node, string property) => node?[property]?.ToString() is { Length: > 0 } value ? value : null;
}
