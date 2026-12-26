using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace ViewEverything;

sealed partial class Viewer : Form
{
    const string FileUrl = "https://data.view.example/file/";
    const string OriginUrl = "https://view.example/";
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(244, 246, 249) };
    readonly Dictionary<string, string> paths = new();
    readonly List<string> pending = new();
    readonly Exports exports = new();
    readonly bool preview;
    readonly App app;
    bool ready, closing, approved, dirty, quitting;
    Rectangle origin, target;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 12 };
    readonly Stopwatch watch = new();
    string? current;
    int selection;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    public Viewer(App app, bool preview)
    {
        this.app = app; this.preview = preview;
        Text = preview ? "快速预览" : "ViewEverything";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = web.DefaultBackgroundColor;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = !preview;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Bounds = Center(area, 1160, 770);
        if (!preview) MinimumSize = new Size(640, 420);
        Controls.Add(web);
        timer.Tick += (_, _) => Animate();
        FormClosed += (_, _) => { timer.Dispose(); exports.Dispose(); };
        FormClosing += (_, e) =>
        {
            if (!approved && dirty && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Send(new { kind = "confirmClose" });
            }
        };
        int corner = 2;
        DwmSetWindowAttribute(Handle, 33, ref corner, 4);
        _ = Initialize();
    }
    Rectangle Center(Rectangle area, int w, int h)
    {
        w = Math.Min((int)(w * DeviceDpi / 96.0), (int)(area.Width * .9));
        h = Math.Min((int)(h * DeviceDpi / 96.0), (int)(area.Height * .9));
        return new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    async Task Initialize()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(App.Home, "Browser"));
            if (IsDisposed) return;
            await web.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.SetVirtualHostNameToFolderMapping("view.example", Path.Combine(AppContext.BaseDirectory, "dist"), CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter(FileUrl + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += Serve;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != OriginUrl + "index.html" + (preview ? "?preview" : "");
            core.WebMessageReceived += Message;
#if DEBUG
            if (!preview && Environment.GetEnvironmentVariable("VIEW_TEST") is string folder)
                _ = SmokeTest(folder);
#endif
            core.Navigate(OriginUrl + "index.html" + (preview ? "?preview" : ""));
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            MessageBox.Show("无法启动查看器。请检查 Microsoft Edge WebView2 Runtime。\n" + ex.Message, Text);
            Close();
        }
    }

    public void ShowFiles(string[] files, Rectangle? from = null)
    {
        if (preview && from is Rectangle r)
        {
            selection++;
            var area = Screen.FromRectangle(r).WorkingArea;
            target = Center(area, 940, 670);
            origin = new Rectangle(r.Left + r.Width / 2 - 60, r.Top + r.Height / 2 - 40, 120, 80);
            closing = false; Bounds = origin; Opacity = .08;
            watch.Restart(); timer.Start();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show(); Activate(); SetForegroundWindow(Handle); web.Focus();
        if (!ready) { if (preview) pending.Clear(); pending.AddRange(files); return; }
        var items = new List<object>();
        foreach (var file in files)
        {
            try
            {
                var f = new FileInfo(file);
                if (!f.Exists) continue;
                if (preview) { paths.Clear(); current = file; }
                var id = paths.FirstOrDefault(x => string.Equals(x.Value, file, StringComparison.OrdinalIgnoreCase)).Key ?? Guid.NewGuid().ToString("N");
                paths[id] = file;
                items.Add(new { id, name = f.Name, path = file, size = f.Length, ext = f.Extension.TrimStart('.').ToLowerInvariant(), url = FileUrl + id });
            }
            catch (IOException) { }
        }
        if (items.Count > 0) Send(new { kind = "open", items });
        else if (files.Length > 0) Send(new { kind = "error", message = "文件已移动或无法读取" });
    }

    void Animate()
    {
        double t = Math.Min(1, watch.Elapsed.TotalMilliseconds / (closing ? 145 : app.Settings.theme == "liquid" ? 250 : 185));
        var k = closing ? 1 - t * t : 1 - Math.Pow(1 - t, 3);
        int L(int a, int b) => (int)(a + (b - a) * k);
        Bounds = new(L(origin.X, target.X), L(origin.Y, target.Y), L(origin.Width, target.Width), L(origin.Height, target.Height));
        Opacity = Math.Clamp(k * 1.35, .04, 1);
        if (t >= 1) { timer.Stop(); if (closing) Close(); }
    }
    public void Dismiss()
    {
        if (closing || IsDisposed) return;
        closing = true; target = Bounds; watch.Restart(); timer.Start();
    }
    void Send(object value) { if (ready && !IsDisposed) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value)); }
    public void Sync() => Send(new { kind = "settings", settings = app.Settings, startup = Integration.Startup });

    async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != OriginUrl + "index.html" + (preview ? "?preview" : "")) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            string Get(string key) => m.GetProperty(key).GetString()!;
            var kind = Get("kind");
            if (preview && kind is not ("ready" or "step" or "close" or "drag" or "promote" or "max" or "archiveList")) return;
            switch (kind)
            {
                case "ready": ready = true; Sync(); if (!closing) ShowFiles(pending.ToArray()); pending.Clear(); break;
                case "archiveList": case "archiveExtract": await Archives.Handle(this, kind, m, paths[Get("id")], Send); break;
                case "pick":
                    await Task.Yield();
                    if (IsDisposed) return;
                    using (var dlg = new OpenFileDialog { Multiselect = true, Title = "打开文件" })
                        if (dlg.ShowDialog(this) == DialogResult.OK) ShowFiles(dlg.FileNames);
                    break;
                case "drop": ShowFiles(e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).ToArray()); break;
                case "release": paths.Remove(Get("id")); break;
                case "dirty": dirty = m.GetProperty("value").GetBoolean(); break;
                case "save": await exports.Handle(this, m, Send); break;
                case "settings": app.Update(m.GetProperty("settings").Deserialize<Preferences>()!); break;
                case "startup": Integration.SetStartup(m.GetProperty("value").GetBoolean()); Sync(); break;
                case "associate": Integration.Associate(); break;
                case "step":
                    if (current == null) break;
                    var path = current; var seq = ++selection;
                    var dir = Path.GetDirectoryName(path)!;
                    var siblings = await Task.Run(() => Directory.EnumerateFiles(dir).Order(StringComparer.OrdinalIgnoreCase).ToArray());
                    if (IsDisposed || closing || seq != selection || siblings.Length == 0) break;
                    int i = Array.IndexOf(siblings, path);
                    ShowFiles([siblings[(i + m.GetProperty("delta").GetInt32() + siblings.Length) % siblings.Length]]);
                    break;
                case "promote": if (current != null) app.Open([current]); break;
                case "min": WindowState = FormWindowState.Minimized; break;
                case "max":
                    MaximizedBounds = Screen.FromControl(this).WorkingArea with { X = 0, Y = 0 };
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                case "drag": ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); break;
                case "resize": ReleaseCapture(); SendMessage(Handle, 0xA1, Math.Clamp(m.GetProperty("edge").GetInt32(), 10, 17), 0); break;
                case "cancelClose": quitting = false; break;
                case "approved": approved = true; Close(); if (quitting) Application.ExitThread(); break;
                case "close": if (preview) Dismiss(); else Close(); break;
            }
        }
        catch (Exception ex) { Send(new { kind = "error", message = ex.Message }); }
    }
    public bool Quit() { quitting = true; Close(); return IsDisposed; }

    void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = web.CoreWebView2.Environment;
        try
        {
            var id = new Uri(e.Request.Uri).Segments.Last();
            if (e.Request.Method == "OPTIONS")
            {
                e.Response = env.CreateWebResourceResponse(null, 204, "No Content", "Access-Control-Allow-Origin: https://view.example\r\nAccess-Control-Allow-Headers: Range\r\nAccess-Control-Allow-Methods: GET, HEAD");
                return;
            }
            if (!paths.TryGetValue(id, out var path)) throw new FileNotFoundException();
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var type = ext switch
            {
                ".pdf" => "application/pdf",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".svg" => "image/svg+xml",
                ".png" or ".bmp" or ".gif" or ".webp" or ".avif" => "image/" + ext[1..],
                ".mp4" or ".mov" or ".m4v" => "video/mp4",
                ".webm" => "video/webm",
                ".mp3" => "audio/mpeg",
                ".m4a" => "audio/mp4",
                ".ogg" or ".wav" or ".flac" => "audio/" + ext[1..],
                _ => "application/octet-stream"
            };
            Stream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (ext is ".tif" or ".tiff")
            {
                using var input = file;
                using var img = Image.FromStream(input);
                file = new MemoryStream(); img.Save(file, System.Drawing.Imaging.ImageFormat.Png); file.Position = 0; type = "image/png";
            }
            long length = file.Length, start = 0, end = length - 1;
            bool range = e.Request.Headers.Contains("Range");
            if (range)
            {
                var parts = e.Request.Headers.GetHeader("Range").Replace("bytes=", "").Split('-');
                if (!long.TryParse(parts[0], out start) || start < 0 || start >= length)
                {
                    file.Dispose(); e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}"); return;
                }
                if (parts.Length > 1 && long.TryParse(parts[1], out long last)) end = Math.Clamp(last, start, length - 1);
                file = new Slice(file, start, end - start + 1);
            }
            var headers = $"Access-Control-Allow-Origin: https://view.example\r\nAccess-Control-Expose-Headers: Accept-Ranges, Content-Range, Content-Length\r\nContent-Type: {type}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Length: {end - start + 1}";
            if (range) headers += $"\r\nContent-Range: bytes {start}-{end}/{length}";
            e.Response = env.CreateWebResourceResponse(file, range ? 206 : 200, range ? "Partial Content" : "OK", headers);
        }
        catch (Exception) { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); }
    }
}

sealed class Slice(Stream file, long offset, long length) : Stream
{
    long position;
    public override long Length => length;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long p, SeekOrigin origin)
    {
        position = Math.Clamp(p + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? position : length), 0, length);
        return position;
    }
    public override int Read(byte[] data, int index, int count)
    {
        file.Position = offset + position;
        var read = file.Read(data, index, (int)Math.Min(count, length - position)); position += read; return read;
    }
    protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override void Write(byte[] b, int i, int n) => throw new NotSupportedException();
    public override void SetLength(long n) => throw new NotSupportedException();
}
