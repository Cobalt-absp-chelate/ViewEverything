using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Assimp;
using Material=System.Windows.Media.Media3D.Material;
using Color=System.Windows.Media.Color;
using Point=System.Windows.Point;

namespace ViewEverything.Native;

internal sealed partial class ModelView:PrintDocument
{
    readonly Viewport3D viewport=new(){ClipToBounds=true};
    readonly PerspectiveCamera camera=new(){FieldOfView=38,UpDirection=new Vector3D(0,1,0),NearPlaneDistance=.01,FarPlaneDistance=100000};
    readonly Model3DGroup stage=new(),model=new();
    readonly AxisAngleRotation3D pitch=new(new Vector3D(1,0,0),-13);
    readonly AxisAngleRotation3D yaw=new(new Vector3D(0,1,0),24);
    readonly ComboBox parts=new(){Width=184,VerticalAlignment=VerticalAlignment.Center};
    readonly List<Piece> meshes=new();
    readonly Dictionary<int,Material> assigned=new();
    readonly System.Windows.Threading.DispatcherTimer spin=new(){Interval=TimeSpan.FromMilliseconds(23)};
    Point? drag;
    double distance=4;
    double radius=1;
    Point3D center;
    int selected=-1;
    bool showingPath;
    static readonly SemaphoreSlim Imports=new(1,1);
    record Piece(string Name,MeshGeometry3D Geometry,Material Surface);

    internal ModelView(string path,bool preview,string detectedExtension):base(path,preview)
    {
        Tools.Children.Add(parts);
        parts.SelectionChanged+=(_,_)=>{selected=parts.SelectedIndex-1;Redraw();};
        Tools.Children.Add(Commands.Split());
        Tool("正视",()=>Orbit(0,0));Tool("俯视",()=>Orbit(0,90));Tool("复位",()=>Orbit(24,-13));
        Tool("自动旋转",()=>{if(spin.IsEnabled)spin.Stop();else spin.Start();});
        spin.Tick+=(_,_)=>yaw.Angle+=.6;
        Unloaded+=(_,_)=>spin.Stop();
        Tools.Children.Add(Commands.Split());
        Tool("放大",()=>Zoom(.8));Tool("缩小",()=>Zoom(1.25));
        if(!preview){
            var palette=new ComboBox{ItemsSource=new[]{"原始材质","陶瓷白","钴蓝","古铜","青碧","石墨"},SelectedIndex=0,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,5,0)};
            palette.SelectionChanged+=(_,_)=>{
                foreach(var index in Enumerable.Range(0,meshes.Count).Where(n=>selected<0||n==selected)){
                    if(palette.SelectedIndex<=0)assigned.Remove(index);
                    else assigned[index]=Surface(Theme.Paint(new[]{"","#EBE9DF","#336AA7","#C78650","#3B9685","#404A54"}[palette.SelectedIndex]));
                }
                Redraw();
            };
            Tools.Children.Add(palette);
            Tool("导出视图",async()=>await SaveAsAsync());
            Tool("导出模型",async()=>await ExportMesh());
        }
        var bg=new Grid{Background=new LinearGradientBrush(Color.FromRgb(247,249,250),Color.FromRgb(207,218,224),90)};
        Layout.Children.Add(bg);bg.Children.Add(viewport);
        viewport.Camera=camera;
        stage.Children.Add(new AmbientLight(Color.FromRgb(82,89,101)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(226,221,209),new Vector3D(.6,-.8,-1)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(92,116,145),new Vector3D(-1,.35,.7)));
        stage.Children.Add(model);
        viewport.Children.Add(new ModelVisual3D{Content=stage});
        bg.MouseDown+=(_,e)=>{if(e.ClickCount==2){Orbit(24,-13);return;}drag=e.GetPosition(bg);bg.CaptureMouse();};
        bg.MouseMove+=(_,e)=>{
            if(drag is not Point old)return;
            var current=e.GetPosition(bg);var delta=current-old;drag=current;
            if(e.RightButton==MouseButtonState.Pressed||Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)){
                camera.Position+=new Vector3D(-delta.X,delta.Y,0)*(distance/Math.Max(1,bg.ActualWidth)*.68);
            }else{
                yaw.Angle+=delta.X*.55;pitch.Angle=Math.Clamp(pitch.Angle+delta.Y*.5,-180,180);
            }
        };
        bg.MouseUp+=(_,_)=>{drag=null;bg.ReleaseMouseCapture();};
        bg.LostMouseCapture+=(_,_)=>drag=null;
        bg.MouseWheel+=(_,e)=>Zoom(e.Delta>0?.86:1/.86);
        Notice("正在读取模型…");
        _=Run(async()=>{
            var token=Lifetime.Token;
            await Imports.WaitAsync(token);
            List<Piece> imported;
            Toolpath? toolpath=null;
            try{
                imported=await Task.Run(()=>Load(path,detectedExtension,token,out toolpath),token);
            }finally{Imports.Release();}
            if(token.IsCancellationRequested)return;
            if(toolpath!=null){
                spin.Stop();
                showingPath=true;
                Layout.Children.Remove(bg);
                Layout.Margin=viewport.Margin;
                ShowToolpath(toolpath);
                return;
            }

            meshes.AddRange(imported);
            if(meshes.Count==0)throw new InvalidDataException("未找到可显示的三角网格");
            parts.ItemsSource=new[]{"全部部件"}.Concat(meshes.Select(m=>m.Name));
            parts.SelectedIndex=0;
        });
    }

    public override void SetTopInset(double dips)
    {
        if(showingPath)base.SetTopInset(dips);
        else viewport.Margin=new Thickness(0,dips,0,0);
    }
    void Redraw()
    {
        model.Children.Clear();
        long count=0;
        for(int i=0;i<meshes.Count;i++){
            if(selected>=0&&i!=selected)continue;
            var part=meshes[i];var material=assigned.GetValueOrDefault(i,part.Surface);
            model.Children.Add(new GeometryModel3D(part.Geometry,material){BackMaterial=material});
            count+=part.Geometry.TriangleIndices.Count/3;
        }
        if(model.Children.Count==0)return;
        model.Transform=Transform3D.Identity;
        var bounds=model.Bounds;
        center=bounds.Location+new Vector3D(bounds.SizeX,bounds.SizeY,bounds.SizeZ)*.5;
        radius=Math.Max(.000001,new Vector3D(bounds.SizeX,bounds.SizeY,bounds.SizeZ).Length*.5);
        var group=new Transform3DGroup();
        group.Children.Add(new TranslateTransform3D(-center.X,-center.Y,-center.Z));
        group.Children.Add(new ScaleTransform3D(1/radius,1/radius,1/radius));
        group.Children.Add(new RotateTransform3D(yaw));group.Children.Add(new RotateTransform3D(pitch));
        model.Transform=group;Orbit(yaw.Angle,pitch.Angle);
        Notice($"{model.Children.Count:N0} 个部件   ·   {count:N0} 个三角面   ·   {bounds.SizeX:G4} × {bounds.SizeY:G4} × {bounds.SizeZ:G4}");
    }
    void Orbit(double y,double p){
        yaw.Angle=y;pitch.Angle=p;distance=4.5;
        camera.LookDirection=new Vector3D(0,0,-1);camera.Position=new Point3D(0,0,distance);
    }
    void Zoom(double ratio){distance=Math.Clamp(distance*ratio,.14,90);camera.Position=new Point3D(camera.Position.X,camera.Position.Y,distance);}
    static Material Surface(Brush color)
    {
        var group=new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(color));group.Children.Add(new SpecularMaterial(Theme.Paint("#53788792"),36));group.Freeze();return group;
    }

    static List<Piece> Load(string path,string ext,CancellationToken token,out Toolpath? toolpath)
    {

        toolpath=null;
        if(ext==".stl" && BinaryStl(path,token) is {} stl)return [stl];
        if(ext is ".3mf" or ".gcode.3mf" or ".amf")return ReadPackage(path,ext,token,out toolpath);
        using var assimp=new AssimpContext();
        using var io=new LocalFiles(path,ext);
        assimp.SetIOSystem(io);
        Assimp.Scene data;
        try{
            data=assimp.ImportFile(io.Primary,PostProcessSteps.Triangulate|PostProcessSteps.JoinIdenticalVertices|PostProcessSteps.GenerateSmoothNormals|PostProcessSteps.PreTransformVertices|PostProcessSteps.FlipUVs);
        }catch(AssimpException)when(ext is ".usd" or ".usda" or ".usdz"){return ReadAsciiUsd(path,ext);}
        var result=new List<Piece>();
        foreach(var m in data.Meshes){
            token.ThrowIfCancellationRequested();
            if(m.VertexCount==0)continue;
            if(m.VertexCount>3*FaceBudget || m.FaceCount>FaceBudget)throw new InvalidDataException("模型面数超出预览范围。");
            var mesh=new MeshGeometry3D{Positions=new Point3DCollection(m.Vertices.Select(v=>new Point3D(v.X,v.Y,v.Z)))};
            if(m.HasNormals)mesh.Normals=new Vector3DCollection(m.Normals.Select(v=>new Vector3D(v.X,v.Y,v.Z)));
            if(m.HasTextureCoords(0))mesh.TextureCoordinates=new PointCollection(m.TextureCoordinateChannels[0].Select(v=>new Point(v.X,v.Y)));
            mesh.TriangleIndices=new Int32Collection(m.Faces.Where(f=>f.IndexCount==3).SelectMany(f=>f.Indices));
            if(mesh.TriangleIndices.Count==0)continue;
            mesh.Freeze();
            Brush brush=Theme.Paint("#96B4C6");
            if(m.MaterialIndex>=0&&m.MaterialIndex<data.MaterialCount){
                var mat=data.Materials[m.MaterialIndex];
                if(mat.HasColorDiffuse){var c=mat.ColorDiffuse;brush=new SolidColorBrush(Color.FromScRgb(1,c.X,c.Y,c.Z));}
                if(mat.HasTextureDiffuse){
                    var name=mat.TextureDiffuse.FilePath;
                    var blob=data.GetEmbeddedTexture(name);
                    try{
                        using Stream? stream=blob?.HasCompressedData==true?new MemoryStream(blob.CompressedData):io.Texture(name);
                        if(stream!=null){
                            var image=new BitmapImage();image.BeginInit();image.StreamSource=stream;image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=1536;image.EndInit();image.Freeze();brush=new ImageBrush(image);
                        }
                    }catch(Exception ex)when(ex is IOException or NotSupportedException or ArgumentException){}
                }
            }
            result.Add(new Piece(string.IsNullOrWhiteSpace(m.Name)?$"部件 {result.Count+1}":m.Name,mesh,Surface(brush)));
        }
        return result;
    }
    static List<Piece> ReadAsciiUsd(string path,string ext)
    {
        using var file=File.OpenRead(path);
        using var archive=ext==".usdz"?new ZipArchive(file,ZipArchiveMode.Read,true):null;
        using var input=archive==null?file:archive.Entries.FirstOrDefault(e=>e.FullName.EndsWith(".usda",StringComparison.OrdinalIgnoreCase)&&e.Length<64000000)?.Open();
        if(input==null)throw new InvalidDataException("该 USDZ 不含可读的 USDA 场景");
        using var reader=new StreamReader(input);
        var text=reader.ReadToEnd();
        if(!text.StartsWith("#usda"))throw new InvalidDataException("无法解析此二进制 USD 文件");
        static double[] Numbers(string s,string key){
            var list=Regex.Match(s,@"\b"+key+@"\s*=\s*\[([^\]]+)\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Groups[1].Value;
            return Regex.Matches(list,@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?").Select(m=>double.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
        }
        var result=new List<Piece>();
        foreach(var block in Regex.Split(text,@"\bdef\s+Mesh\s+").Skip(1)){
            var points=Numbers(block,"points");var ids=Numbers(block,"faceVertexIndices");var sizes=Numbers(block,"faceVertexCounts");
            var geometry=new MeshGeometry3D();
            for(int i=0;i+2<points.Length;i+=3)geometry.Positions.Add(new Point3D(points[i],points[i+1],points[i+2]));
            int cursor=0;
            foreach(int n in sizes.Select(v=>(int)v)){
                if(n<0||n>ids.Length-cursor)throw new InvalidDataException("面索引无效");
                for(int j=1;j<n-1;j++)foreach(int at in new[]{cursor,cursor+j,cursor+j+1}){
                    var id=(int)ids[at];if(id<0||id>=geometry.Positions.Count)throw new InvalidDataException("顶点索引无效");
                    geometry.TriangleIndices.Add(id);
                }
                cursor+=n;
            }
            if(geometry.TriangleIndices.Count>0){geometry.Freeze();result.Add(new Piece(block.Split('"').ElementAtOrDefault(1)??"网格",geometry,Surface(Theme.Paint("#99BAC6"))));}
        }return result;
    }

    public override Task<bool> SaveAsAsync()
    {
        if(meshes.Count==0||viewport.ActualWidth<=1)return Task.FromResult(false);
        var bmp=new RenderTargetBitmap((int)viewport.ActualWidth,(int)viewport.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(viewport);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        return Export(Ui.Name(FilePath,"-视图.png"),s=>{encoder.Save(s);return Task.CompletedTask;});
    }
    async Task ExportMesh(){
        if(meshes.Count==0)return;
        var rotation=new Transform3DGroup();rotation.Children.Add(new RotateTransform3D(yaw.Clone()));rotation.Children.Add(new RotateTransform3D(pitch.Clone()));rotation.Freeze();
        var chosen=meshes.Where((_,i)=>selected<0||selected==i).ToArray();
        var origin=center;
        await Export(Ui.Name(FilePath,"-副本.obj"),stream=>Task.Run(()=>{
            using var writer=new StreamWriter(stream,new UTF8Encoding(false),65536,true);
            int offset=1;
            foreach(var piece in chosen){
                writer.WriteLine("o "+piece.Name.Replace('\n',' ').Replace('\r',' '));
                foreach(var pt in piece.Geometry.Positions){
                    var v=rotation.Transform(pt-origin)+origin;
                    writer.WriteLine(FormattableString.Invariant($"v {v.X:R} {v.Y:R} {v.Z:R}"));
                }
                var indices=piece.Geometry.TriangleIndices;
                for(int j=0;j<indices.Count;j+=3)writer.WriteLine($"f {indices[j]+offset} {indices[j+1]+offset} {indices[j+2]+offset}");
                offset+=piece.Geometry.Positions.Count;
            }
        }));
    }
    public override void Dispose(){spin.Stop();model.Children.Clear();meshes.Clear();base.Dispose();}

    sealed class LocalFiles(string source,string extension):IOSystem
    {
        internal string Primary {get;}=Path.ChangeExtension(Path.GetFullPath(source),extension);
        readonly string root=Path.GetDirectoryName(Path.GetFullPath(source))!+Path.DirectorySeparatorChar;
        internal Stream? Texture(string path)
        {
            try{
                if(path.StartsWith("\\\\")||path.StartsWith("//"))return null;
                var full=Path.GetFullPath(path,root);
                if(!full.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!File.Exists(full))return null;
                return File.Open(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            }catch(Exception){return null;}
        }
        public override IOStream OpenFile(string path,FileIOMode mode)
        {
            if(mode is not(FileIOMode.Read or FileIOMode.ReadText or FileIOMode.ReadBinary))return null!;
            var stream=Texture(string.Equals(path,Primary,StringComparison.OrdinalIgnoreCase)?source:path);
            return stream==null?null!:new AssetStream(path,mode,stream);
        }
    }
    sealed class AssetStream(string path,FileIOMode mode,Stream source):IOStream(path,mode)
    {
        public override bool IsValid=>source.CanRead;
        public override long Read(byte[] data,long count)=>source.Read(data,0,(int)Math.Min(count,data.Length));
        public override long Write(byte[] data,long count)=>0;
        public override long GetPosition()=>source.Position;
        public override long GetFileSize()=>source.Length;
        public override void Flush(){}
        public override ReturnCode Seek(long position,Origin origin){
            try{source.Seek(position,(SeekOrigin)(int)origin);return ReturnCode.Success;}catch(IOException){return ReturnCode.Failure;}
        }
        public override void Close(){source.Dispose();base.Close();}
    }
}
