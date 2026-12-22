using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HisaWarehouse.Services;

/// <summary>
/// Windows desktop polling lifecycle. Only private text messages are routed.
/// The encrypted ledger contains message identifiers only, never chat content.
/// </summary>
public sealed class ZaloBotPollingService : IAsyncDisposable
{
    private readonly ZaloBotClient _client;
    private readonly ZaloBotCommandRouter _router;
    private readonly ZaloBotAccessPolicy _access;
    private readonly Func<InventoryState?> _stateProvider;
    private readonly ZaloBotUpdateLedger _ledger;
    private readonly CancellationTokenSource _stop = new();
    private Task? _worker;

    public event EventHandler<string>? StatusChanged;
    public bool IsRunning => _worker is { IsCompleted: false };

    public ZaloBotPollingService(
        ZaloBotClient client,
        ZaloBotCommandRouter router,
        ZaloBotAccessPolicy access,
        Func<InventoryState?> stateProvider,
        ZaloBotUpdateLedger? ledger = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _stateProvider = stateProvider ?? throw new ArgumentNullException(nameof(stateProvider));
        _ledger = ledger ?? new ZaloBotUpdateLedger();
    }

    public async Task<JsonElement> VerifyConnectionAsync(CancellationToken cancellationToken = default) =>
        await _client.GetMeAsync(cancellationToken).ConfigureAwait(false);

    public void Start()
    {
        if (IsRunning) return;
        if (_worker is not null) throw new ObjectDisposedException(nameof(ZaloBotPollingService));
        StatusChanged?.Invoke(this, "Đang kết nối Zalo Bot…");
        _worker = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        if (_worker is not null)
        {
            try { await _worker.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        StatusChanged?.Invoke(this, "Đã dừng polling.");
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        StatusChanged?.Invoke(this, "Zalo Bot đang polling (private chat).");
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var updates = await _client.GetUpdatesAsync(cancellationToken).ConfigureAwait(false);
                foreach (var update in updates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var key = update.ChatId + ":" + update.MessageId;
                    if (_ledger.Contains(key)) continue;

                    if (!string.Equals(update.ChatType, "PRIVATE", StringComparison.OrdinalIgnoreCase))
                    {
                        _ledger.MarkProcessed(key);
                        continue;
                    }

                    var state = _stateProvider();
                    var reply = state is null
                        ? "Kho-VT chưa nạp kho.xlsx. Vui lòng mở ứng dụng và chọn workbook chính trước khi tra cứu."
                        : await _router.HandleAsync(update.SenderId, update.Text, state, update.ChatType, cancellationToken)
                            .ConfigureAwait(false);

                    await _client.SendMessageAsync(update.ChatId, reply, cancellationToken).ConfigureAwait(false);
                    _ledger.MarkProcessed(key);
                }

                if (updates.Count == 0)
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Do not log request URLs, tokens, chat text or API response bodies.
                StatusChanged?.Invoke(this, "Zalo Bot mất kết nối tạm thời; sẽ thử lại sau 5 giây.");
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
        }
        StatusChanged?.Invoke(this, "Polling đã kết thúc.");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _client.Dispose();
        _stop.Dispose();
    }
}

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
