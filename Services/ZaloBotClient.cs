using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HisaWarehouse.Services;

public sealed class ZaloBotClient : IDisposable
{
    private const string ApiRoot = "https://bot-api.zaloplatforms.com";
    private readonly HttpClient _http;
    private readonly string _token;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ZaloBotClient(string token, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 512 ||
            token.Any(char.IsWhiteSpace) || !token.Contains(':'))
            throw new ArgumentException("Bot Token không đúng định dạng.", nameof(token));
        _token = token;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(45);
    }

    public async Task<JsonElement> GetMeAsync(CancellationToken cancellationToken = default) =>
        await CallAsync("getMe", new { }, cancellationToken);

    public async Task<IReadOnlyList<ZaloBotUpdate>> GetUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = await CallAsync("getUpdates", new { timeout = "30" }, cancellationToken);
        var updates = new List<ZaloBotUpdate>();
        if (result.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in result.EnumerateArray())
                if (TryParseUpdate(item, out var update)) updates.Add(update);
        }
        else if (result.ValueKind == JsonValueKind.Object && TryParseUpdate(result, out var update))
            updates.Add(update);
        return updates;
    }

    public async Task SendMessageAsync(string chatId, string message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(chatId)) throw new ArgumentException("Thiếu chat ID.", nameof(chatId));
        var safe = string.IsNullOrWhiteSpace(message) ? "Kho-VT không có nội dung phản hồi." : message;
        foreach (var part in SplitMessage(safe, 1900))
            await CallAsync("sendMessage", new { chat_id = chatId, text = part }, cancellationToken);
    }

    private async Task<JsonElement> CallAsync(string method, object payload, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsJsonAsync($"{ApiRoot}/bot{_token}/{method}", payload, JsonOptions, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Zalo Bot API trả HTTP {(int)response.StatusCode}.");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            var code = root.TryGetProperty("error_code", out var error) ? error.ToString() : "không rõ";
            throw new InvalidOperationException($"Zalo Bot API từ chối yêu cầu (mã {code}).");
        }
        return root.TryGetProperty("result", out var result) ? result.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
    }

    private static bool TryParseUpdate(JsonElement root, out ZaloBotUpdate update)
    {
        update = default!;
        if (!root.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("from", out var from) ||
            !message.TryGetProperty("chat", out var chat)) return false;
        var sender = GetString(from, "id");
        var chatId = GetString(chat, "id");
        var text = GetString(message, "text");
        var messageId = GetString(message, "message_id");
        if (sender.Length == 0 || chatId.Length == 0 || text.Length == 0 || messageId.Length == 0) return false;
        update = new ZaloBotUpdate(
            messageId, sender, chatId, text,
            GetString(message, "message_type"),
            GetString(chat, "chat_type"));
        return true;
    }

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static IEnumerable<string> SplitMessage(string text, int maxLength)
    {
        while (text.Length > maxLength)
        {
            var cut = text.LastIndexOf('\n', maxLength);
            if (cut < maxLength / 2) cut = maxLength;
            yield return text[..cut];
            text = text[cut..].TrimStart('\n');
        }
        if (text.Length > 0) yield return text;
    }

    public void Dispose() => _http.Dispose();
}

public sealed record ZaloBotUpdate(
    string MessageId,
    string SenderId,
    string ChatId,
    string Text,
    string MessageType,
    string ChatType);
