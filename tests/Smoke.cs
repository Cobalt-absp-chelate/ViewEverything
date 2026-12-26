using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
namespace ViewEverything;

sealed partial class Viewer
{
    async Task SmokeTest(string folder)
    {
        var log = Path.Combine(folder, "result.txt");
        File.WriteAllText(log, "");
        var clock = Stopwatch.StartNew();
        void Log(string s) => File.AppendAllText(log, $"{clock.ElapsedMilliseconds} ms  {s}\n");
        async Task<string> Eval(string script) => await web.CoreWebView2.ExecuteScriptAsync(script);
        async Task Shot(string label)
        {
            await Task.Delay(320);
            using var stream = File.Create(Path.Combine(folder, label + ".png"));
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            Log(label + " " + JsonSerializer.Deserialize<string>(await Eval("document.body.innerText.slice(0,380)")));
        }
        try
        {
            for (int i = 0; i < 100 && !ready; i++) await Task.Delay(60);
            Log($"ready={ready} host={Environment.WorkingSet / 1048576} MB");
            await Shot("home");
            await Eval("document.querySelector('.titlebar button').click()");
            await Shot("settings");
            foreach (var file in Directory.GetFiles(Path.Combine(folder, "fixtures")).Order())
            {
                ShowFiles([file]);
                await Task.Delay(350);
                await Shot(Path.GetFileName(file));
                Log(await Eval("[document.querySelector('textarea')?.value.slice(0,80),document.querySelector('textarea')?.value.length,document.querySelector('.picture img')?.naturalWidth,document.querySelector('canvas')?.width]"));
            }
            foreach (var theme in new[] { "liquid", "windows", "minimal" })
            {
                Send(new { kind = "settings", settings = app.Settings with { theme = theme }, startup = false });
                await Shot(theme);
            }
            var sample = Path.Combine(folder, "roundtrip.txt");
            var copy = Path.Combine(folder, "exported.txt");
            File.WriteAllText(sample, new string('山', 350000));
            exports.TestDestination = copy;
            ShowFiles([sample]);
            await Task.Delay(400);
            await Eval("""
                (()=>{const t=document.querySelector('textarea.source');
                Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(t,t.value+' edited');
                t.dispatchEvent(new Event('input',{bubbles:true}));})()
                """);
            await Task.Delay(100);
            Log("dirty=" + dirty);
            await Eval("document.querySelector('.tab button').click()");
            await Task.Delay(120);
            await Eval("document.querySelector('.tab:last-child button').click()");
            await Task.Delay(120);
            await Eval("document.querySelector('.reader:not([hidden]) button.end').click()");
            for (int i = 0; i < 50 && dirty; i++) await Task.Delay(100);
            Log("roundtrip=" + (!dirty && File.Exists(copy) && File.ReadAllText(copy) == File.ReadAllText(sample) + " edited"));
            var files = Directory.GetFiles(Path.Combine(folder, "fixtures")).Order().ToArray();
            if (files.Length >= 2)
            {
                using var quick = new Viewer(app, true);
                quick.ShowFiles([files[0]], new Rectangle(100, 100, 80, 80));
                await Task.Delay(900);
                Log("peek " + await quick.web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.grip strong')?.textContent"));
                await quick.web.CoreWebView2.ExecuteScriptAsync("window.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight'}))");
                await Task.Delay(500);
                Log("step " + await quick.web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.grip strong')?.textContent"));
                quick.Dismiss();
                await Task.Delay(350);
                Log("dismissed=" + quick.IsDisposed);
            }
        }
        catch (Exception e) { Log(e.ToString()); }
        finally { Log("done"); Application.ExitThread(); }
    }
}
