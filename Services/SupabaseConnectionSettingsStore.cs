using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HisaWarehouse.Services;

/// <summary>
/// Stores only the project URL and publishable key, encrypted for the current
/// Windows user. Passwords and access/refresh tokens are never persisted here.
/// </summary>
public static class SupabaseConnectionSettingsStore
{
    private const string EntropyText = "HISA-KhoVT-Supabase-Connection-v1";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(EntropyText);

    public sealed record Settings(string ProjectUrl, string PublishableKey);

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HISA", "KhoVT", "supabase.connection");

    public static void Save(Settings settings)
    {
        Validate(settings);
        var plain = JsonSerializer.SerializeToUtf8Bytes(settings);
        var encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        var path = SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            {
                stream.Write(encrypted);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static Settings? Load()
    {
        var path = SettingsPath;
        if (!File.Exists(path)) return null;
        var encrypted = File.ReadAllBytes(path);
        var plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(plain)
                ?? throw new InvalidDataException("Cấu hình Supabase không hợp lệ.");
            Validate(settings);
            return settings;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static void Delete()
    {
        var path = SettingsPath;
        if (File.Exists(path)) File.Delete(path);
    }

    private static void Validate(Settings settings)
    {
        if (!Uri.TryCreate(settings.ProjectUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.EndsWith(".supabase.co", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Project URL phải là HTTPS URL của project Supabase.");
        if (string.IsNullOrWhiteSpace(settings.PublishableKey) ||
            settings.PublishableKey.Contains("service_role", StringComparison.OrdinalIgnoreCase) ||
            settings.PublishableKey.StartsWith("sb_secret_", StringComparison.Ordinal))
            throw new ArgumentException("Chỉ được lưu publishable/anon key; không được dùng secret/service_role key.");
    }
}
