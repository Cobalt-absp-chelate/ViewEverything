using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Text.Json;
using System.Drawing;

namespace ViewEverything.Native;

internal sealed record Launch(string[] Files,Rectangle? Bounds=null,bool Maximized=false,bool FullScreen=false,
    Rectangle? PreviewOrigin=null,bool Settings=false,bool NewWindow=false,bool FromTray=false,bool Split=false);

internal static class Bootstrap
{
    internal static readonly string Home=
#if DEBUG
        Environment.GetEnvironmentVariable("VE_SHELL_TEST")??Environment.GetEnvironmentVariable("VE_NATIVE_TEST")??
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ViewEverything");
    internal static readonly string Pipe="ViewEverything.Native-"+Process.GetCurrentProcess().SessionId
#if DEBUG
        + (Environment.GetEnvironmentVariable("VE_NATIVE_TEST") != null ? ".Tests-"+Environment.ProcessId : ".Debug")
#endif
        ;
    [STAThread]
    static void Main(string[] args)
    {

        if(args is ["--register"]){
            try { Integration.Register(); }
            catch(Exception error) when(error is UnauthorizedAccessException or IOException or System.Security.SecurityException){
                Environment.ExitCode=1;
            }
            return;
        }
        Rectangle? previous=null;
        if(args is ["--home",var x,var y,var w,var h] && int.TryParse(x,out int left) && int.TryParse(y,out int top)
            && int.TryParse(w,out int width) && int.TryParse(h,out int height) && width is >0 and <=32768 && height is >0 and <=32768)
            previous=new Rectangle(left,top,width,height);
        bool resume=previous.HasValue || args is ["--tray","--resume"];
        using var firstRun=new Mutex(false,@"Local\"+Pipe);
        bool first;
        try{first=firstRun.WaitOne(resume?8000:0);}catch(AbandonedMutexException){first=true;}
        var files=resume?[]:args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        if(!first){
            if(args.Contains("--tray"))return;
            try {
                using var client=new NamedPipeClientStream(".",Pipe,PipeDirection.Out);
                client.Connect(4000);
                JsonSerializer.Serialize(client,files);
            } catch(Exception e) when(e is IOException or TimeoutException){ System.Windows.Forms.MessageBox.Show(e.Message,"ViewEverything"); }
            return;
        }
        Directory.CreateDirectory(Home);
        Launch? request=new Launch(files);
        if(files.Length==0
#if DEBUG
            && Environment.GetEnvironmentVariable("VE_NATIVE_TEST")==null
#endif
        ){
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
            using var home=new StartWindow(args.Contains("--tray"),previous);
            request=home.WaitForReader();
        }
        if(request!=null)OpenReader(request);
        firstRun.ReleaseMutex();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void OpenReader(Launch request)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Desktop.RunReader(request);
    }
}
