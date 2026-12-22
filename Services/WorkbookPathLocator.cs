using System.IO;
using Microsoft.Win32;

namespace HisaWarehouse.Services;

/// <summary>
/// Remembers only the location of the user's single kho.xlsx file.
/// No inventory, transactions, settings or business data are stored here.
/// </summary>
public static class WorkbookPathLocator
{
    private const string RegistryPath = @"Software\HISA\QuanLyKho";
    private const string ValueName = "PrimaryWorkbookPath";

    public static string? GetLastPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value) && File.Exists(value) ? value : null;
        }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static void Remember(string path)
    {
        var fullPath = Path.GetFullPath(path);
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true);
        key.SetValue(ValueName, fullPath, RegistryValueKind.String);
    }
}
