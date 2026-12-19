using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DotnetDeployer.Tests.Deployment;

/// <summary>
/// A stand-in for the GitHub API on 127.0.0.1: it has no releases, creates the release it is asked for and records
/// the assets uploaded to it.
/// </summary>
internal sealed class FakeGitHubServer : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly Task serving;

    public FakeGitHubServer()
    {
        var port = FreePort();
        Address = new Uri($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add(Address.ToString());
        listener.Start();
        serving = Task.Run(Serve);
    }

    public Uri Address { get; }

    public List<UploadedAsset> Uploads { get; } = [];

    public List<(bool Draft, bool Prerelease, int Uploaded)> ReleaseStates { get; } = [];

    public string? RejectedAsset { get; init; }

    public bool Deleted { get; private set; }

    public List<string> UnexpectedRequests { get; } = [];

    private async Task Serve()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (!listener.IsListening)
            {
                return;
            }

            await Respond(context);
        }
    }

    private async Task Respond(HttpListenerContext context)
    {
        var request = context.Request;
        var path = request.Url!.AbsolutePath;

        if (request.HttpMethod == "GET" && path.Contains("/releases/tags/", StringComparison.Ordinal))
        {
            await Reply(context, HttpStatusCode.NotFound, """{"message":"Not Found"}""");
        }
        else if (request.HttpMethod == "POST" && path.EndsWith("/releases", StringComparison.Ordinal))
        {
            await SaveRelease(context, HttpStatusCode.Created);
        }
        else if (request.HttpMethod == "PATCH" && path.EndsWith("/releases/1", StringComparison.Ordinal))
        {
            await SaveRelease(context, HttpStatusCode.OK);
        }
        else if (request.HttpMethod == "DELETE" && path.EndsWith("/releases/1", StringComparison.Ordinal))
        {
            Deleted = true;
            context.Response.StatusCode = (int)HttpStatusCode.NoContent;
            context.Response.Close();
        }
        else if (request.HttpMethod == "POST" && path.StartsWith("/uploads/", StringComparison.Ordinal))
        {
            using var body = new MemoryStream();
            await request.InputStream.CopyToAsync(body);
            var name = request.QueryString["name"] ?? "";
            if (name == RejectedAsset)
            {
                await Reply(context, HttpStatusCode.BadRequest, """{"message":"upload rejected"}""");
                return;
            }

            lock (Uploads)
            {
                Uploads.Add(new UploadedAsset(name, request.ContentType ?? "", body.ToArray()));
            }

            await Reply(context, HttpStatusCode.Created, $$"""
                {"id":{{Uploads.Count + 1}},"name":"{{name}}","browser_download_url":"{{Address}}download/{{name}}"}
                """);
        }
        else
        {
            lock (UnexpectedRequests)
            {
                UnexpectedRequests.Add($"{request.HttpMethod} {path}");
            }

            await Reply(context, HttpStatusCode.InternalServerError, """{"message":"unexpected"}""");
        }
    }

    private async Task SaveRelease(HttpListenerContext context, HttpStatusCode status)
    {
        using var request = await JsonDocument.ParseAsync(context.Request.InputStream);
        var previous = ReleaseStates.LastOrDefault();
        var draft = request.RootElement.TryGetProperty("draft", out var d) ? d.GetBoolean() : previous.Draft;
        var prerelease = request.RootElement.TryGetProperty("prerelease", out var p) ? p.GetBoolean() : previous.Prerelease;
        ReleaseStates.Add((draft, prerelease, Uploads.Count));
        await Reply(context, status, JsonSerializer.Serialize(new
        {
            id = 1,
            tag_name = "v1.0",
            name = "Release 1.0",
            html_url = $"{Address}release/1",
            upload_url = Address + "uploads/releases/1/assets{?name,label}",
            draft,
            prerelease,
            assets = Array.Empty<object>()
        }));
    }

    private static async Task Reply(HttpListenerContext context, HttpStatusCode status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        context.Response.StatusCode = (int)status;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose()
    {
        listener.Stop();
        listener.Close();
        serving.Wait(TimeSpan.FromSeconds(5));
    }
}

internal sealed record UploadedAsset(string Name, string ContentType, byte[] Content)
{
    public string Text => Encoding.UTF8.GetString(Content);
}
