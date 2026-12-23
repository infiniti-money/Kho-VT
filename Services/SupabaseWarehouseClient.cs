using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace HisaWarehouse.Services;

/// <summary>
/// Minimal Supabase Auth + PostgREST client. Uses only the publishable/anon key
/// and the signed-in user's access token. Never accepts or stores service_role keys.
/// </summary>
public sealed class SupabaseWarehouseClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _projectUrl;
    private readonly string _publishableKey;
    private readonly bool _ownsHttp;
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset _expiresAt;

    public SupabaseWarehouseClient(string projectUrl, string publishableKey, HttpClient? httpClient = null)
    {
        if (!Uri.TryCreate(projectUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.Host.EndsWith(".supabase.co", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Project URL phải là HTTPS URL của Supabase.", nameof(projectUrl));
        if (string.IsNullOrWhiteSpace(publishableKey) ||
            publishableKey.Contains("service_role", StringComparison.OrdinalIgnoreCase) ||
            publishableKey.StartsWith("sb_secret_", StringComparison.Ordinal))
            throw new ArgumentException("Chỉ chấp nhận publishable/anon key; tuyệt đối không dùng service_role.", nameof(publishableKey));

        _projectUrl = uri.ToString().TrimEnd('/');
        _publishableKey = publishableKey;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("HISA-KhoVT/0.3");
    }

    public bool IsSignedIn => !string.IsNullOrWhiteSpace(_accessToken);

    public async Task SignInAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            throw new ArgumentException("Cần email và mật khẩu Supabase Auth.");
        using var request = CreateRequest(HttpMethod.Post, "/auth/v1/token?grant_type=password");
        request.Content = JsonContent(new { email, password });
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        _accessToken = root.GetProperty("access_token").GetString();
        _refreshToken = root.GetProperty("refresh_token").GetString();
        _expiresAt = DateTimeOffset.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600);
        if (string.IsNullOrWhiteSpace(_accessToken)) throw new InvalidDataException("Supabase không trả access token.");
    }

    public async Task<string> GetCurrentUserIdAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSessionAsync(cancellationToken);
        using var request = CreateRequest(HttpMethod.Get, "/auth/v1/user");
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("id").GetString()
            ?? throw new InvalidDataException("Supabase Auth không trả user ID.");
    }

    public async Task<JsonObject?> GetMembershipAsync(CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync(cancellationToken);
        var rows = await SelectAsync("warehouse_memberships",
            "select=user_id,role,active&user_id=eq." + Uri.EscapeDataString(userId) + "&limit=1",
            cancellationToken);
        return rows.Count == 0 ? null : rows[0] as JsonObject;
    }

    public async Task<JsonArray> SelectAsync(string table, string query, CancellationToken cancellationToken = default)
    {
        await EnsureSessionAsync(cancellationToken);
        using var request = CreateRequest(HttpMethod.Get, "/rest/v1/" + SafeTable(table) + "?" + query);
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
        return JsonNode.Parse(body) as JsonArray ?? [];
    }

    public async Task<JsonArray> SelectAllAsync(string table, string columns, string orderBy, int pageSize = 1000,
        CancellationToken cancellationToken = default)
    {
        if (pageSize is < 1 or > 5000) throw new ArgumentOutOfRangeException(nameof(pageSize));
        var all = new JsonArray();
        for (var offset = 0; ; offset += pageSize)
        {
            await EnsureSessionAsync(cancellationToken);
            using var request = CreateRequest(HttpMethod.Get,
                "/rest/v1/" + SafeTable(table) + "?select=" + Uri.EscapeDataString(columns) +
                "&order=" + Uri.EscapeDataString(orderBy));
            request.Headers.Range = new RangeHeaderValue(offset, offset + pageSize - 1);
            using var response = await _http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            EnsureSuccess(response.StatusCode, body);
            var page = JsonNode.Parse(body) as JsonArray ?? [];
            foreach (var row in page) all.Add(row?.DeepClone());
            if (page.Count < pageSize) break;
        }
        return all;
    }

    public async Task UpsertAsync(string table, JsonArray rows, string conflictColumns,
        CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0) return;
        await EnsureSessionAsync(cancellationToken);
        using var request = CreateRequest(HttpMethod.Post,
            "/rest/v1/" + SafeTable(table) + "?on_conflict=" + Uri.EscapeDataString(conflictColumns));
        request.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
        request.Content = new StringContent(rows.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
    }

    public async Task<JsonNode?> RpcAsync(string function, JsonObject arguments,
        CancellationToken cancellationToken = default)
    {
        await EnsureSessionAsync(cancellationToken);
        using var request = CreateRequest(HttpMethod.Post, "/rest/v1/rpc/" + SafeTable(function));
        request.Content = new StringContent(arguments.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
        return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
    }

    private async Task EnsureSessionAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_accessToken)) throw new UnauthorizedAccessException("Chưa đăng nhập Supabase.");
        if (_expiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return;
        if (string.IsNullOrWhiteSpace(_refreshToken)) throw new UnauthorizedAccessException("Phiên Supabase hết hạn; cần đăng nhập lại.");
        using var request = CreateRequest(HttpMethod.Post, "/auth/v1/token?grant_type=refresh_token");
        request.Content = JsonContent(new { refresh_token = _refreshToken });
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response.StatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        _accessToken = root.GetProperty("access_token").GetString();
        _refreshToken = root.GetProperty("refresh_token").GetString();
        _expiresAt = DateTimeOffset.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32());
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, _projectUrl + path);
        request.Headers.TryAddWithoutValidation("apikey", _publishableKey);
        if (!string.IsNullOrWhiteSpace(_accessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        return request;
    }

    private static StringContent JsonContent<T>(T value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string SafeTable(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException("Tên bảng/hàm không hợp lệ.");
        return value;
    }

    private static void EnsureSuccess(HttpStatusCode status, string body)
    {
        if ((int)status is >= 200 and < 300) return;
        var message = string.IsNullOrWhiteSpace(body) ? status.ToString() : body;
        throw new HttpRequestException($"Supabase trả {(int)status}: {message}", null, status);
    }

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
