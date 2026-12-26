using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace ViewEverything;

record Preferences(string theme = "minimal", int transparency = 62, string shortcut = "Space", bool enabled = true);

sealed class App : ApplicationContext
{
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViewEverything");
    static string Config => Path.Combine(Home, "settings.json");
    static readonly string Pipe = $"ViewEverything-{Process.GetCurrentProcess().SessionId}";
    readonly Control dispatcher = new();
    readonly NotifyIcon tray;
    readonly Peek peek;
    Viewer? main, preview;
    internal Preferences Settings { get; private set; } = new();

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, @"Local\" + Pipe, out var first);
        var files = args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        if (!first)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Pipe, PipeDirection.Out);
                client.Connect(3000);
                JsonSerializer.Serialize(client, files);
            }
            catch (IOException) { }
            catch (TimeoutException) { }
            return;
        }
        Directory.CreateDirectory(Home);
        using var app = new App();
        if (args.Contains("--tray") && !app.Settings.enabled) return;
        if (!args.Contains("--tray")) app.Open(files);
        Application.Run(app);
    }

    App()
    {
        dispatcher.CreateControl();
        try { Settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Config)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { }
        peek = new Peek(ShowPreview, () => preview?.Dismiss(), () => preview?.Visible == true);
        peek.Configure(Settings.enabled ? Settings.shortcut : "");
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 ViewEverything", null, (_, _) => Open([]));
        menu.Items.Add("退出", null, (_, _) =>
        {
            if (main == null || main.Quit() && Settings.enabled) ExitThread();
        });
        tray = new NotifyIcon { Text = "ViewEverything", Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath), ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Open([]);
        _ = Listen();
    }

    async Task Listen()
    {
        while (!dispatcher.IsDisposed)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync().ConfigureAwait(false);
                var paths = await JsonSerializer.DeserializeAsync<string[]>(server).ConfigureAwait(false);
                if (paths != null) dispatcher.BeginInvoke(() => Open(paths));
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
    }

    internal void Open(string[] paths)
    {
        preview?.Dismiss();
        if (main == null)
        {
            main = new Viewer(this, false);
            main.FormClosed += (_, _) => { main = null; if (!Settings.enabled) ExitThread(); };
        }
        main.ShowFiles(paths);
    }

    void ShowPreview(string path, Rectangle origin)
    {
        if (preview == null)
        {
            preview = new Viewer(this, true);
            preview.FormClosed += (_, _) => preview = null;
        }
        preview.ShowFiles([path], origin);
    }

    internal void Update(Preferences settings)
    {
        File.WriteAllText(Config, JsonSerializer.Serialize(settings));
        Settings = settings;
        peek.Configure(settings.enabled ? settings.shortcut : "");
        main?.Sync(); preview?.Sync();
        if (!settings.enabled) preview?.Dismiss();
    }

    protected override void ExitThreadCore()
    {
        tray.Visible = false; tray.Dispose(); peek.Dispose(); dispatcher.Dispose();
        preview?.Dispose();
        base.ExitThreadCore();
    }
}

static class Integration
{
    const string Key = @"Software\ViewEverything\Capabilities";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Command => "\"" + Application.ExecutablePath + "\"";
    internal static bool Startup => Registry.CurrentUser.OpenSubKey(Run)?.GetValue("ViewEverything") is string;
    internal static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (enabled) run.SetValue("ViewEverything", Command + " --tray");
        else run.DeleteValue("ViewEverything", false);
    }

    internal static void Associate()
    {
        using var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ViewEverything.File");
        root.SetValue("", "ViewEverything");
        root.CreateSubKey(@"shell\open\command").SetValue("", Command + " \"%1\"");
        root.CreateSubKey("DefaultIcon").SetValue("", Command + ",0");
        using var caps = Registry.CurrentUser.CreateSubKey(Key);
        caps.SetValue("ApplicationName", "ViewEverything");
        caps.SetValue("ApplicationDescription", "文档、图像与媒体查看器");
        using var types = caps.CreateSubKey("FileAssociations");
        foreach (var ext in "md markdown epub txt log json jsonl csv xml yaml yml html css js ts py cs sql ini toml pdf doc docx xls xlsx pptx png jpg jpeg gif bmp tif tiff ico webp avif svg mp4 webm mov mp3 wav ogg flac m4a zip 7z rar tar gz xz bz2 tgz".Split(' '))
        {
            types.SetValue("." + ext, "ViewEverything.File");
            using var open = Registry.CurrentUser.CreateSubKey($@"Software\Classes\.{ext}\OpenWithProgids");
            open.SetValue("ViewEverything.File", Array.Empty<byte>(), RegistryValueKind.None);
        }
        Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications").SetValue("ViewEverything", Key);
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=ViewEverything") { UseShellExecute = true });
    }
}
