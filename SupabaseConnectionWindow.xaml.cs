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
            var result = await new Services.SupabaseConnectionService()
                .ConnectAsync(settings, EmailBox.Text.Trim(), PasswordBox.Password);
            try
            {
                Services.SupabaseConnectionSettingsStore.Save(settings);
                PasswordBox.Clear();
                StatusText.Text = $"Đã xác minh tài khoản Kho-VT. Vai trò: {result.Role}. Cấu hình URL/key đã mã hóa và lưu cục bộ. Chưa nhập dữ liệu, chưa đổi nguồn nghiệp vụ.";
                DialogResult = true;
            }
            finally { result.Client.Dispose(); }
        }
        catch (Exception ex)
        {
            PasswordBox.Clear();
            StatusText.Text = "Kết nối chưa thành công: " + ex.Message;
        }
        finally { ConnectButton.IsEnabled = true; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
