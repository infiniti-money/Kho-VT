using System.Windows;

namespace HisaWarehouse;

public partial class SupabaseConnectionWindow : Window
{
    public SupabaseConnectionWindow()
    {
        InitializeComponent();
        try
        {
            var saved = Services.SupabaseConnectionSettingsStore.Load();
            if (saved is not null)
            {
                ProjectUrlBox.Text = saved.ProjectUrl;
                PublishableKeyBox.Text = saved.PublishableKey;
                StatusText.Text = "Đã có cấu hình được mã hóa trên máy này. Hãy đăng nhập để xác minh lại.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không đọc được cấu hình cũ: " + ex.Message;
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        StatusText.Text = "Đang xác minh Supabase Auth và quyền thành viên Kho-VT…";
        try
        {
            var settings = new Services.SupabaseConnectionSettingsStore.Settings(
                ProjectUrlBox.Text.Trim(), PublishableKeyBox.Text.Trim());
            using var result = await ConnectAndDisposeAsync(settings, EmailBox.Text.Trim(), PasswordBox.Password);
            Services.SupabaseConnectionSettingsStore.Save(settings);
            PasswordBox.Clear();
            StatusText.Text = $"Đã xác minh tài khoản Kho-VT. Vai trò: {result.Role}. Cấu hình URL/key đã mã hóa và lưu cục bộ. Chưa nhập dữ liệu, chưa đổi nguồn nghiệp vụ.";
            DialogResult = true;
        }
        catch (Exception ex)
        {
            PasswordBox.Clear();
            StatusText.Text = "Kết nối chưa thành công: " + ex.Message;
        }
        finally { ConnectButton.IsEnabled = true; }
    }

    private static async Task<Services.SupabaseConnectionService.ConnectionResult> ConnectAndDisposeAsync(
        Services.SupabaseConnectionSettingsStore.Settings settings, string email, string password)
    {
        var result = await new Services.SupabaseConnectionService()
            .ConnectAsync(settings, email, password);
        // The connection window verifies identity and membership only. Runtime
        // data access is deliberately not switched on by this setup action.
        result.Client.Dispose();
        return result with { Client = null! };
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
