using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ViewEverything.Native;

// 7-Zip SDK interfaces, CPP/7zip/{Archive/IArchive,IPassword,IStream,PropID}.h.
// The engine receives streams only. All filesystem operations stay in Archives.
internal static partial class Archives
{
    private sealed class SevenReader : IDisposable
    {
        private readonly IInArchive archive;
        private readonly ArchiveCallback callback;
        private readonly string fallback;
        internal int Count { get; }

        internal SevenReader(FileStream source, string format, string? password, CancellationToken cancellation)
        {
            int code = format switch
            {
                ".zip"=>1, ".7z"=>7, ".rar"=>3, ".rar5"=>0xcc, ".tar"=>0xee,
                ".cab"=>8, ".cpio"=>0xed, ".ar" or ".deb"=>0xec, ".rpm"=>0xeb,
                ".iso"=>0xe7, ".lzh"=>6, ".xar"=>0xe1, ".wim"=>0xe6, ".lzma"=>10,
                ".z"=>5, ".arj"=>4, ".chm"=>0xe9, ".dmg"=>0xe4, ".vhd"=>0xdc,
                ".vhdx"=>0xc4, ".udf"=>0xe0, ".squashfs"=>0xd2, ".ppmd"=>13,
                ".lzma86"=>11, ".vmdk"=>0xc8, ".vdi"=>0xc9, ".qcow"=>0xca,
                _=>throw new InvalidDataException("无法识别压缩包格式。")
            };
            var cls = new Guid($"23170f69-40c1-278a-1000-000110{code:x2}0000");
            Guid iid = typeof(IInArchive).GUID;
            Marshal.ThrowExceptionForHR(CreateObject(ref cls, ref iid, out archive));
            callback = new ArchiveCallback(password, cancellation);
            fallback = Path.GetFileNameWithoutExtension(source.Name);
            try
            {
                ulong scan = 0;
                int status = archive.Open(new Input(source, cancellation), ref scan, callback);
                callback.Check(status);
                Count = checked((int)archive.GetNumberOfItems());
            }
            catch { Dispose(); throw; }
        }

        internal EntryRow Row(int index)
        {
            if ((uint)index >= Count) throw Changed();
            object? Prop(uint key)
            {
                archive.GetProperty((uint)index,key,out var value);
                try { return value.Value; }
                finally { if (value.Type != 0) PropVariantClear(ref value); }
            }
            string path = Prop(3) as string ?? fallback;
            bool directory = Prop(6) is true;
            long? size = Prop(7) switch { uint small => small, ulong n when n <= long.MaxValue => (long)n, _ => null };
            uint attrs = Prop(9) is uint flags ? flags : 0;
            uint mode = Prop(53) is uint posix ? posix : attrs >> 16;
            bool safe = (attrs & (uint)FileAttributes.ReparsePoint) == 0 &&
                (mode & 0xf000) is 0 or 0x4000 or 0x8000 && Prop(54) == null && Prop(90) == null &&
                Prop(89) == null && Prop(63) is not true && Prop(21) is not true && Prop(65) is not true;
            return new EntryRow(index,path,size,directory,safe,Prop(15) is true);
        }

        internal void Extract(Dictionary<int,EntryRow> selected, Batch batch)
        {
            var ids = selected.Values.Where(e=>!e.directory).Select(e=>(uint)e.id).Order().ToArray();
            if (ids.Length == 0) return;
            callback.Batch = batch;
            callback.Selected = selected;
            int status = archive.Extract(ids,(uint)ids.Length,0,callback);
            callback.Check(status);
        }

        public void Dispose()
        {
            try { archive.Close(); }
            finally { Marshal.FinalReleaseComObject(archive); }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("7z.dll",ExactSpelling=true)]
    private static extern int CreateObject(ref Guid cls,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IInArchive archive);
    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref Variant prop);

    [StructLayout(LayoutKind.Explicit, Size=24)]
    private struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] private ulong number;
        [FieldOffset(8)] private nint pointer;
        internal object? Value => Type switch
        {
            0 => null, 8 => Marshal.PtrToStringBSTR(pointer), 11 => (short)number != 0,
            19 => (uint)number, 21 => number, _ => true
        };
    }

    [ComImport,Guid("23170f69-40c1-278a-0000-000600600000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInArchive
    {
        [PreserveSig] int Open(IInput stream,ref ulong scan,IOpen callback);
        void Close();
        uint GetNumberOfItems();
        void GetProperty(uint index,uint key,out Variant prop);
        [PreserveSig] int Extract([MarshalAs(UnmanagedType.LPArray,SizeParamIndex=1)] uint[] ids,uint count,int test,IExtract callback);
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    private sealed class Input(FileStream stream,CancellationToken cancellation) : IInput
    {
        public unsafe void Read(nint data,uint size,nint read)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = stream.Read(new Span<byte>((void*)data,checked((int)size)));
            if(read!=0)Marshal.WriteInt32(read,count);
        }
        public void Seek(long offset,SeekOrigin origin,nint position)
        {
            long next=stream.Seek(offset,origin);
            if(position!=0)Marshal.WriteInt64(position,next);
        }
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    private sealed class ArchiveCallback(string? password,CancellationToken cancellation) : IOpen, IExtract, IPassword, IOutput
    {
        internal Batch? Batch;
        internal Dictionary<int,EntryRow>? Selected;
        private Exception? error;
        private bool asked;
        private bool extracting;

        public void SetTotal(nint files,nint bytes)=>cancellation.ThrowIfCancellationRequested();
        public void SetCompleted(nint files,nint bytes)=>cancellation.ThrowIfCancellationRequested();
        public int CryptoGetTextPassword(out nint value)
        {
            asked=true;
            value=password==null ? 0 : Marshal.StringToBSTR(password);
            return password==null ? unchecked((int)0x80004004) : 0;
        }
        public void SetTotal(ulong size)=>cancellation.ThrowIfCancellationRequested();
        public void SetCompleted(nint completed)=>cancellation.ThrowIfCancellationRequested();
        public void PrepareOperation(int mode)=>cancellation.ThrowIfCancellationRequested();
        public void GetStream(uint index,out IOutput? output,int mode)
        {
            cancellation.ThrowIfCancellationRequested();
            output=null;
            extracting=false;
            if(mode!=0 || !Selected!.TryGetValue((int)index,out var row) || row.directory)return;
            try { Batch!.Begin(row); extracting=true; output=this; }
            catch(Exception e){error=e;throw;}
        }
        public unsafe void Write(nint data,uint size,nint processed)
        {
            try
            {
                Batch!.Write(new ReadOnlySpan<byte>((void*)data,checked((int)size)));
                if(processed!=0)Marshal.WriteInt32(processed,(int)size);
            }
            catch(Exception e){error=e;throw;}
        }
        public void SetOperationResult(int result)
        {
            try
            {
                if(result==9 || (asked && result is 2 or 3)) throw new PasswordException();
                if(result!=0)throw new InvalidDataException("压缩包数据损坏或压缩方式不受支持。");
                if(extracting)Batch!.Finish();
                extracting=false;
            }
            catch(Exception e){error=e;throw;}
        }
        internal void Check(int result)
        {
            cancellation.ThrowIfCancellationRequested();
            if(error!=null)throw error;
            if(asked && (password==null || result!=0))throw new PasswordException();
            if(result!=0)throw new InvalidDataException("无法读取压缩包，请检查文件是否完整。");
            asked=false;
        }
    }
}

[ComVisible(true),Guid("23170f69-40c1-278a-0000-000300030000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInput
{
    void Read(nint data,uint size,nint read);
    void Seek(long offset,SeekOrigin origin,nint position);
}
[ComVisible(true),Guid("23170f69-40c1-278a-0000-000300020000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOutput { void Write(nint data,uint size,nint processed); }
[ComVisible(true),Guid("23170f69-40c1-278a-0000-000600100000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOpen
{
    void SetTotal(nint files,nint bytes);
    void SetCompleted(nint files,nint bytes);
}
[ComVisible(true),Guid("23170f69-40c1-278a-0000-000500100000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPassword { [PreserveSig] int CryptoGetTextPassword(out nint password); }
[ComVisible(true),Guid("23170f69-40c1-278a-0000-000600200000"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExtract
{
    void SetTotal(ulong size);
    void SetCompleted(nint completed);
    void GetStream(uint index,[MarshalAs(UnmanagedType.Interface)] out IOutput? output,int mode);
    void PrepareOperation(int mode);
    void SetOperationResult(int result);
}
