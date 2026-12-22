using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HisaWarehouse.Services;

/// <summary>DPAPI-protected replay ledger; stores bounded chat/message keys only.</summary>
public sealed class ZaloBotUpdateLedger
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HISA-KhoVT-ZaloUpdateLedger-v1");
    private static readonly object Gate = new();
    private readonly string _path;
    private readonly HashSet<string> _processed = new(StringComparer.Ordinal);

    public ZaloBotUpdateLedger(string? path = null)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HISA", "QuanLyKho", "Secure");
        _path = path ?? Path.Combine(root, "zalo-updates.dpapi");
        Load();
    }

    public bool Contains(string key)
    {
        lock (Gate) return _processed.Contains(key);
    }

    public void MarkProcessed(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 256)
            throw new ArgumentException("Update key không hợp lệ.", nameof(key));
        lock (Gate)
        {
            _processed.Add(key);
            while (_processed.Count > 5000)
                _processed.Remove(_processed.First());
            Save();
        }
    }

    private void Load()
    {
        lock (Gate)
        {
            if (!File.Exists(_path)) return;
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var values = JsonSerializer.Deserialize<string[]>(clear) ?? [];
                foreach (var value in values.TakeLast(5000))
                    if (!string.IsNullOrWhiteSpace(value)) _processed.Add(value);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
    }

    private void Save()
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(_processed.ToArray());
        var encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(clear);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
