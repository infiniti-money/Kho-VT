using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HisaWarehouse.Services;

[Flags]
public enum ZaloKhoPermission
{
    None = 0,
    ReadInventory = 1,
    CreateRequest = 2,
    ApproveRequest = 4,
    ReceiveStock = 8,
    IssueStock = 16,
    ManageAccess = 32,
    TrainKnowledge = 64,
    ApproveKnowledge = 128
}

public sealed record ZaloBotUserGrant(string UserId, string DisplayName, ZaloKhoPermission Permissions);

public sealed class ZaloBotSecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HISA-KhoVT-ZaloBot-v1");
    private readonly string _filePath;

    public ZaloBotSecretStore(string? filePath = null)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HISA", "QuanLyKho", "Secure");
        _filePath = filePath ?? Path.Combine(root, "zalo-bot.dpapi");
    }

    public void Save(string botToken, string webhookSecret, IReadOnlyCollection<ZaloBotUserGrant> grants)
    {
        if (string.IsNullOrWhiteSpace(botToken) || !botToken.Contains(':'))
            throw new ArgumentException("Bot Token không hợp lệ.", nameof(botToken));
        if (grants.Any(x => string.IsNullOrWhiteSpace(x.UserId)) ||
            grants.Select(x => x.UserId).Distinct(StringComparer.Ordinal).Count() != grants.Count)
            throw new ArgumentException("Danh sách người dùng Zalo có ID trống hoặc trùng.");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new ZaloBotSecureConfig(botToken, webhookSecret, grants.ToArray()));
        var encrypted = ProtectedData.Protect(payload, Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var temp = _filePath + ".tmp";
        File.WriteAllBytes(temp, encrypted);
        File.Move(temp, _filePath, overwrite: true);
        CryptographicOperations.ZeroMemory(payload);
    }

    public ZaloBotSecureConfig? Load()
    {
        if (!File.Exists(_filePath)) return null;
        var encrypted = File.ReadAllBytes(_filePath);
        var payload = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<ZaloBotSecureConfig>(payload); }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    public void Delete()
    {
        if (File.Exists(_filePath)) File.Delete(_filePath);
    }
}

public sealed record ZaloBotSecureConfig(
    string BotToken,
    string WebhookSecret,
    ZaloBotUserGrant[] Grants);

public sealed class ZaloBotAccessPolicy
{
    private readonly IReadOnlyDictionary<string, ZaloBotUserGrant> _grants;

    public ZaloBotAccessPolicy(IEnumerable<ZaloBotUserGrant> grants)
    {
        _grants = grants.Where(x => !string.IsNullOrWhiteSpace(x.UserId))
            .GroupBy(x => x.UserId, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
    }

    public bool IsAllowed(string userId, ZaloKhoPermission required) =>
        _grants.TryGetValue(userId, out var grant) &&
        required != ZaloKhoPermission.None &&
        (grant.Permissions & required) == required;

    public ZaloKhoPermission PermissionsFor(string userId) =>
        _grants.TryGetValue(userId, out var grant) ? grant.Permissions : ZaloKhoPermission.None;

    public string DisplayNameFor(string userId) =>
        _grants.TryGetValue(userId, out var grant) ? grant.DisplayName : "Người dùng chưa cấp quyền";
}
