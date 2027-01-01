#if DEBUG
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    internal static void CheckPrinting(string folder,Action<bool,string> check)
    {
        const string commands="""
            G21
            G90
            M83
            G0 X10 Y10 Z0.2
            G1X20Y10E1
            G1 X20 Y20 E1
            G92 E0
            G0 Z0.4
            G3 X10 Y20 I-5 J0 E2
            G91
            G1 Y-10 E0.5 (wall)
            """;
        check(PrintFormats.Detect([],commands,commands.Length)==".gcode","G-code identification");
        var file=Path.Combine(folder,"shell.gcode");
        File.WriteAllText(file,commands);
        using var source=File.OpenRead(file);
        var path=Toolpath.Read(source,CancellationToken.None);
        check(path.Layers.Count==2 && path.Layers[0].Lines.Count==2 && path.Layers[1].Lines.Count>4 &&
            path.Layers[1].Lines[^1].Y2==10 && path.MaxY>24.8,"G-code extrusion, arc and relative moves");

        static void Write(ZipArchive zip,string name,string value){
            using var stream=zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(value));
        }
        var package=Path.Combine(folder,"assembly.3mf");
        using(var archive=new ZipArchive(File.Create(package),ZipArchiveMode.Create)){
            Write(archive,"3D/3dmodel.model","""
                <model xmlns:p="http://schemas.microsoft.com/3dmanufacturing/production/2015/06"><resources>
                <object id="1"><components><component p:path="/3D/Objects/case.model" objectid="4" transform="1 0 0 0 1 0 0 0 1 2 0 0"/></components></object>
                </resources><build><item objectid="1" transform="1 0 0 0 1 0 0 0 1 3 0 0"/></build></model>
                """);
            Write(archive,"3D/Objects/case.model","""
                <model><resources><object id="4"><mesh><vertices>
                <vertex x="0" y="0" z="0"/><vertex x="1" y="0" z="0"/><vertex x="0" y="1" z="0"/>
                </vertices><triangles><triangle v1="0" v2="1" v3="2"/></triangles></mesh></object></resources></model>
                """);
        }
        check(ModelView.TestModel(package)==(1,5d,0),"3MF external meshes and nested transforms");
        var plate=Path.Combine(folder,"plate.gcode.3mf");
        using(var archive=new ZipArchive(File.Create(plate),ZipArchiveMode.Create))
            Write(archive,"Metadata/plate_1.gcode",commands);
        check(ModelView.TestModel(plate)==(0,0d,2),"3MF sliced plate");

        var stl=Path.Combine(folder,"case.stl");
        using(var writer=new BinaryWriter(File.Create(stl))){
            writer.Write(new byte[80]);writer.Write(1);writer.Write(new byte[12]);
            foreach(float coord in new float[]{2,0,0,3,0,0,2,1,1})writer.Write(coord);
            writer.Write((ushort)0);
        }
        var binary=File.ReadAllBytes(stl);
        check(PrintFormats.Detect(binary,"",binary.Length)==".stl" && ModelView.TestModel(stl)==(1,2d,0),"binary STL");
        var renamed=Path.Combine(folder,"renamed-object.dat");
        const string obj="v 0 0 0\nv 2 0 0\nv 0 2 0\nf 1 2 3\n";
        File.WriteAllText(renamed,obj);
        check(PrintFormats.Detect([],obj,obj.Length)==".obj" && ModelView.TestModel(renamed,".obj").Parts==1,"renamed OBJ with virtual file access");
        var amf=Path.Combine(folder,"case.amf");
        File.WriteAllText(amf,"""
            <amf><object id="0"><mesh><vertices>
            <vertex><coordinates><x>1</x><y>0</y><z>0</z></coordinates></vertex>
            <vertex><coordinates><x>2</x><y>0</y><z>0</z></coordinates></vertex>
            <vertex><coordinates><x>1</x><y>2</y><z>3</z></coordinates></vertex>
            </vertices><volume><triangle><v1>0</v1><v2>1</v2><v3>2</v3></triangle></volume></mesh></object></amf>
            """);
        check(ModelView.TestModel(amf)==(1,1d,0),"AMF triangle mesh");
    }
}

internal sealed partial class ModelView
{
    internal static (int Parts,double X,int Layers) TestModel(string path,string? type=null)
    {
        var pieces=Load(path,type??FileProbe.Detect(path),CancellationToken.None,out var gcode);
        return (pieces.Count,pieces.Count>0?pieces[0].Geometry.Positions[0].X:0,gcode?.Layers.Count??0);
    }
}
#endif
