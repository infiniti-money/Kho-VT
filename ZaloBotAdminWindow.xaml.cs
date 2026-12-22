using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HisaWarehouse.Services;

namespace HisaWarehouse;

public partial class ZaloBotAdminWindow : Window
{
    private readonly ZaloBotSecretStore _secretStore = new();
    private readonly ZaloBotKnowledgeStore _knowledgeStore = new();
    private readonly ZaloBotLearningService _learning;
    private readonly Func<InventoryState?> _stateProvider;
    private readonly ObservableCollection<ZaloBotUserGrant> _grants = [];
    private ZaloBotSecureConfig? _savedConfig;
    private ZaloBotPollingService? _polling;

    public ZaloBotAdminWindow(Func<InventoryState?> stateProvider)
    {
        _stateProvider = stateProvider ?? throw new ArgumentNullException(nameof(stateProvider));
        _learning = new ZaloBotLearningService(_knowledgeStore);
        InitializeComponent();
        GrantsGrid.ItemsSource = _grants;
        LoadConfig();
        RefreshKnowledge();
        Closed += async (_, _) => await StopPollingAsync();
    }

    private void LoadConfig()
    {
        try
        {
            _savedConfig = _secretStore.Load();
            if (_savedConfig is null)
            {
                ConnectionStatus.Text = "Chưa có cấu hình Bot Token.";
                return;
            }
            _grants.Clear();
            foreach (var grant in _savedConfig.Grants) _grants.Add(grant);
            ConnectionStatus.Text = "Đã nạp cấu hình mã hóa DPAPI. Token được ẩn.";
        }
        catch (Exception ex)
        {
            ConnectionStatus.Text = "Không đọc được cấu hình bảo mật: " + ex.Message;
        }
    }

    private void SaveConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var token = TokenBox.Password.Trim();
            if (string.IsNullOrWhiteSpace(token))
                token = _savedConfig?.BotToken ?? string.Empty;
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("Cần nhập Bot Token trước khi lưu.");

            var webhookSecret = string.IsNullOrWhiteSpace(WebhookSecretBox.Password)
                ? _savedConfig?.WebhookSecret ?? string.Empty
                : WebhookSecretBox.Password;
            _secretStore.Save(token, webhookSecret, _grants.ToArray());
            _savedConfig = new ZaloBotSecureConfig(token, webhookSecret, _grants.ToArray());
            TokenBox.Clear();
            WebhookSecretBox.Clear();
            ConnectionStatus.Text = "Đã lưu cấu hình bằng DPAPI CurrentUser. Token không được hiển thị lại.";
        }
        catch (Exception ex) { ConnectionStatus.Text = "Không thể lưu: " + ex.Message; }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        var token = TokenBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(token)) token = _savedConfig?.BotToken ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            ConnectionStatus.Text = "Nhập Bot Token hoặc lưu cấu hình trước.";
            return;
        }

        try
        {
            ConnectionStatus.Text = "Đang gọi getMe…";
            using var client = new ZaloBotClient(token);
            var result = await client.GetMeAsync();
            var identity = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("username", out var name)
                ? name.GetString() : null;
            ConnectionStatus.Text = string.IsNullOrWhiteSpace(identity)
                ? "Kết nối Zalo Bot API thành công (getMe)."
                : "Kết nối thành công: @" + identity;
        }
        catch (Exception ex) { ConnectionStatus.Text = "Kiểm tra kết nối thất bại: " + ex.Message; }
    }

    private void AddGrant_Click(object sender, RoutedEventArgs e)
    {
        var id = GrantUserIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(id)) { FooterStatus.Text = "Cần nhập Zalo User ID."; return; }
        var permissions = ZaloKhoPermission.None;
        if (ReadGrant.IsChecked == true) permissions |= ZaloKhoPermission.ReadInventory;
        if (CreateGrant.IsChecked == true) permissions |= ZaloKhoPermission.CreateRequest;
        if (ApproveGrant.IsChecked == true) permissions |= ZaloKhoPermission.ApproveRequest;
        if (ReceiveGrant.IsChecked == true) permissions |= ZaloKhoPermission.ReceiveStock;
        if (IssueGrant.IsChecked == true) permissions |= ZaloKhoPermission.IssueStock;
        if (ManageGrant.IsChecked == true) permissions |= ZaloKhoPermission.ManageAccess;
        if (TrainGrant.IsChecked == true) permissions |= ZaloKhoPermission.TrainKnowledge;
        if (ApproveKnowledgeGrant.IsChecked == true) permissions |= ZaloKhoPermission.ApproveKnowledge;
        var grant = new ZaloBotUserGrant(id, string.IsNullOrWhiteSpace(GrantDisplayNameBox.Text) ? id : GrantDisplayNameBox.Text.Trim(), permissions);
        var existing = _grants.FirstOrDefault(x => x.UserId == id);
        if (existing is not null) _grants.Remove(existing);
        _grants.Add(grant);
        FooterStatus.Text = "Đã cập nhật quyền trong bộ nhớ giao diện. Nhấn Lưu cấu hình an toàn để ghi DPAPI.";
    }

    private void RemoveGrant_Click(object sender, RoutedEventArgs e)
    {
        if (GrantsGrid.SelectedItem is not ZaloBotUserGrant selected) return;
        _grants.Remove(selected);
        FooterStatus.Text = "Đã xóa quyền trong bộ nhớ giao diện. Nhấn Lưu cấu hình an toàn để ghi thay đổi.";
    }

    private void GrantsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GrantsGrid.SelectedItem is not ZaloBotUserGrant grant) return;
        GrantUserIdBox.Text = grant.UserId;
        GrantDisplayNameBox.Text = grant.DisplayName;
        ReadGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.ReadInventory);
        CreateGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.CreateRequest);
        ApproveGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.ApproveRequest);
        ReceiveGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.ReceiveStock);
        IssueGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.IssueStock);
        ManageGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.ManageAccess);
        TrainGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.TrainKnowledge);
        ApproveKnowledgeGrant.IsChecked = grant.Permissions.HasFlag(ZaloKhoPermission.ApproveKnowledge);
    }

    private void RefreshKnowledge_Click(object sender, RoutedEventArgs e) => RefreshKnowledge();

    private void RefreshKnowledge()
    {
        try
        {
            var snapshot = _knowledgeStore.Load();
            PendingGrid.ItemsSource = snapshot.Pending;
            PublishedGrid.ItemsSource = snapshot.Published;
            FooterStatus.Text = $"Knowledge Hub: {snapshot.Pending.Count} chờ duyệt · {snapshot.Published.Count} đã phát hành.";
        }
        catch (Exception ex) { FooterStatus.Text = "Không thể đọc Knowledge Hub: " + ex.Message; }
    }

    private void ProposeKnowledge_Click(object sender, RoutedEventArgs e)
    {
        var actor = TrainerIdBox.Text.Trim();
        var question = KnowledgeQuestionBox.Text.Trim();
        var answer = KnowledgeAnswerBox.Text.Trim();
        var evidence = KnowledgeEvidenceBox.Text.Trim();
        if (KnowledgeSourceBox.SelectedItem is not ComboBoxItem selected ||
            !Enum.TryParse<ZaloKnowledgeSource>(selected.Tag?.ToString(), out var source))
        {
            FooterStatus.Text = "Chọn nguồn kiến thức hợp lệ.";
            return;
        }

        try
        {
            var policy = new ZaloBotAccessPolicy(_grants);
            var candidate = _learning.Propose(source, question, answer, evidence, policy, actor);
            FooterStatus.Text = candidate.Sensitivity == ZaloKnowledgeSensitivity.BusinessCritical
                ? "Đã tạo đề xuất nghiệp vụ nhạy cảm; đang chờ ApproveKnowledge."
                : "Đã tạo kiến thức phổ thông theo chế độ tự chủ có kiểm soát.";
            KnowledgeQuestionBox.Clear();
            KnowledgeAnswerBox.Clear();
            KnowledgeEvidenceBox.Clear();
            RefreshKnowledge();
        }
        catch (UnauthorizedAccessException)
        {
            FooterStatus.Text = "Từ chối: người đề xuất chưa có quyền TrainKnowledge.";
        }
        catch (Exception ex) { FooterStatus.Text = "Không thể tạo đề xuất: " + ex.Message; }
    }

    private void ApproveKnowledge_Click(object sender, RoutedEventArgs e) => ReviewKnowledge(approve: true);
    private void RejectKnowledge_Click(object sender, RoutedEventArgs e) => ReviewKnowledge(approve: false);

    private void ReviewKnowledge(bool approve)
    {
        if (PendingGrid.SelectedItem is not ZaloKnowledgeCandidate candidate)
        {
            FooterStatus.Text = "Chọn một đề xuất kiến thức trước.";
            return;
        }
        var reviewer = ReviewerIdBox.Text.Trim();
        var policy = new ZaloBotAccessPolicy(_grants);
        try
        {
            var changed = _learning.Review(candidate.Id, approve, reviewer, policy);
            FooterStatus.Text = changed
                ? (approve ? "Đã duyệt và phát hành kiến thức." : "Đã từ chối đề xuất.")
                : "Đề xuất không còn ở trạng thái chờ duyệt.";
            RefreshKnowledge();
        }
        catch (UnauthorizedAccessException)
        {
            FooterStatus.Text = "Từ chối: người duyệt chưa có quyền ApproveKnowledge.";
        }
        catch (Exception ex) { FooterStatus.Text = "Không thể xử lý đề xuất: " + ex.Message; }
    }

    private async void StartPolling_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_polling?.IsRunning == true) { ConnectionStatus.Text = "Polling đang hoạt động."; return; }
            var config = _secretStore.Load();
            if (config is null) throw new InvalidOperationException("Hãy lưu Bot Token và quyền trước khi chạy.");
            var policy = new ZaloBotAccessPolicy(config.Grants);
            var learning = new ZaloBotLearningService(_knowledgeStore);
            var supervisor = new ZaloAiSupervisor(new ZaloLearningKnowledgeRetriever(learning));
            var router = new ZaloBotCommandRouter(policy, learning, supervisor);
            var client = new ZaloBotClient(config.BotToken);
            _polling = new ZaloBotPollingService(client, router, policy, _stateProvider);
            _polling.StatusChanged += Polling_StatusChanged;
            await _polling.VerifyConnectionAsync();
            _polling.Start();
            ConnectionStatus.Text = "Đã xác thực getMe; polling đang chạy. Chỉ private chat.";
        }
        catch (Exception ex) { ConnectionStatus.Text = "Không thể khởi động Bot: " + ex.Message; }
    }

    private void Polling_StatusChanged(object? sender, string status)
    {
        Dispatcher.BeginInvoke(() => ConnectionStatus.Text = status);
    }

    private async void StopPolling_Click(object sender, RoutedEventArgs e) => await StopPollingAsync();

    private async Task StopPollingAsync()
    {
        if (_polling is null) return;
        _polling.StatusChanged -= Polling_StatusChanged;
        await _polling.DisposeAsync();
        _polling = null;
        ConnectionStatus.Text = "Đã dừng Bot.";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
