using System.IO;
using System.Windows;
using System.Windows.Controls;
using HisaWarehouse.Services;

namespace HisaWarehouse;

public partial class BravoReconciliationWindow : Window
{
    private readonly InventoryState _state;
    private string? _folder;
    private string? _selectedFile;
    private BravoExcelReconciliationService.Snapshot? _selectedSnapshot;
    private sealed record FileChoice(string Display, string? Path, BravoExcelReconciliationService.Snapshot? Snapshot);

    public BravoReconciliationWindow(InventoryState state)
    {
        InitializeComponent();
        _state = state;
        _folder = BravoExcelReconciliationService.LoadFolder();
        FolderText.Text = string.IsNullOrWhiteSpace(_folder) ? "Chưa chọn thư mục" : _folder;
        LoadHistory();
        if (!string.IsNullOrWhiteSpace(_folder) && Directory.Exists(_folder)) ScanFolder();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Chọn thư mục chứa các file Excel xuất từ Bravo",
            UseDescriptionForTitle = true,
            SelectedPath = _folder is not null && Directory.Exists(_folder) ? _folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _folder = dialog.SelectedPath;
        BravoExcelReconciliationService.SetFolder(_folder);
        FolderText.Text = _folder;
        ScanFolder();
    }

    private void Scan_Click(object sender, RoutedEventArgs e) => ScanFolder();

    private void ScanFolder()
    {
        if (string.IsNullOrWhiteSpace(_folder) || !Directory.Exists(_folder))
        {
            ScanText.Text = "Hãy chọn thư mục chứa file Excel Bravo.";
            return;
        }
        try
        {
            var scan = BravoExcelReconciliationService.Scan(_folder);
            var history = BravoExcelReconciliationService.GetHistory();
            var choices = new List<FileChoice>();
            choices.AddRange(scan.NewFiles.Select(path => new FileChoice("MỚI · " + Path.GetFileName(path), path, null)));
            choices.AddRange(history.Select(item => new FileChoice(
                $"ĐÃ ĐỐI CHIẾU · {item.ImportedAtLocal:dd/MM/yyyy HH:mm} · {item.FileName} · {item.DifferenceCount} lệch",
                item.FilePath, item)));
            FilesList.ItemsSource = choices;
            ScanText.Text = $"File mới: {scan.NewFiles.Count} · Lịch sử đã lưu: {history.Count}";
            SelectedFileText.Text = "Chọn file mới để nhập hoặc chọn một lần đối chiếu cũ để xem lại.";
            SummaryText.Text = "";
            ResultsGrid.ItemsSource = null;
            ImportButton.IsEnabled = false;
        }
        catch (Exception ex) { ScanText.Text = "Quét lỗi: " + ex.Message; }
    }

    private void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilesList.SelectedItem is not FileChoice choice) return;
        _selectedFile = choice.Path;
        _selectedSnapshot = choice.Snapshot;
        SelectedFileText.Text = choice.Display;
        if (choice.Snapshot is not null)
        {
            ShowSnapshot(choice.Snapshot);
            ImportButton.IsEnabled = false;
        }
        else
        {
            SummaryText.Text = "File chưa nhập. Chọn “Nhập snapshot và đối chiếu” để tạo bản ghi lịch sử.";
            ResultsGrid.ItemsSource = null;
            ImportButton.IsEnabled = true;
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedFile)) return;
        var confirm = MessageBox.Show(this,
            "Xác nhận đọc file Bravo này và lưu snapshot đối chiếu? File Bravo sẽ chỉ được đọc; số liệu Kho-VT không bị thay đổi.",
            "Xác nhận đối chiếu Bravo", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            var snapshot = BravoExcelReconciliationService.ImportAndCompare(_selectedFile, _state);
            _selectedSnapshot = snapshot;
            ShowSnapshot(snapshot);
            ImportButton.IsEnabled = false;
            ScanFolder();
            MessageBox.Show(this, "Đã lưu snapshot đối chiếu. Không có dữ liệu nghiệp vụ Kho-VT hoặc Bravo nào bị sửa.",
                "Đối chiếu hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Không thể nhập file Bravo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ShowSnapshot(BravoExcelReconciliationService.Snapshot snapshot)
    {
        SummaryText.Text = $"Nhập lúc: {snapshot.ImportedAtLocal:dd/MM/yyyy HH:mm:ss} · Dữ liệu file: {snapshot.SourceDate:dd/MM/yyyy HH:mm}\n" +
            $"SHA-256: {snapshot.Sha256}\nTổng khóa: {snapshot.Rows.Count:N0} · Khớp: {snapshot.MatchCount:N0} · Lệch: {snapshot.DifferenceCount:N0} · " +
            $"Chỉ Kho-VT: {snapshot.OnlyKhoCount:N0} · Chỉ Bravo: {snapshot.OnlyBravoCount:N0}";
        ResultsGrid.ItemsSource = snapshot.Rows;
    }

    private void LoadHistory()
    {
        var history = BravoExcelReconciliationService.GetHistory();
        FilesList.ItemsSource = history.Select(item => new FileChoice(
            $"ĐÃ ĐỐI CHIẾU · {item.ImportedAtLocal:dd/MM/yyyy HH:mm} · {item.FileName} · {item.DifferenceCount} lệch",
            item.FilePath, item)).ToList();
    }
}