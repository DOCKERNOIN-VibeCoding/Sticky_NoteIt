using System.IO;
using Microsoft.Win32;

namespace StickyNoteIt;

/// <summary>Runs the app when the user signs in, via the per-user Run key.</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "StickyNoteIt";

    internal static bool IsEnabled
    {
        get
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string value && value.Length > 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;

            if (!enabled) key.DeleteValue(ValueName, throwOnMissingValue: false);
            else if (Environment.ProcessPath is string exe) key.SetValue(ValueName, "\"" + exe + "\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
