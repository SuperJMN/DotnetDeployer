using System.IO.Compression;
using System.Text.Json.Nodes;
using CSharpFunctionalExtensions;
using DotnetDeployer.Configuration;
using DotnetDeployer.Configuration.Signing;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using Serilog.Core;
using Zafiro.DivineBytes;
using ICommand = Zafiro.Commands.ICommand;

namespace DotnetDeployer.Tests.Deployment;

public sealed class MicrosoftStoreDeployerTests
{
    private const string Create = "POST /v1.0/my/applications/9APP/submissions";
    private const string Commit = "POST /v1.0/my/applications/9APP/submissions/new/commit";
    private const string DeleteNew = "DELETE /v1.0/my/applications/9APP/submissions/new";
    private const string DeletePending = "DELETE /v1.0/my/applications/9APP/submissions/pending";

    [Fact]
    public async Task Submits_the_packages_in_the_place_of_the_ones_they_update()
    {
        using var store = new FakeMicrosoftStore
        {
            Published = FakeMicrosoftStore.Submission("published", "Published",
                FakeMicrosoftStore.Package("old-x64.msix", "1.0.0.0", "X64"),
                FakeMicrosoftStore.Package("old-x86.msix", "1.0.0.0", "x86"),
                FakeMicrosoftStore.Package("old.msixbundle", "1.0.0.0", "Neutral"))
        };
        var content = new byte[5 * 1024 * 1024];
        Random.Shared.NextBytes(content);

        var result = await Deploy(store, packages: [Package(Architecture.X64, content), Package(Architecture.Arm64)]);

        AssertSuccess(result);
        Assert.Contains(Commit, store.Requests);
        Assert.Equal(
            [
                "old-x64.msix PendingDelete",
                "old-x86.msix Uploaded",
                "old.msixbundle PendingDelete",
                "app-X64-store.msix PendingUpload",
                "app-Arm64-store.msix PendingUpload"
            ],
            store.Updated!["applicationPackages"]!.AsArray().Select(package => $"{package!["fileName"]} {package["fileStatus"]}"));

        using var archive = new ZipArchive(new MemoryStream(store.Archive));
        Assert.Equal(["app-X64-store.msix", "app-Arm64-store.msix"], archive.Entries.Select(entry => entry.FullName));
        using var uploaded = new MemoryStream();
        await using (var entry = archive.Entries[0].Open())
        {
            await entry.CopyToAsync(uploaded);
        }

        Assert.Equal(content, uploaded.ToArray());
        Assert.Equal(2, store.BlockSizes.Count);
        Assert.All(store.BlockSizes, size => Assert.InRange(size, 1, 4 * 1024 * 1024));
    }

    [Fact]
    public async Task Changes_the_release_notes_and_nothing_else_of_the_listings()
    {
        using var store = new FakeMicrosoftStore();

        AssertSuccess(await Deploy(store));

        foreach (var (language, description) in new[] { ("en-us", "Edits photos"), ("es-es", "Edita fotos") })
        {
            var listing = store.Updated!["listings"]![language]!["baseListing"]!;
            Assert.Equal(description, listing["description"]!.GetValue<string>());
            Assert.Equal("- Add filters\n- Fix the export", listing["releaseNotes"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Release_notes_fit_in_the_limit_of_the_Store()
    {
        using var store = new FakeMicrosoftStore();
        var commits = string.Join('\n', Enumerable.Repeat(new string('a', 100), 50));

        AssertSuccess(await Deploy(store, git: Result.Success(commits)));

        var notes = store.Updated!["listings"]!["en-us"]!["baseListing"]!["releaseNotes"]!.GetValue<string>();
        Assert.InRange(notes.Length, 1300, 1500);
        Assert.EndsWith("a", notes);
    }

    [Fact]
    public async Task Keeps_the_release_notes_when_asked_to_or_when_the_changes_are_unknown()
    {
        using var asked = new FakeMicrosoftStore();
        using var unknown = new FakeMicrosoftStore();

        AssertSuccess(await Deploy(asked, config => config.ReleaseNotes = false));
        AssertSuccess(await Deploy(unknown, git: Result.Failure<string>("not a repository")));

        Assert.All([asked, unknown], store =>
            Assert.Equal("Old notes", store.Updated!["listings"]!["en-us"]!["baseListing"]!["releaseNotes"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(true, "Immediate")]
    [InlineData(false, "Manual")]
    public async Task Auto_publish_decides_who_publishes_the_certified_update(bool autoPublish, string mode)
    {
        using var store = new FakeMicrosoftStore();

        AssertSuccess(await Deploy(store, config => config.AutoPublish = autoPublish));

        Assert.Equal(mode, store.Updated!["targetPublishMode"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_version_that_is_already_published_is_not_submitted_again()
    {
        using var store = new FakeMicrosoftStore
        {
            Published = FakeMicrosoftStore.Submission("published", "Published", FakeMicrosoftStore.Package("a.msix", "2.0.0.0", "x64"))
        };

        AssertSuccess(await Deploy(store));

        Assert.DoesNotContain(Create, store.Requests);
    }

    [Theory]
    [InlineData("Certification")]
    [InlineData("PendingPublication")]
    public async Task A_submission_in_progress_is_left_alone(string status)
    {
        using var store = new FakeMicrosoftStore { Pending = FakeMicrosoftStore.Submission("pending", status) };

        AssertSuccess(await Deploy(store));

        Assert.DoesNotContain(Create, store.Requests);
        Assert.DoesNotContain(DeletePending, store.Requests);
    }

    [Fact]
    public async Task A_submission_that_a_deployment_left_unfinished_is_replaced()
    {
        using var store = new FakeMicrosoftStore
        {
            Pending = FakeMicrosoftStore.Submission("pending", "CommitFailed", FakeMicrosoftStore.Package("a.msix", "", "", "PendingUpload"))
        };

        AssertSuccess(await Deploy(store));

        Assert.True(store.Requests.IndexOf(DeletePending) < store.Requests.IndexOf(Create));
        Assert.Contains(DeletePending, store.Requests);
    }

    [Fact]
    public async Task A_draft_that_a_person_left_in_partner_center_is_never_deleted()
    {
        using var store = new FakeMicrosoftStore
        {
            Pending = FakeMicrosoftStore.Submission("pending", "PendingCommit", FakeMicrosoftStore.Package("a.msix", "1.0.0.0", "x64"))
        };

        var result = await Deploy(store);

        AssertFailure("unfinished submission in Partner Center", result);
        Assert.DoesNotContain(DeletePending, store.Requests);
    }

    [Fact]
    public async Task The_first_submission_has_to_be_made_by_hand()
    {
        using var store = new FakeMicrosoftStore { Published = null };

        AssertFailure("first submission", await Deploy(store));
    }

    [Fact]
    public async Task An_identity_that_the_account_does_not_have_is_an_error()
    {
        using var store = new FakeMicrosoftStore();

        AssertFailure("Contoso.Unknown: The account has no application", await Deploy(store, packages: [Package(Architecture.X64, identity: "Contoso.Unknown")]));
    }

    [Fact]
    public async Task A_failed_upload_deletes_the_submission()
    {
        using var store = new FakeMicrosoftStore { RejectsUpload = true };

        var result = await Deploy(store);

        AssertFailure("Unable to upload the packages: 403", result);
        Assert.DoesNotContain("sig=", result.Error);
        Assert.Contains(DeleteNew, store.Requests);
        Assert.DoesNotContain(Commit, store.Requests);
    }

    [Fact]
    public async Task A_rejected_submission_is_an_error_with_its_reason()
    {
        using var store = new FakeMicrosoftStore();
        store.StatusesAfterCommit.Clear();
        store.StatusesAfterCommit.Enqueue("CommitFailed");

        AssertFailure("(CommitFailed). InvalidPackage: The package is wrong", await Deploy(store));
    }

    [Fact]
    public async Task Wrong_credentials_are_an_error_that_does_not_show_them()
    {
        using var store = new FakeMicrosoftStore();

        var result = await Deploy(store, config => config.ClientSecret = ValueSourceConfig.Literal("wrong-secret"));

        AssertFailure("Unable to sign in to Microsoft Entra: 401", result);
        Assert.DoesNotContain("wrong-secret", result.Error);
    }

    [Fact]
    public async Task Dry_run_checks_the_application_and_changes_nothing()
    {
        using var store = new FakeMicrosoftStore();

        AssertSuccess(await Deploy(store, dryRun: true));

        Assert.All(store.Requests.Skip(1), request => Assert.StartsWith("GET ", request));
        AssertFailure("no application", await Deploy(store, dryRun: true, packages: [Package(Architecture.X64, identity: "Contoso.Unknown")]));
    }

    [Fact]
    public async Task Missing_credentials_only_fail_a_real_deployment()
    {
        using var store = new FakeMicrosoftStore();

        AssertSuccess(await Deploy(store, config => config.ClientSecret = null, dryRun: true));
        AssertFailure("'microsoftStore.clientSecret' is not configured", await Deploy(store, config => config.ClientSecret = null));
        Assert.Empty(store.Requests);
    }

    private static Task<Result> Deploy(
        FakeMicrosoftStore store,
        Action<MicrosoftStoreConfig>? configure = null,
        IReadOnlyCollection<GeneratedPackage>? packages = null,
        bool dryRun = false,
        Result<string>? git = null)
    {
        var config = new MicrosoftStoreConfig
        {
            TenantId = ValueSourceConfig.Literal("tenant"),
            ClientId = ValueSourceConfig.Literal("client"),
            ClientSecret = ValueSourceConfig.Literal("secret")
        };
        configure?.Invoke(config);

        var deployer = new MicrosoftStoreDeployer(
            new GitLog(git ?? Result.Success("Add filters\nFix the export")),
            phaseReporter: null,
            () => new UndisposedHandler(store),
            _ => Task.CompletedTask);
        return deployer.Deploy(config, "2.0.0", packages ?? [Package(Architecture.X64)], dryRun, ".", Logger.None);
    }

    private static GeneratedPackage Package(Architecture architecture, byte[]? content = null, string identity = "Contoso.PhotoEditor") => new()
    {
        FileName = $"app-{architecture}-store.msix",
        Type = PackageType.Msix,
        Architecture = architecture,
        Content = ByteSource.FromBytes(content ?? [1, 2, 3]),
        StoreIdentity = new StoreIdentity(identity, "2.0.0.0")
    };

    private static void AssertSuccess(Result result) => Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");

    private static void AssertFailure(string error, Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Contains(error, result.Error, StringComparison.Ordinal);
    }

    // A test can deploy twice to the same store
    private sealed class UndisposedHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing)
        {
        }
    }

    private sealed class GitLog(Result<string> log) : ICommand
    {
        public Task<Result<string>> Execute(string command, string arguments, string workingDirectory = "", Dictionary<string, string>? environmentVariables = null) =>
            Task.FromResult(arguments.Contains(" tag ", StringComparison.Ordinal) ? Result.Success("v1.0.0") : log);
    }
}
