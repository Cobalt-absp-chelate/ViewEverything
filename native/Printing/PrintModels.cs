using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Xml;

namespace ViewEverything.Native;

internal sealed partial class ModelView
{
    private const int FaceBudget=2_000_000;
    private static Piece? BinaryStl(string path,CancellationToken token)
    {
        using var input=File.OpenRead(path);
        if(input.Length<84)return null;
        input.Position=80;
        using var reader=new BinaryReader(input);
        uint count=reader.ReadUInt32();
        if(count==0 || input.Length!=84+50L*count)return null;
        if(count>FaceBudget)throw new InvalidDataException("STL 三角面数量超出预览范围。");
        int size=(int)count*3;
        var points=new Point3DCollection(size);

        Span<byte> facet=stackalloc byte[50];
        for(int i=0;i<count;i++){
            if((i&2047)==0)token.ThrowIfCancellationRequested();
            input.ReadExactly(facet);
            for(int j=12;j<48;j+=12){
                float x=BitConverter.ToSingle(facet[j..]),y=BitConverter.ToSingle(facet[(j+4)..]),z=BitConverter.ToSingle(facet[(j+8)..]);
                if(!float.IsFinite(x+y+z))throw new InvalidDataException("无效的 STL 顶点。");
                points.Add(new Point3D(x,y,z));
            }
        }
        var geometry=BuildNormals(new MeshGeometry3D{Positions=points},token,false,out bool solid);
        geometry.Freeze();
        var piece=new Piece(Path.GetFileNameWithoutExtension(path),geometry,PrintSurface(Theme.Paint("#82A9BF")),Solid:solid);
        if(piece.Geometry.TriangleIndices.Count==0)throw new InvalidDataException("STL 文件缺少有效三角面。");
        return piece;
    }

    private sealed record Instance(string File,string Id,Matrix3D Transform);
    // Parsing a half-million coordinates into a growing WPF collection repeatedly
    // copies its backing store. Small fixed pages keep temporary geometry off the LOH.
    private sealed class MeshPages<T> : IReadOnlyList<T> where T:struct
    {
        const int Shift=11,PageSize=1<<Shift;
        readonly List<T[]> pages=[];
        public int Count{get;private set;}
        public T this[int index]=>pages[index>>Shift][index&(PageSize-1)];
        internal void Add(T value){
            int slot=Count&(PageSize-1);
            if(slot==0)pages.Add(new T[Count==0?16:PageSize]);
            else if(slot==pages[^1].Length){
                var first=pages[0];
                Array.Resize(ref first,slot*2);
                pages[0]=first;
            }
            pages[^1][slot]=value;
            Count++;
        }
        public IEnumerator<T> GetEnumerator(){for(int i=0;i<Count;i++)yield return this[i];}
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    private sealed class PartData(string name)
    {
        internal readonly string Name=name;
        internal readonly MeshPages<Point3D> Points=new();
        internal readonly MeshPages<int> Faces=new();
        internal readonly List<Instance> Components=[];
    }
    private static double Number(string? value)
    {
        if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) || !double.IsFinite(n) || Math.Abs(n)>1e10)
            throw new InvalidDataException("模型坐标无效。");
        return n;
    }
    private static Matrix3D ParseTransform(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return Matrix3D.Identity;
        var m=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
        if(m.Length!=12)throw new InvalidDataException("模型变换矩阵无效。");
        return new(m[0],m[1],m[2],0,m[3],m[4],m[5],0,m[6],m[7],m[8],0,m[9],m[10],m[11],1);
    }
    private static List<Piece> ReadPackage(string path,string ext,CancellationToken token,Plate? plate=null,Project? project=null)
    {

        using var input=File.OpenRead(path);
        bool packed=input.ReadByte()=='P' && input.ReadByte()=='K';
        input.Position=0;
        using var zip=packed?new ZipArchive(input,ZipArchiveMode.Read,true):null;
        var models=new Dictionary<(string,string),PartData>();
        var build=new List<Instance>();
        var files=new HashSet<string>();
        int totalFaces=0,totalPoints=0,instances=0;
        long bytes=0;
        string root="";
        string? unit=null;
        string Normalize(string file)=>file.Replace('\\','/').TrimStart('/').ToLowerInvariant();
        if(zip!=null){
            if(zip.Entries.Count>20000)throw new InvalidDataException("模型包内文件过多。");
            var paths=zip.Entries.Where(e=>e.FullName.EndsWith(ext==".amf"?".amf":".model",StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e=>Normalize(e.FullName)=="3d/3dmodel.model").ToArray();
            foreach(var entry in paths){
                token.ThrowIfCancellationRequested();
                string file=Normalize(entry.FullName);
                if(root=="")root=file;
                if((bytes+=entry.Length)>512L*1024*1024)throw new InvalidDataException("模型数据超出预览范围。");
                using var content=entry.Open();
                Parse(file,content);
            }

        }else Parse("",input);
        if(build.Count==0)
            foreach(var key in models.Keys.Where(k=>k.Item1==root))
                build.Add(new(key.Item1,key.Item2,Matrix3D.Identity));
        var result=new List<Piece>();
        var shared=new Dictionary<(PartData,Matrix3D),(MeshGeometry3D Geometry,bool Solid)>();
        var materials=new Dictionary<string,System.Windows.Media.Media3D.Material>(StringComparer.OrdinalIgnoreCase);
        int visits=0,faces=0,points=0;
        var seen=new Dictionary<string,int>();
        foreach(var item in build){
            int occurrence=seen.GetValueOrDefault(item.Id);
            seen[item.Id]=occurrence+1;
            if(plate!=null && !plate.Instances.Contains((item.Id,occurrence)))continue;
            Expand(item,Matrix3D.Identity,0,item.Id);
        }
        return result;

        void Expand(Instance item,Matrix3D parent,int depth,string objectId)
        {
            token.ThrowIfCancellationRequested();
            if(++visits>20000 || depth>40)throw new InvalidDataException("模型组件嵌套过多。");
            if(!models.TryGetValue((item.File,item.Id),out var part))return;
            var transform=item.Transform*parent;
            if(part.Faces.Count!=0){
                if((faces+=part.Faces.Count/3)>FaceBudget || (points+=part.Points.Count)>FaceBudget*3)
                    throw new InvalidDataException("模型面数超出预览范围。");
                // Translation neither changes normals nor needs another vertex buffer.
                var offset=new Vector3D(transform.OffsetX,transform.OffsetY,transform.OffsetZ);
                if(!double.IsFinite(offset.X+offset.Y+offset.Z))throw new InvalidDataException("模型偏移无效。");
                var linear=transform;
                linear.OffsetX=linear.OffsetY=linear.OffsetZ=0;
                if(!shared.TryGetValue((part,linear),out var cached)){
                    var positions=part.Points;
                    if(!linear.IsIdentity){
                        positions=new MeshPages<Point3D>();
                        foreach(var original in part.Points){
                            if((positions.Count&2047)==0)token.ThrowIfCancellationRequested();
                            positions.Add(linear.Transform(original));
                        }
                    }
                    var geometry=BuildNormals(positions,part.Faces,new PointCollection(),token,linear.Determinant<0,out bool solid);
                    geometry.Freeze();
                    shared.Add((part,linear),cached=(geometry,solid));
                }
                if(cached.Geometry.TriangleIndices.Count!=0){
                    var color=project?.Colors.GetValueOrDefault(objectId)??"#82A9BF";
                    if(!materials.TryGetValue(color,out var material))
                        materials.Add(color,material=PrintSurface(Theme.Paint(color)));
                    result.Add(new Piece(project?.Names.GetValueOrDefault(objectId)??part.Name,cached.Geometry,material,offset,cached.Solid,unit));
                }
            }
            foreach(var instance in part.Components)Expand(instance,transform,depth+1,objectId);
        }
        void Parse(string file,Stream stream)
        {
            if(!files.Add(file))throw new InvalidDataException("模型部件重名。");
            using var xml=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=512L*1024*1024,IgnoreComments=true,IgnoreWhitespace=true});
            PartData? part=null;
            int ticks=0;
            double x=0,y=0,z=0;
            int a=0,b=0,c=0;
            bool amf=ext==".amf";
            while(xml.Read()){
                if((++ticks&2047)==0)token.ThrowIfCancellationRequested();
                if(xml.NodeType==XmlNodeType.EndElement){
                    if(xml.LocalName=="object")part=null;
                    else if(amf && xml.LocalName=="coordinates")Point(x,y,z);
                    else if(amf && xml.LocalName=="triangle")Face(a,b,c);
                    continue;
                }
                if(xml.NodeType!=XmlNodeType.Element)continue;
                string name=xml.LocalName;
                if(xml.Depth==0 && file==root){
                    unit=xml.GetAttribute("unit")?.Trim().ToLowerInvariant() switch{
                        null or "millimeter" or "mm"=>"mm","micron" or "micrometer"=>"µm",
                        "centimeter" or "cm"=>"cm","meter" or "m"=>"m","inch" or "in"=>"in",
                        "foot" or "feet"=>"ft",_=>null};
                }
                if(name=="object"){
                    var id=xml.GetAttribute("id")??models.Count.ToString(CultureInfo.InvariantCulture);
                    if(models.Count>=20000)throw new InvalidDataException("模型部件过多。");
                    models[(file,id)]=part=new PartData(xml.GetAttribute("name")??"部件 "+id);
                }else if(!amf && name is "component" or "item"){
                    if(++instances>20000)throw new InvalidDataException("模型组件过多。");
                    string? target=null;
                    var id=xml.GetAttribute("objectid")??"";
                    var matrix=ParseTransform(xml.GetAttribute("transform"));
                    if(xml.MoveToFirstAttribute()){
                        do{if(xml.LocalName=="path")target=xml.Value;}while(xml.MoveToNextAttribute());
                        xml.MoveToElement();
                    }
                    var reference=file;
                    if(target!=null){
                        reference=Normalize(target);
                        if(!target.StartsWith('/') && !reference.StartsWith("3d/") && file.Contains('/'))
                            reference=file[..(file.LastIndexOf('/')+1)]+reference;
                    }
                    var instance=new Instance(reference,id,matrix);
                    if(name=="component")part?.Components.Add(instance);
                    else if(file==root)build.Add(instance);
                }else if(part!=null && !amf){
                    if(name=="vertex")Point(Number(xml.GetAttribute("x")),Number(xml.GetAttribute("y")),Number(xml.GetAttribute("z")));
                    if(name=="triangle")Face(Index("v1"),Index("v2"),Index("v3"));
                }else if(part!=null && amf && name is "x" or "y" or "z" or "v1" or "v2" or "v3"){
                    string value=xml.ReadString();
                    switch(name){
                        case "x":x=Number(value);break;
                        case "y":y=Number(value);break;
                        case "z":z=Number(value);break;
                        case "v1":a=ParseIndex(value);break;
                        case "v2":b=ParseIndex(value);break;
                        case "v3":c=ParseIndex(value);break;
                    }
                }
            }
            int Index(string key)=>ParseIndex(xml.GetAttribute(key));
            int ParseIndex(string? value)=>int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)?n:-1;
            void Point(double px,double py,double pz)
            {
                if(part==null || ++totalPoints>FaceBudget*3)throw new InvalidDataException("模型顶点过多。");
                part.Points.Add(new Point3D(px,py,pz));
            }
            void Face(int i,int j,int k)
            {
                if(part==null || Math.Min(i,Math.Min(j,k))<0 || Math.Max(i,Math.Max(j,k))>=part.Points.Count)
                    throw new InvalidDataException("模型顶点索引无效。");
                if(++totalFaces>FaceBudget)throw new InvalidDataException("模型三角面过多。");
                part.Faces.Add(i);part.Faces.Add(j);part.Faces.Add(k);
            }
        }
    }
}
