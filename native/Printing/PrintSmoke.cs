#if DEBUG
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    static async Task CheckModelGuides(Desktop app,string folder,Action<bool,string> check,Func<Workspace,string,Task> shot)
    {
        var sample=Environment.GetEnvironmentVariable("VE_GUIDE_SAMPLE")??Path.Combine(folder,"case.stl");
        app.Update(app.Settings with{theme="liquid"});
        foreach(bool quick in new[]{false,true}){
            if(quick)app.Preview([sample],new System.Drawing.Rectangle(100,100,48,48));
            var w=quick?app.Quick!:app.NewWindow();
            if(!quick){w.Add(sample);w.Raise();}
            try{
                var view=(ModelView)w.CurrentFile!.View!;
                await WaitUntil(()=>view.TestProjectMesh && view.IsLoaded,"guides loaded");
                await shot(w,quick?"axes-quick":"axes-editor");
                await view.CheckGuides(check);
                await shot(w,quick?"axes-side":"axes-top");
            }finally{w.ForceClose();}
        }
        app.Update(app.Settings with{theme="minimal"});
    }

    static async Task CheckPlateSwitching(Desktop app,string folder,Action<bool,string> check)
    {
        var window=app.NewWindow();
        try{
            window.Raise();
            window.Add(Path.Combine(folder,"bambu-multi.dat"));
            var view=(ModelView)window.CurrentFile!.View!;
            await WaitUntil(()=>view.TestPlateReady,"first sliced plate");
            var picker=view.CommandBar is Panel bar ? bar.Children.OfType<ComboBox>().First() : throw new InvalidOperationException();
            picker.SelectedIndex=1;
            await WaitUntil(()=>view.TestProjectMesh,"all models");
            check(view.TestProjectMesh,"switch from plate to project mesh");
            view.CheckCamera(check);
            picker.SelectedIndex=2;
            picker.SelectedIndex=4;
            picker.SelectedIndex=3;
            await WaitUntil(()=>view.TestPlateReady && Visuals<Slider>(view.CommandBar).Any(s=>s.Maximum==2),"latest plate after rapid switching");
            check(picker.SelectedIndex==3,"latest plate wins");
            window.Add(Path.Combine(folder,"bambu-thumbnail.dat"));
            var onlyImage=(ModelView)window.CurrentFile!.View!;
            await WaitUntil(()=>onlyImage.TestPlateImage,"missing mesh thumbnail fallback");
            check(onlyImage.TestPlateImage,"missing mesh uses embedded preview");
        }finally{window.ForceClose();}
    }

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
        var copies=Path.Combine(folder,"copies.3mf");
        using(var zip=new ZipArchive(File.Create(copies),ZipArchiveMode.Create)){
            Write(zip,"3D/3dmodel.model","<model unit='inch'><resources><object id='1'><mesh><vertices><vertex x='0' y='0' z='0'/><vertex x='1' y='0' z='0'/><vertex x='0' y='1' z='0'/></vertices><triangles><triangle v1='0' v2='1' v3='2'/></triangles></mesh></object></resources><build>"+
                string.Concat(Enumerable.Range(0,100).Select(i=>$"<item objectid='1' transform='1 0 0 0 1 0 0 0 1 {i} 0 0'/>"))+"</build></model>");
        }
        ModelView.TestCopies(copies,check);
        var plate=Path.Combine(folder,"plate.gcode.3mf");
        using(var archive=new ZipArchive(File.Create(plate),ZipArchiveMode.Create))
            Write(archive,"Metadata/plate_1.gcode",commands);
        check(ModelView.TestModel(plate)==(0,0d,2),"3MF sliced plate");

        var project=Path.Combine(folder,"bambu-multi.dat");
        File.Copy(package,project,true);
        using(var archive=ZipFile.Open(project,ZipArchiveMode.Update)){
            Write(archive,"Metadata/plate_10.gcode",commands);
            Write(archive,"Metadata/project_settings.config","{\"filament_colour\":[\"#3388AA\",\"#EEAA00\"]}");
            Write(archive,"Metadata/plate_2.gcode","G90\nG1 X1 Y1 Z3 E1\nG1 X2 Y2 E3");
            Write(archive,"Metadata/model_settings.config","""
                <config><object id="1"><metadata key="name" value="外壳"/><metadata key="extruder" value="2"/></object>
                <plate><metadata key="plater_id" value="2"/><metadata key="plater_name" value="装配"/>
                <model_instance><metadata key="object_id" value="1"/><metadata key="instance_id" value="0"/></model_instance></plate>
                <plate><metadata key="plater_id" value="10"/><metadata key="plater_name" value="支架"/></plate></config>
                """);
            using var png=archive.CreateEntry("Metadata/plate_10.png").Open();
            var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(2,2,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[16],8);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));encoder.Save(png);
        }
        ModelView.TestProject(project,check);
        using(var archive=new ZipArchive(File.Create(Path.Combine(folder,"bambu-thumbnail.dat")),ZipArchiveMode.Create)){
            Write(archive,"3D/3dmodel.model","<model><build/></model>");
            Write(archive,"Metadata/model_settings.config","<config/>");
            using var sourceArchive=ZipFile.OpenRead(project);
            using var sourcePng=sourceArchive.GetEntry("Metadata/plate_10.png")!.Open();
            using var png=archive.CreateEntry("Metadata/plate_10.png").Open();
            sourcePng.CopyTo(png);
        }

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
    internal async Task CheckGuides(Action<bool,string> check)
    {
        check(ground.IsVisible && compass.IsVisible && guidesReady,"floor and axes enabled");
        check(Math.Abs(floorCenter.Z-meshes.Min(p=>p.Geometry.Bounds.Z+p.Offset.Z))<.0001,"grid at bottom of print");
        check(lastStep>0 && scaleLabel.IsVisible && Unit=="模型单位","unitless STL scale");
        chosenUnit="mm";ShowDimensions();UpdateGuides();
        check(scaleLabel.Content.ToString()!.Contains(" mm"),"assigned STL grid units");
        var controls=((StackPanel)((Border)projection.Children[3]).Child).Children.OfType<Button>().Where(b=>b!=scaleLabel).ToArray();
        void Click(int i)=>controls[i].RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Click(0);
        check(!ground.IsVisible && !scaleLabel.IsVisible && compass.IsVisible,"grid toggled independently");
        Click(0);Click(1);
        check(ground.IsVisible && !compass.IsVisible,"axes toggled independently");
        Click(1);
        double before=lastStep;
        zoom=targetZoom=.25;
        ApplyCamera();
        check(lastStep<before,"scale tracks zoom");
        foreach(int axis in new[]{0,1,2}){
            if(axis==0)compass.ClickAxis(2);
            compass.ClickAxis(axis);
            for(int i=0;i<100 && turnStart!=0;i++)await Task.Delay(16);
            var direction=new System.Windows.Media.Media3D.Vector3D(axis==0?1:0,axis==1?1:0,axis==2?1:0);
            check(turnStart==0 && model.Transform.Transform(direction).Z*radius>.99999 && zoom==.25,
                $"click {"XYZ"[axis]} faces positive axis and preserves zoom");
        }
        Orbit(0,Preview?0:90);
    }

    internal void CheckCamera(Action<bool,string> check)
    {
        check(Unit=="mm","3MF default millimeters");

        Orbit(0,0);
        var up=model.Transform.Transform(new System.Windows.Media.Media3D.Vector3D(0,0,1));
        var front=model.Transform.Transform(new System.Windows.Media.Media3D.Vector3D(0,-1,0));
        check(up.Y>0 && Math.Abs(up.Z)<1e-8 && front.Z>0,"3MF front faces negative Y with Z up");
        Orbit(0,90);
        var back=model.Transform.Transform(new System.Windows.Media.Media3D.Vector3D(0,1,0));
        up=model.Transform.Transform(new System.Windows.Media.Media3D.Vector3D(0,0,1));
        check(back.Y>0 && up.Z>0 && Math.Abs(up.Y)<1e-8,"3MF top faces positive Z with Y up");
        Orbit(-90,0);
        check(model.Transform.Transform(new System.Windows.Media.Media3D.Vector3D(1,0,0)).Z>0,"3MF right faces positive X");
        ResetCamera();
    }
    internal bool TestPlateReady=>showingPath && plateJob==null && Layout.Children.Count>0 && Layout.Children[^1] is not TextBlock;
    internal bool TestProjectMesh=>!showingPath && meshes.Count>0 && plateJob==null;
    internal bool TestPlateImage=>plateJob==null && Layout.Children.OfType<Image>().Any(i=>i.Source!=null);
    internal static void TestCopies(string path,Action<bool,string> check)
    {
        var parts=ReadPackage(path,".3mf",CancellationToken.None);
        check(parts.All(p=>p.Unit=="in"),"3MF declared inches");
        check(parts.Count==100 && parts.All(p=>ReferenceEquals(p.Geometry,parts[0].Geometry)) &&
            parts.Select(p=>p.Offset.X).SequenceEqual(Enumerable.Range(0,100).Select(i=>(double)i)),"100 translated instances share one mesh");
    }

    internal static void TestProject(string path,Action<bool,string> check)
    {
        var token=CancellationToken.None;
        var project=IndexProject(path,".gcode.3mf",token);
        check(project.Items[0].Plate?.Number==2 && project.Items[0].Mode==ProjectMode.Path,"numeric plate order");
        check(project.Colors["1"]=="#EEAA00","Bambu filament assignment");
        var first=project.Items[0];
        check(ReadProjectItem(path,project,first,token) is Toolpath {Layers.Count:1},"Bambu plate 2 toolpath");
        var second=project.Items.Find(i=>i.Mode==ProjectMode.Path && i.Plate?.Number==10)!;
        check(ReadProjectItem(path,project,second,token) is Toolpath {Layers.Count:2},"Bambu plate 10 toolpath");
        var model=project.Items.Find(i=>i.Mode==ProjectMode.Model && i.Plate?.Number==2)!;
        var pieces=(System.Collections.Generic.List<Piece>)ReadProjectItem(path,project,model,token);
        check(pieces.Count==1 && pieces[0].Name=="外壳" && model.Plate?.Name=="装配","project plate and object names");
        var preview=project.Items.Find(i=>i.Mode==ProjectMode.Thumbnail)!;
        check(ReadProjectItem(path,project,preview,token) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:2},"Bambu embedded plate thumbnail");
    }

    internal static (int Parts,double X,int Layers) TestModel(string path,string? type=null)
    {
        type??=FileProbe.Detect(path);
        if(type is ".3mf" or ".gcode.3mf"){
            var project=IndexProject(path,type,CancellationToken.None);
            var value=ReadProjectItem(path,project,project.Items[0],CancellationToken.None);
            if(value is Toolpath toolpath)return (0,0d,toolpath.Layers.Count);
            var model=(System.Collections.Generic.List<Piece>)value;
            return (model.Count,(model[0].Geometry.Positions[0]+model[0].Offset).X,0);
        }
        var pieces=Load(path,type,CancellationToken.None);
        return (pieces.Count,pieces.Count>0?pieces[0].Geometry.Positions[0].X:0,0);
    }
}
#endif
