using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;

namespace DareCare.Api.Services;

public sealed class FirebaseCarePush(IHttpClientFactory clients, IConfiguration configuration)
{
    private readonly Lazy<Task<GoogleCredential>> credential = new(async () =>
        (await GoogleCredential.GetApplicationDefaultAsync())
            .CreateScoped("https://www.googleapis.com/auth/firebase.messaging"));

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["Notifications:FirebaseProjectId"]);

    public async Task<bool> SendAsync(string token, Guid notificationId, CancellationToken ct)
    {
        var project = Uri.EscapeDataString(configuration["Notifications:FirebaseProjectId"]!);
        var accessToken = await (await credential.Value.WaitAsync(ct)).UnderlyingCredential
            .GetAccessTokenForRequestAsync(cancellationToken: ct);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://fcm.googleapis.com/v1/projects/{project}/messages:send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        const string title = "DareCare notification";
        const string body = "Open DareCare to see your update.";
        var tag = notificationId.ToString("N");
        request.Content = JsonContent.Create(new
        {
            message = new
            {
                token, notification = new { title, body },
                android = new { notification = new { tag } },
                apns = new { headers = new Dictionary<string, string> { ["apns-collapse-id"] = tag } },
                webpush = new { notification = new { tag } }
            }
        });
        using var client = clients.CreateClient(nameof(FirebaseCarePush));
        using var response = await client.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return true;
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (error.RootElement.TryGetProperty("error", out var status) &&
                status.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array &&
                details.EnumerateArray().Any(d => d.TryGetProperty("errorCode", out var code) &&
                    code.GetString() == "UNREGISTERED"))
                return false;
        }
        throw new HttpRequestException("Firebase notification delivery was rejected.", null, response.StatusCode);
    }
}
