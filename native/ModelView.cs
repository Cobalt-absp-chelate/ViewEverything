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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Assimp;
using Material=System.Windows.Media.Media3D.Material;
using Color=System.Windows.Media.Color;

namespace ViewEverything.Native;

internal sealed partial class ModelView:PrintDocument
{
    readonly Viewport3D viewport=new(){ClipToBounds=true,IsHitTestVisible=false};
    readonly OrthographicCamera camera=new(){UpDirection=new Vector3D(0,1,0),Position=new Point3D(0,0,4),
        LookDirection=new Vector3D(0,0,-1),NearPlaneDistance=.1,FarPlaneDistance=8};
    readonly Model3DGroup stage=new(),model=new();
    readonly AxisAngleRotation3D pitch=new(new Vector3D(1,0,0),22);
    readonly AxisAngleRotation3D yaw=new(new Vector3D(0,1,0),-28);
    readonly bool zUp;
    internal Border Backdrop {get;}=new(){Background=new LinearGradientBrush(Color.FromRgb(247,249,250),Color.FromRgb(207,218,224),90)};
    readonly ComboBox parts=new(){Width=184,VerticalAlignment=VerticalAlignment.Center};
    readonly List<Piece> meshes=new();
    readonly Dictionary<int,Material> assigned=new();
    double radius=1;
    Point3D center;
    int selected=-1;
    bool showingPath;
    internal bool DisplayingToolpath=>showingPath;
    internal long CacheBytes=>meshes.Select(p=>p.Geometry).Distinct().Sum(g=>48L*g.Positions.Count+4L*g.TriangleIndices.Count);
    static readonly SemaphoreSlim Imports=new(1,1);
    record Piece(string Name,MeshGeometry3D Geometry,Material Surface,Vector3D Offset=default,bool Solid=false,string? Unit=null);

    internal ModelView(string path,bool preview,string detectedExtension):base(path,preview)
    {
        Tools.Children.Add(parts);
        parts.SelectionChanged+=(_,_)=>{selected=parts.SelectedIndex-1;Redraw();};
        Tools.Children.Add(Commands.Split());
        zUp=detectedExtension is ".3mf" or ".gcode.3mf" or ".amf" or ".stl" or ".dxf";
        Tool("正视",()=>TurnTo(0,0));Tool("俯视",()=>TurnTo(0,90));Tool("右视",()=>TurnTo(-90,0));Tool("复位",ResetCamera);
        Tool("自动旋转",ToggleSpin);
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
        var bg=new Grid{Background=Brushes.Transparent};
        bg.Children.Add(Backdrop);
        Layout.Children.Add(bg);AddGuides(bg);
        viewport.Camera=camera;

        stage.Children.Add(new AmbientLight(Color.FromRgb(107,111,118)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(162,161,159),new Vector3D(.6,-.8,-1)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(99,110,127),new Vector3D(-1,.35,.7)));
        stage.Children.Add(model);
        viewport.Children.Add(new ModelVisual3D{Content=stage});
        BindCamera(bg);
        Notice("正在读取模型…");
        if(detectedExtension is ".3mf" or ".gcode.3mf"){
            _=Run(()=>OpenProject(bg,detectedExtension));
            return;
        }
        _=Run(async()=>{
            var token=Lifetime.Token;
            await Imports.WaitAsync(token);
            List<Piece> imported;

            try{
                imported=await Task.Run(()=>Load(path,detectedExtension,token),token);
            }finally{Imports.Release();}
            if(token.IsCancellationRequested)return;
            meshes.AddRange(imported);
            if(meshes.Count==0)throw new InvalidDataException("未找到可显示的三角网格");
            parts.ItemsSource=new[]{"全部部件"}.Concat(meshes.Select(m=>m.Name));
            parts.SelectedIndex=0;
        });
    }

    public override void SetTopInset(double dips)
    {
        if(showingPath)base.SetTopInset(dips);
        else projection.Margin=new Thickness(0,dips,0,0);
    }
    void Redraw()
    {
        guidesReady=false;
        model.Children.Clear();
        long count=0;
        for(int i=0;i<meshes.Count;i++){
            if(selected>=0&&i!=selected)continue;
            var part=meshes[i];var material=assigned.GetValueOrDefault(i,part.Surface);
            var node=new GeometryModel3D(part.Geometry,material){BackMaterial=part.Solid?null:material};

            if(part.Offset!=default)node.Transform=new TranslateTransform3D(part.Offset);
            node.Freeze();
            model.Children.Add(node);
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
        if(zUp)group.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1,0,0),-90)));
        group.Children.Add(new RotateTransform3D(yaw));group.Children.Add(new RotateTransform3D(pitch));
        model.Transform=group;
        floorCenter=zUp?new Point3D(center.X,center.Y,bounds.Z):new Point3D(center.X,bounds.Y,center.Z);
        declaredUnit=meshes[Math.Max(0,selected)].Unit;
        dimensions=$"{model.Children.Count:N0} 个部件   ·   {count:N0} 个三角面   ·   {bounds.SizeX:G4} × {bounds.SizeY:G4} × {bounds.SizeZ:G4}";
        ShowDimensions();
        guidesReady=true;
        Orbit(yaw.Angle,pitch.Angle);
    }
    static Material PrintSurface(Brush color)
    {
        var matte=new DiffuseMaterial(color);
        matte.Freeze();
        return matte;
    }
    static Material Surface(Brush color)
    {
        var group=new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(color));

        group.Children.Add(new SpecularMaterial(Theme.Paint("#28405260"),24));group.Freeze();return group;
    }

    static List<Piece> Load(string path,string ext,CancellationToken token)
    {
        if(ext==".stl" && BinaryStl(path,token) is {} stl)return [stl];
        if(ext==".amf")return ReadPackage(path,ext,token);
        using var assimp=new AssimpContext();
        using var io=new LocalFiles(path,ext);
        assimp.SetIOSystem(io);
        Assimp.Scene data;
        try{
            data=assimp.ImportFile(io.Primary,PostProcessSteps.Triangulate|PostProcessSteps.JoinIdenticalVertices|PostProcessSteps.PreTransformVertices|PostProcessSteps.FlipUVs);
        }catch(AssimpException)when(ext is ".usd" or ".usda" or ".usdz"){return ReadAsciiUsd(path,ext,token);}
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
            if(!m.HasNormals || ext==".stl")mesh=WithNormals(mesh,token);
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
            result.Add(new Piece(string.IsNullOrWhiteSpace(m.Name)?$"部件 {result.Count+1}":m.Name,mesh,Surface(brush),Unit:ext is ".glb" or ".gltf"?"m":null));
        }
        return result;
    }
    static List<Piece> ReadAsciiUsd(string path,string ext,CancellationToken token)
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
            if(geometry.TriangleIndices.Count>0){geometry=WithNormals(geometry,token);geometry.Freeze();result.Add(new Piece(block.Split('"').ElementAtOrDefault(1)??"网格",geometry,Surface(Theme.Paint("#99BAC6"))));}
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
        var rotation=new Transform3DGroup();
        if(zUp)rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1,0,0),-90)));
        rotation.Children.Add(new RotateTransform3D(yaw.Clone()));rotation.Children.Add(new RotateTransform3D(pitch.Clone()));
        if(zUp)rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1,0,0),90)));
        rotation.Freeze();
        var chosen=meshes.Where((_,i)=>selected<0||selected==i).ToArray();
        var origin=center;
        await Export(Ui.Name(FilePath,"-副本.obj"),stream=>Task.Run(()=>{
            using var writer=new StreamWriter(stream,new UTF8Encoding(false),65536,true);
            int offset=1;
            foreach(var piece in chosen){
                writer.WriteLine("o "+piece.Name.Replace('\n',' ').Replace('\r',' '));
                foreach(var pt in piece.Geometry.Positions){
                    var v=rotation.Transform(pt+piece.Offset-origin)+origin;
                    writer.WriteLine(FormattableString.Invariant($"v {v.X:R} {v.Y:R} {v.Z:R}"));
                }
                var indices=piece.Geometry.TriangleIndices;
                for(int j=0;j<indices.Count;j+=3)writer.WriteLine($"f {indices[j]+offset} {indices[j+1]+offset} {indices[j+2]+offset}");
                offset+=piece.Geometry.Positions.Count;
            }
        }));
    }
    public override void Dispose(){plateJob?.Cancel();StopMotion();model.Children.Clear();meshes.Clear();base.Dispose();}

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
