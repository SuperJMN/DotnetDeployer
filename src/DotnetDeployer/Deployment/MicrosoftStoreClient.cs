using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace DotnetDeployer.Deployment;

/// <summary>
/// The Microsoft Store submission API. Submissions stay as JSON because an update has to send back everything it received.
/// See https://learn.microsoft.com/windows/uwp/monetize/create-and-manage-submissions-using-windows-store-services
/// </summary>
internal sealed class MicrosoftStoreClient
{
    private const string Resource = "https://manage.devcenter.microsoft.com";
    private const string Root = Resource + "/v1.0/my/";
    private const int MaxErrorLength = 1000;
    private const int UploadAttempts = 3;

    // The largest block that every version of the storage service accepts
    private const int BlockSize = 4 * 1024 * 1024;

    private readonly HttpClient http;
    private readonly string token;

    private MicrosoftStoreClient(HttpClient http, string token)
    {
        this.http = http;
        this.token = token;
    }

    public static async Task<MicrosoftStoreClient> SignIn(HttpClient http, string tenantId, string clientId, string clientSecret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenantId)}/oauth2/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["resource"] = Resource
            })
        };

        var response = await Send(http, request, "sign in to Microsoft Entra");
        return new MicrosoftStoreClient(http, response["access_token"]!.GetValue<string>());
    }

    public async Task<IReadOnlyList<JsonNode>> GetApplications()
    {
        var applications = new List<JsonNode>();
        var next = "applications?top=100";
        while (!string.IsNullOrEmpty(next))
        {
            var page = await Call(HttpMethod.Get, next, "list the applications of the account");
            applications.AddRange((page["value"]?.AsArray() ?? []).OfType<JsonNode>());
            next = page["@nextLink"]?.GetValue<string>();
        }

        return applications;
    }

    public Task<JsonNode> GetSubmission(string applicationId, string submissionId) =>
        Call(HttpMethod.Get, Submission(applicationId, submissionId), "read a submission");

    public Task<JsonNode> GetStatus(string applicationId, string submissionId) =>
        Call(HttpMethod.Get, $"{Submission(applicationId, submissionId)}/status", "read the status of the submission");

    /// <summary>
    /// Creates a submission that starts as a copy of the last published one.
    /// </summary>
    public Task<JsonNode> CreateSubmission(string applicationId) =>
        Call(HttpMethod.Post, $"applications/{applicationId}/submissions", "create a submission");

    public Task UpdateSubmission(string applicationId, string submissionId, JsonNode submission) =>
        Call(HttpMethod.Put, Submission(applicationId, submissionId), "update the submission", submission);

    public Task CommitSubmission(string applicationId, string submissionId) =>
        Call(HttpMethod.Post, $"{Submission(applicationId, submissionId)}/commit", "commit the submission");

    public Task DeleteSubmission(string applicationId, string submissionId) =>
        Call(HttpMethod.Delete, Submission(applicationId, submissionId), "delete the submission");

    /// <summary>
    /// Uploads the archive with the files of a submission to the address that the submission gives for it.
    /// </summary>
    public async Task Upload(string uploadUrl, Stream archive)
    {
        // The signature in the address can have plus signs, which the storage service would read as spaces
        var address = uploadUrl.Replace("+", "%2B", StringComparison.Ordinal);
        var blockIds = new List<string>();
        var buffer = new byte[BlockSize];

        int count;
        while ((count = await archive.ReadAtLeastAsync(buffer, BlockSize, throwOnEndOfStream: false)) > 0)
        {
            var id = Convert.ToBase64String(Encoding.ASCII.GetBytes(blockIds.Count.ToString("D8")));
            await PutBlob($"{address}&comp=block&blockid={Uri.EscapeDataString(id)}", new ReadOnlyMemory<byte>(buffer, 0, count));
            blockIds.Add(id);
        }

        var blockList = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>{string.Concat(blockIds.Select(id => $"<Latest>{id}</Latest>"))}</BlockList>";
        await PutBlob($"{address}&comp=blocklist", Encoding.UTF8.GetBytes(blockList));
    }

    // Repeating a block or the list of blocks has no effect, so a transient failure can be tried again
    private async Task PutBlob(string address, ReadOnlyMemory<byte> content)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.PutAsync(address, new ReadOnlyMemoryContent(content));
                await EnsureSuccess(response, "upload the packages");
                return;
            }
            catch (Exception exception) when (attempt < UploadAttempts && exception is HttpRequestException or TaskCanceledException)
            {
                // Try again
            }
        }
    }

    private Task<JsonNode> Call(HttpMethod method, string path, string purpose, JsonNode? body = null)
    {
        var request = new HttpRequestMessage(method, Root + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        else if (method == HttpMethod.Post)
        {
            // The API requires a Content-Length, also without content
            request.Content = new ByteArrayContent([]);
        }

        return Send(http, request, purpose);
    }

    private static async Task<JsonNode> Send(HttpClient http, HttpRequestMessage request, string purpose)
    {
        using (request)
        {
            using var response = await http.SendAsync(request);
            await EnsureSuccess(response, purpose);
            var content = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(content) ? new JsonObject() : JsonNode.Parse(content)!;
        }
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, string purpose)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var content = (await response.Content.ReadAsStringAsync()).Trim();
        var detail = content.Length > MaxErrorLength ? content[..MaxErrorLength] : content;
        throw new HttpRequestException($"Unable to {purpose}: {(int)response.StatusCode} {response.ReasonPhrase}. {detail}".TrimEnd(), null, response.StatusCode);
    }

    private static string Submission(string applicationId, string submissionId) => $"applications/{applicationId}/submissions/{submissionId}";
}
