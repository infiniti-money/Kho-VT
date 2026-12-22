using System.IO;
using System.Windows;
using HisaWarehouse.Services;

namespace HisaWarehouse;

public partial class SupabaseMigrationWindow : Window
{
    private readonly string _workbookPath;
    private readonly InventoryState _state;
    private SupabaseWarehouseClient? _client;
    private WorkbookSupabaseMigrator.MigrationPreview? _preview;

    public SupabaseMigrationWindow(string workbookPath, InventoryState state)
    {
        InitializeComponent();
        _workbookPath = Path.GetFullPath(workbookPath);
        _state = state;
        SourceText.Text = "Workbook: " + _workbookPath;
        var settings = SupabaseConnectionSettingsStore.Load();
        if (settings is null)
        {
            ProjectText.Text = "Chưa lưu cấu hình Supabase. Hãy thiết lập và xác minh kết nối trong mục Cài đặt trước.";
            VerifyButton.IsEnabled = false;
        }
        else
        {
            ProjectText.Text = "Project URL: " + settings.ProjectUrl;
            _settings = settings;
        }
        Closed += (_, _) => _client?.Dispose();
    }

    private SupabaseConnectionSettingsStore.Settings? _settings;

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        VerifyButton.IsEnabled = false;
        ImportButton.IsEnabled = false;
        ConnectionStatusText.Text = "Đang đăng nhập và kiểm tra membership…";
        _client?.Dispose();
        _client = null;
        try
        {
            var result = await new SupabaseConnectionService().ConnectAsync(
                _settings, EmailBox.Text.Trim(), PasswordBox.Password);
            _client = result.Client;
            PasswordBox.Clear();
            if (result.Role is not ("owner" or "manager"))
                throw new UnauthorizedAccessException("Chỉ owner/manager được phép import dữ liệu.");
            var snapshot = await Task.Run(() => WorkbookStateStore.Read(_workbookPath));
            if (snapshot is null)
                throw new InvalidDataException("Workbook chưa có snapshot HISA đã lưu.");
            _preview = WorkbookSupabaseMigrator.Preview(_workbookPath, snapshot.State);
            if (_preview.Errors.Count != 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, _preview.Errors));
            ConnectionStatusText.Text = $"Đăng nhập thành công · vai trò {result.Role} · user {result.UserId}";
            PreviewText.Text = $"SHA-256: {_preview.Sha256}\nKích thước: {_preview.ByteLength:N0} byte\n" +
                $"Vật tư: {_preview.Items:N0} · Số dư: {_preview.Balances:N0}\n" +
                $"Giao dịch: {_preview.Transactions:N0} · Phiếu chờ: {_preview.PendingMovements:N0}\n" +
                $"Phiếu yêu cầu: {_preview.MaterialRequests:N0}\nPreview hợp lệ. Chưa ghi dữ liệu.";
            ImportButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _client?.Dispose();
            _client = null;
            _preview = null;
            PasswordBox.Clear();
            ConnectionStatusText.Text = "Không thể xác minh: " + ex.Message;
            PreviewText.Text = "Không có quyền import hoặc preview chưa hợp lệ.";
        }
        finally { VerifyButton.IsEnabled = true; }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null || _preview is null) return;
        var answer = MessageBox.Show(this,
            "Xác nhận import bộ dữ liệu đã preview vào project Supabase này?\n\n" +
            "Ứng dụng sẽ tạo backup workbook, chỉ cho phép import lần đầu vào database trống " +
            "hoặc tiếp tục migration cùng fingerprint đã ghi nhận. Sau import sẽ đọc lại và đối chiếu. " +
            "Workbook không bị xóa và vẫn là nguồn nghiệp vụ hiện tại.",
            "Xác nhận import Kho-VT", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        ImportButton.IsEnabled = false;
        VerifyButton.IsEnabled = false;
        ImportStatusText.Text = "Đang backup, import và đối chiếu. Không đóng ứng dụng…";
        try
        {
            var result = await new WorkbookSupabaseMigrator(_client)
                .ImportAsync(_workbookPath, _state, _preview);
            ImportStatusText.Text = $"IMPORT + READ-BACK VERIFIED\nSHA-256: {result.Sha256}\n" +
                string.Join("\n", result.ReadBack.Select(x => $"{x.Key}: {x.Value:N0}"));
            MessageBox.Show(this,
                "Đã import và đối chiếu khóa/SKU/số dư theo từng kho. Đây chưa phải cutover; Excel vẫn là nguồn nghiệp vụ.",
                "Migration đã xác minh", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ImportStatusText.Text = "Import chưa được xác minh: " + ex.Message +
                "\nGiữ nguyên workbook. Có thể tiếp tục lại cùng fingerprint sau khi xử lý nguyên nhân.";
            MessageBox.Show(this, ImportStatusText.Text, "Migration chưa hoàn tất",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            ImportButton.IsEnabled = true;
        }
        finally { VerifyButton.IsEnabled = true; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
