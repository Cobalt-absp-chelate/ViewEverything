using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ViewEverything.Native;

internal static partial class Archives
{
    // Stage data next to the final file and publish only after every decoder has
    // verified its checksums. Roll back this batch's files on a failed commit.
    private sealed class Batch : IDisposable
    {
        private readonly Dictionary<int,string> targets = [];
        private readonly List<(string Temp,string Target)> staged = [];
        private readonly List<string> created = [];
        private readonly HashSet<string> directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationToken cancellation;
        private readonly IProgress<double>? progress;
        private readonly bool overwrite;
        private readonly double total;
        private readonly int files;
        private long bytes;
        private long? expected;
        private double reported;
        private int published;
        private FileStream? output;
        private bool committed;

        internal Batch(string destination,IReadOnlyList<EntryRow> entries,bool single,bool overwrite,
            CancellationToken cancellation,IProgress<double>? progress)
        {
            this.cancellation=cancellation;
            this.progress=progress;
            this.overwrite=single && overwrite;
            string root=Path.GetFullPath(destination);
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if(!entry.extractable || single && entry.directory)
                    throw new InvalidDataException($"压缩包包含链接或特殊文件：{entry.path}");
                string path=single ? root : Resolve(root,entry);
                if(entry.directory){directories.Add(path);continue;}
                if(!unique.Add(path))throw new IOException($"压缩包内有同名文件：{entry.path}");
                targets.Add(entry.id,path);
                string parent=Path.GetDirectoryName(path)??throw new InvalidDataException("请选择目标文件夹。");
                directories.Add(parent);
                if(Attributes(path) is {} attr && (!this.overwrite || (attr & FileAttributes.Directory)!=0))
                    throw new IOException($"已存在同名文件：{path}");
                total+=entry.size??0;
                files++;
            }
            try
            {
                var checkedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var directory in directories)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Prepare(directory,unique,checkedPaths);
                }
            }
            catch { Dispose();throw; }
        }

        private static string Resolve(string root,EntryRow entry)
        {
            string path=entry.path.Replace('/','\\');
            if(entry.directory)path=path.TrimEnd('\\');
            if(Path.IsPathRooted(path))throw Invalid();
            var parts=path.Split('\\');
            if(parts.Length>128)throw Invalid();
            var invalid=Path.GetInvalidFileNameChars();
            foreach(var part in parts)
            {
                if(part=="." && entry.directory && parts.Length==1) return root;
                if(part.Length==0 || part==".." || (part!="." && (part.EndsWith('.') || part.EndsWith(' '))) ||
                    part.IndexOfAny(invalid)>=0 || Reserved(part))throw Invalid();
            }
            var target=Path.GetFullPath(path,root);
            if(!target.StartsWith(Path.EndsInDirectorySeparator(root)?root:root+"\\",StringComparison.OrdinalIgnoreCase))throw Invalid();
            return target;
            InvalidDataException Invalid()=>new($"压缩包路径无效：{entry.path}");
        }

        private static FileAttributes? Attributes(string path)
        {
            try
            {
                var attr=File.GetAttributes(path);
                if((attr & FileAttributes.ReparsePoint)!=0)throw new IOException($"目标路径包含链接：{path}");
                return attr;
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        }

        private void Prepare(string directory,HashSet<string> files,HashSet<string> checkedPaths)
        {
            var pending=new Stack<string>();
            for(string? current=directory;current!=null && checkedPaths.Add(current);current=Path.GetDirectoryName(current))
            {
                if(files.Contains(current))throw new IOException($"文件和文件夹重名：{current}");
                pending.Push(current);
            }
            while(pending.TryPop(out var path))
            {
                if(Attributes(path)==null)
                {
                    Directory.CreateDirectory(path);
                    created.Add(path);
                }
                if(Attributes(path) is not {} attr || (attr & FileAttributes.Directory)==0)
                    throw new IOException($"目标路径不是文件夹：{path}");
            }
        }

        private static void CheckParents(string path)
        {
            for(string? parent=Path.GetDirectoryName(path);parent!=null;parent=Path.GetDirectoryName(parent))
                if(Attributes(parent)==null)throw new DirectoryNotFoundException(parent);
        }

        internal void Begin(EntryRow row)
        {
            cancellation.ThrowIfCancellationRequested();
            if(output!=null || !targets.Remove(row.id,out string? target))throw Changed();
            CheckParents(target);
            string temp=Path.Combine(Path.GetDirectoryName(target)!,$".ViewEverything-{Guid.NewGuid():N}.tmp");
            output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            staged.Add((temp,target));
            expected=row.size;
        }

        internal void Write(ReadOnlySpan<byte> data)
        {
            cancellation.ThrowIfCancellationRequested();
            if(output==null || expected is long n && output.Position+data.Length>n)
                throw new InvalidDataException("压缩包中的文件大于标记大小。");
            output.Write(data);
            bytes+=data.Length;
            if(total>0)Report(bytes/total);
        }

        internal void Finish()
        {
            if(output==null || expected.HasValue && output.Position!=expected)
                throw new InvalidDataException("压缩包中的文件不完整。");
            output.Dispose();
            output=null;
            if(total==0 && files>0)Report((double)staged.Count/files);
        }

        private void Report(double value)
        {
            value=Math.Min(.99,value);
            if(value-reported>=.005)progress?.Report(reported=value);
        }

        internal void Copy(EntryRow row, Stream source)
        {
            Begin(row);
            byte[] buffer=ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                int n;
                while((n=source.Read(buffer))>0)Write(buffer.AsSpan(0,n));
                Finish();
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        internal void Commit()
        {
            cancellation.ThrowIfCancellationRequested();
            if(output!=null || targets.Count!=0 || staged.Count!=files)throw Changed();
            foreach(var (temp,target) in staged)
            {
                cancellation.ThrowIfCancellationRequested();
                CheckParents(target);
                File.Move(temp,target,overwrite);
                published++;
            }
            committed=true;
            progress?.Report(1);
        }

        public void Dispose()
        {
            output?.Dispose();
            if(committed)return;
            for(int i=0;i<staged.Count;i++)
            {
                string file=i<published?staged[i].Target:staged[i].Temp;
                try { CheckParents(file);File.Delete(file); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            }
            for(int i=created.Count-1;i>=0;i--)
            {
                try { CheckParents(created[i]);Directory.Delete(created[i],false); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
