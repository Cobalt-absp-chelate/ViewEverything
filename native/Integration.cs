using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace ViewEverything.Native;

static class Integration
{
    const string Key = @"Software\ViewEverything\Capabilities";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Command => "\"" + Environment.ProcessPath + "\"";
    internal static bool Startup => Registry.CurrentUser.OpenSubKey(Run)?.GetValue("ViewEverything") is string;
    internal static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (enabled) run.SetValue("ViewEverything", Command + " --tray");
        else run.DeleteValue("ViewEverything", false);
    }

    internal static void Register()
    {
        using var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ViewEverything.File");
        root.SetValue("", "ViewEverything");
        root.CreateSubKey(@"shell\open\command").SetValue("", Command + " \"%1\"");
        root.CreateSubKey("DefaultIcon").SetValue("", Command + ",0");
        using var caps = Registry.CurrentUser.CreateSubKey(Key);
        caps.SetValue("ApplicationName", "ViewEverything");
        caps.SetValue("ApplicationDescription", "文档、图像与媒体查看器");
        using var types = caps.CreateSubKey("FileAssociations");
        foreach (var ext in Readers.Extensions)
        {
            types.SetValue(ext, "ViewEverything.File");
            using var open = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
            open.SetValue("ViewEverything.File", Array.Empty<byte>(), RegistryValueKind.None);
        }
        Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications").SetValue("ViewEverything", Key);
    }

    internal static void Associate()
    {
        Register();
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=ViewEverything") { UseShellExecute = true });
    }
}
