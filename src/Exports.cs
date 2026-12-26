using System.Text.Json;

namespace ViewEverything;

// One acknowledged chunk at a time bounds the additional WebView messaging cost.
sealed class Exports : IDisposable
{
#if DEBUG
    internal string? TestDestination { get; set; }
#endif
    readonly Dictionary<string, (string path, FileStream output)> pending = new();
    public async Task Handle(Form owner, JsonElement message, Action<object> reply)
    {
        var id = message.GetProperty("request").GetString()!;
        try
        {
            if (message.TryGetProperty("name", out var name))
            {
                await Task.Yield();
                if (owner.IsDisposed) return;
                string path;
#if DEBUG
                if (TestDestination is not null) path = TestDestination;
                else
#endif
                {
                    using var picker = new SaveFileDialog { FileName = Path.GetFileName(name.GetString()), Title = "另存为", OverwritePrompt = true };
                    if (picker.ShowDialog(owner) != DialogResult.OK) { reply(new { kind = "saved", request = id, saved = false }); return; }
                    path = picker.FileName!;
                }
                var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
                pending.Add(id, (path, new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)));
            }
            else if (pending.TryGetValue(id, out var job))
            {
                if (message.TryGetProperty("data", out var chunk))
                    await job.output.WriteAsync(chunk.GetBytesFromBase64());
                else
                {
                    await job.output.DisposeAsync();
                    File.Move(job.output.Name, job.path, true);
                    pending.Remove(id);
                    reply(new { kind = "saved", request = id, saved = true });
                    return;
                }
            }
            else return;
            reply(new { kind = "next", request = id });
        }
        catch
        {
            Cancel(id);
            reply(new { kind = "saved", request = id, saved = false });
            throw;
        }
    }

    void Cancel(string id)
    {
        if (!pending.Remove(id, out var job)) return;
        job.output.Dispose();
        try { File.Delete(job.output.Name); } catch (IOException) { }
    }
    public void Dispose()
    {
        foreach (var id in pending.Keys.ToArray()) Cancel(id);
    }
}
