using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using System.Xml.Linq;

namespace DotnetDeployer.Tests.Deployment;

/// <summary>
/// A stand-in for the Microsoft Store submission API and its storage, with one application.
/// </summary>
internal sealed class FakeMicrosoftStore : HttpMessageHandler
{
    private const string Submissions = "/v1.0/my/applications/9APP/submissions";
    private readonly Dictionary<string, byte[]> blocks = [];

    public JsonObject? Published { get; set; } = Submission("published", "Published", Package("old.msix", "1.0.0.0", "x64"));

    public JsonObject? Pending { get; set; }

    public Queue<string> StatusesAfterCommit { get; } = new(["CommitStarted", "PreProcessing"]);

    public bool RejectsUpload { get; init; }

    public List<string> Requests { get; } = [];

    public JsonNode? Updated { get; private set; }

    public byte[] Archive { get; private set; } = [];

    public List<int> BlockSizes { get; } = [];

    public static JsonObject Submission(string id, string status, params JsonNode[] packages) => new()
    {
        ["id"] = id,
        ["status"] = status,
        ["targetPublishMode"] = "Manual",
        ["applicationPackages"] = new JsonArray(packages),
        ["listings"] = new JsonObject
        {
            ["en-us"] = new JsonObject { ["baseListing"] = new JsonObject { ["description"] = "Edits photos", ["releaseNotes"] = "Old notes" } },
            ["es-es"] = new JsonObject { ["baseListing"] = new JsonObject { ["description"] = "Edita fotos", ["releaseNotes"] = "Notas viejas" } }
        }
    };

    public static JsonNode Package(string fileName, string version, string architecture, string status = "Uploaded") => new JsonObject
    {
        ["fileName"] = fileName,
        ["fileStatus"] = status,
        ["version"] = version,
        ["architecture"] = architecture
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        if (uri.Host == "storage.test")
        {
            return Store(uri, body);
        }

        Requests.Add($"{request.Method} {uri.AbsolutePath}");
        if (uri.Host == "login.microsoftonline.com")
        {
            var form = HttpUtility.ParseQueryString(Encoding.UTF8.GetString(body));
            return form["client_secret"] == "secret" && uri.AbsolutePath == "/tenant/oauth2/token"
                ? Reply(new JsonObject { ["access_token"] = "token" })
                : Reply(new JsonObject { ["error"] = "invalid_client" }, HttpStatusCode.Unauthorized);
        }

        Assert.Equal("Bearer token", request.Headers.Authorization?.ToString());
        return (request.Method.Method, uri.AbsolutePath) switch
        {
            ("GET", "/v1.0/my/applications") => Reply(Applications(uri)),
            ("GET", Submissions + "/published") => Reply(Published!),
            ("GET", Submissions + "/pending") => Reply(Pending!),
            ("DELETE", Submissions + "/pending" or Submissions + "/new") => new HttpResponseMessage(HttpStatusCode.NoContent),
            ("POST", Submissions) => Reply(NewSubmission(), HttpStatusCode.Created),
            ("PUT", Submissions + "/new") => Update(body),
            ("POST", Submissions + "/new/commit") => Reply(new JsonObject { ["status"] = "CommitStarted" }, HttpStatusCode.Accepted),
            ("GET", Submissions + "/new/status") => Reply(new JsonObject
            {
                ["status"] = StatusesAfterCommit.Dequeue(),
                ["statusDetails"] = new JsonObject
                {
                    ["errors"] = new JsonArray(new JsonObject { ["code"] = "InvalidPackage", ["details"] = "The package is wrong" })
                }
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {request.Method} {uri}")
        };
    }

    // The application is in the second page
    private JsonObject Applications(Uri uri)
    {
        if (!uri.Query.Contains("skip", StringComparison.Ordinal))
        {
            return new JsonObject
            {
                ["@nextLink"] = "applications?skip=1&top=1",
                ["value"] = new JsonArray(new JsonObject { ["id"] = "9OTHER", ["packageIdentityName"] = "Contoso.Other" })
            };
        }

        var application = new JsonObject { ["id"] = "9APP", ["packageIdentityName"] = "Contoso.PhotoEditor" };
        if (Published is not null)
        {
            application["lastPublishedApplicationSubmission"] = new JsonObject { ["id"] = "published" };
        }

        if (Pending is not null)
        {
            application["pendingApplicationSubmission"] = new JsonObject { ["id"] = "pending" };
        }

        return new JsonObject { ["value"] = new JsonArray(application) };
    }

    private JsonObject NewSubmission()
    {
        var submission = Published!.DeepClone().AsObject();
        submission["id"] = "new";
        submission["status"] = "PendingCommit";
        submission["fileUploadUrl"] = "https://storage.test/archive?sig=a+b%3D";
        return submission;
    }

    private HttpResponseMessage Update(byte[] body)
    {
        Updated = JsonNode.Parse(body);
        return Reply(Updated!.DeepClone());
    }

    private HttpResponseMessage Store(Uri uri, byte[] body)
    {
        if (RejectsUpload)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var query = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("a+b=", query["sig"]);
        if (query["comp"] == "block")
        {
            blocks[query["blockid"]!] = body;
            BlockSizes.Add(body.Length);
        }
        else
        {
            Archive = XDocument.Parse(Encoding.UTF8.GetString(body)).Root!.Elements().SelectMany(block => blocks[block.Value]).ToArray();
        }

        return new HttpResponseMessage(HttpStatusCode.Created);
    }

    private static HttpResponseMessage Reply(JsonNode content, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(content.ToJsonString(), Encoding.UTF8, "application/json")
    };
}
