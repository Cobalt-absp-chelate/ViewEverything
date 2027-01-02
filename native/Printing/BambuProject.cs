using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal sealed partial class ModelView
{
    private sealed class Plate(int index)
    {
        internal readonly int Number=index;
        internal string? Name,Code,Image;
        internal readonly HashSet<(string Object,int Instance)> Instances=[];
        internal string Label=>string.IsNullOrWhiteSpace(Name)?$"第 {Number} 盘":$"{Number} · {Name}";
    }
    private enum ProjectMode { Model, Path, Thumbnail }
    private sealed record ProjectItem(Plate? Plate,ProjectMode Mode)
    {
        public override string ToString()=>Plate==null?"全部模型":Plate.Label+" · "+(Mode switch{
            ProjectMode.Model=>"模型",ProjectMode.Path=>"路径",_=>"预览图"});
    }
    private sealed class Project
    {
        internal readonly Dictionary<string,string> Names=[],Colors=[];
        internal readonly List<ProjectItem> Items=[];
        internal bool Mesh;
    }
    private CancellationTokenSource? plateJob;
    private static Project IndexProject(string file,string format,CancellationToken token)
    {
        var result=new Project();
        using var source=File.OpenRead(file);
        if(source.ReadByte()!='P' || source.ReadByte()!='K'){
            result.Mesh=true;result.Items.Add(new(null,ProjectMode.Model));return result;
        }
        source.Position=0;
        using var zip=new ZipArchive(source,ZipArchiveMode.Read);
        if(zip.Entries.Count>20000)throw new InvalidDataException("模型包内文件过多。");
        var files=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var plates=new SortedDictionary<int,Plate>();
        static string Key(string name)=>name.Replace('\\','/').TrimStart('/');
        Plate Get(int number){
            if(!plates.TryGetValue(number,out var plate))plates[number]=plate=new Plate(number);
            return plate;
        }
        int generated=0;
        foreach(var entry in zip.Entries){
            token.ThrowIfCancellationRequested();
            string key=Key(entry.FullName);
            files.TryAdd(key,entry);
            if(key.EndsWith(".model",StringComparison.OrdinalIgnoreCase))result.Mesh=true;
            string name=Path.GetFileNameWithoutExtension(key);
            bool code=key.EndsWith(".gcode",StringComparison.OrdinalIgnoreCase);
            if(!code && !key.EndsWith(".png",StringComparison.OrdinalIgnoreCase))continue;
            if(name.StartsWith("plate_",StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(6),out int n) && n>0){
                if(code)Get(n).Code=entry.FullName;else Get(n).Image=entry.FullName;
            }else if(code){
                while(plates.ContainsKey(++generated)){}
                Get(generated).Code=entry.FullName;
            }
        }
        string? Resolve(string? name)=>name==null?null:files.GetValueOrDefault(Key(name))?.FullName;
        static string? Meta(XElement node,string key)=>node.Elements("metadata")
            .FirstOrDefault(e=>(string?)e.Attribute("key")==key)?.Attribute("value")?.Value;
        var colors=new List<string?>();
        if(files.TryGetValue("Metadata/project_settings.config",out var settings) && settings.Length<=4*1024*1024){
            try{
                using var stream=settings.Open();
                using var json=JsonDocument.Parse(stream);
                if(json.RootElement.ValueKind==JsonValueKind.Object &&
                   json.RootElement.TryGetProperty("filament_colour",out var palette) && palette.ValueKind==JsonValueKind.Array){
                    foreach(var color in palette.EnumerateArray().Take(256)){
                        string? value=color.ValueKind==JsonValueKind.String?color.GetString():null;
                        colors.Add(value is {Length:7 or 9} && value[0]=='#' && value.Skip(1).All(char.IsAsciiHexDigit)?value[..7]:null);
                    }
                }
            }catch(Exception error) when(error is InvalidDataException or JsonException){ }
        }
        foreach(string metadata in new[]{"Metadata/model_settings.config","Metadata/slice_info.config"}){
            if(!files.TryGetValue(metadata,out var entry) || entry.Length>8*1024*1024)continue;
            try{
                using var stream=entry.Open();
                using var xml=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8*1024*1024});
                var config=XElement.Load(xml);
                foreach(var obj in config.Elements("object")){
                    if(obj.Attribute("id") is not {} id)continue;
                    if(Meta(obj,"name") is {Length:>0} name)result.Names[id.Value]=name;
                    if(int.TryParse(Meta(obj,"extruder"),out int slot) && slot>0 && slot<=colors.Count && colors[slot-1] is {} rgb)
                        result.Colors[id.Value]=rgb;
                }
                foreach(var node in config.Elements("plate")){
                    token.ThrowIfCancellationRequested();
                    if(!int.TryParse(Meta(node,"plater_id")??Meta(node,"index"),out int number) || number<=0)continue;
                    var plate=Get(number);
                    plate.Name??=Meta(node,"plater_name");
                    plate.Code=Resolve(Meta(node,"gcode_file"))??plate.Code;
                    plate.Image=Resolve(Meta(node,"thumbnail_file"))??plate.Image??Resolve(Meta(node,"thumbnail_no_light_file"));
                    foreach(var item in node.Elements("model_instance")){
                        if(Meta(item,"object_id") is not {} id)continue;
                        int.TryParse(Meta(item,"instance_id"),out int index);
                        plate.Instances.Add((id,index));
                    }
                }
            }catch(Exception error) when(error is XmlException or InvalidDataException){ /* Optional slicer settings. */ }
        }
        if(plates.Count==0 && Resolve("Metadata/thumbnail.png") is {} fallback)Get(1).Image=fallback;
        if(result.Mesh)result.Items.Add(new(null,ProjectMode.Model));
        foreach(var plate in plates.Values){
            if(result.Mesh && plate.Instances.Count>0)result.Items.Add(new(plate,ProjectMode.Model));
            if(plate.Code!=null)result.Items.Add(new(plate,ProjectMode.Path));
            if(plate.Image!=null)result.Items.Add(new(plate,ProjectMode.Thumbnail));
        }
        if(format==".gcode.3mf" && result.Items.FindIndex(i=>i.Mode==ProjectMode.Path) is >0 and var first){
            var preferred=result.Items[first];result.Items.RemoveAt(first);result.Items.Insert(0,preferred);
        }
        if(result.Items.Count==0)throw new InvalidDataException("工程中没有可显示的打印盘。");
        return result;
    }

    // Keep at most one recently rendered, immutable mesh while the user
    // toggles Quick Look. Thumbnails, decoded plates and controls are not cached.
    sealed record HotMesh(string Path,long Length,DateTime Written,int? Plate,List<Piece> Parts);
    static HotMesh? lastMesh;
    static readonly System.Threading.Timer expireMesh=new(_=>ClearMeshCache());
    internal static void ClearMeshCache()=>Interlocked.Exchange(ref lastMesh,null);

    private static object ReadProjectItem(string file,Project project,ProjectItem item,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(item.Mode==ProjectMode.Model){
            var info=new FileInfo(file);
            var last=Volatile.Read(ref lastMesh);
            if(last!=null && last.Path==file && last.Length==info.Length && last.Written==info.LastWriteTimeUtc &&
                last.Plate==item.Plate?.Number)return last.Parts;
            ClearMeshCache();
            var pieces=ReadPackage(file,".3mf",token,item.Plate,project);
            long size=pieces.Select(p=>p.Geometry).Distinct().Sum(g=>48L*g.Positions.Count+4L*g.TriangleIndices.Count);
            if(size is >1_000_000 and <=24_000_000 && !token.IsCancellationRequested){
                Volatile.Write(ref lastMesh,new HotMesh(file,info.Length,info.LastWriteTimeUtc,item.Plate?.Number,pieces));
                expireMesh.Change(8000,Timeout.Infinite);
            }
            if(pieces.Count==0)throw new InvalidDataException("该打印盘缺少模型网格。");
            return pieces;
        }
        string name=(item.Mode==ProjectMode.Path?item.Plate!.Code:item.Plate!.Image)!;
        using var archive=ZipFile.OpenRead(file);
        var entry=archive.GetEntry(name)??throw new InvalidDataException("找不到打印盘数据。");
        if(item.Mode==ProjectMode.Path){
            if(entry.Length>512L*1024*1024)throw new InvalidDataException("打印路径超出预览范围。");
            using var gcode=entry.Open();
            return Toolpath.Read(gcode,token);
        }
        if(entry.Length>12*1024*1024)throw new InvalidDataException("预览图超出尺寸限制。");
        using var image=entry.Open();
        Span<byte> header=stackalloc byte[24];
        image.ReadExactly(header);
        int width=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int height=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if(!header.StartsWith((ReadOnlySpan<byte>)[137,80,78,71,13,10,26,10]) || width is <1 or >4096 || height is <1 or >4096)
            throw new InvalidDataException("打印盘预览图无效。");
        using var input=entry.Open();
        using var bytes=new MemoryStream((int)entry.Length);
        input.CopyTo(bytes);bytes.Position=0;
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.StreamSource=bytes;
        bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.EndInit();bitmap.Freeze();
        return bitmap;
    }

    private async Task OpenProject(Grid modelArea,string format)
    {
        var lifetime=Lifetime.Token;
        var project=await Task.Run(()=>IndexProject(FilePath,format,lifetime),lifetime);
        if(lifetime.IsCancellationRequested)return;
        var modelTools=Tools.Children.Cast<UIElement>().ToArray();
        UIElement? content=modelArea;
        var picker=new ComboBox{ItemsSource=project.Items,Width=158,SelectedIndex=0,VerticalAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(picker,"打印盘与视图");
        bool updating=false;
        picker.SelectionChanged+=(_,_)=>{if(!updating && picker.SelectedItem is ProjectItem choice)_=Run(()=>Switch(choice));};
        await Switch(project.Items[0]);

        async Task Switch(ProjectItem choice)
        {
            plateJob?.Cancel();
            using var job=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            plateJob=job;
            var token=job.Token;
            try{
                StopMotion();
                Tools.Children.Clear();
                if(project.Items.Count>1){Tools.Children.Add(picker);Tools.Children.Add(Commands.Split());}
                if(content!=null)Layout.Children.Remove(content);
                content=null;
                if(!showingPath)Layout.Margin=projection.Margin;
                showingPath=true;
                parts.ItemsSource=null;assigned.Clear();meshes.Clear();model.Children.Clear();
                Notice(choice.Mode==ProjectMode.Path?"正在读取打印路径…":"正在读取打印盘…");
                object loaded;
                await Imports.WaitAsync(token);
                try{
                    loaded=await Task.Run(()=>{
                        try{return ReadProjectItem(FilePath,project,choice,token);}
                        catch(Exception error) when(error is InvalidDataException or XmlException or NotSupportedException or IOException){
                            var image=project.Items.FirstOrDefault(i=>i.Mode==ProjectMode.Thumbnail && (choice.Plate==null || i.Plate==choice.Plate));
                            if(image==null || choice.Mode==ProjectMode.Thumbnail)throw;
                            choice=image;
                            return ReadProjectItem(FilePath,project,image,token);
                        }
                    },token);
                }finally{Imports.Release();}
                if(token.IsCancellationRequested)return;
                updating=true;
                try{picker.SelectedItem=choice;}finally{updating=false;}
                switch(loaded){
                    case Toolpath data:ShowToolpath(data);break;
                    case BitmapSource thumbnail:
                        Layout.Children.Add(new Image{Source=thumbnail,Stretch=Stretch.Uniform,Margin=new Thickness(18)});
                        ReportSize(new Size(thumbnail.PixelWidth,thumbnail.PixelHeight));Notice("");break;
                    case List<Piece> imported:
                        showingPath=false;
                        projection.Margin=Layout.Margin;
                        Layout.Margin=new Thickness();
                        Layout.Children.Add(modelArea);
                        foreach(var command in modelTools)Tools.Children.Add(command);
                        meshes.AddRange(imported);
                        parts.ItemsSource=new[]{"全部部件"}.Concat(meshes.Select(m=>m.Name));
                        parts.SelectedIndex=0;
                        ReportSize(new Size(860,680));
                        break;
                }
                content=Layout.Children[^1];
            }finally{if(plateJob==job)plateJob=null;}
        }
    }
}
