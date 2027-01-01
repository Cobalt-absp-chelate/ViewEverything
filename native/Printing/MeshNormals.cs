using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ViewEverything.Native;

internal sealed partial class ModelView
{
    internal static MeshGeometry3D WithNormals(MeshGeometry3D mesh,CancellationToken token)
        => BuildNormals(mesh,token,false);

    // Join corners through smooth shared edges only. Flat facets stay independent
    // across creases; touching shells that share just a point remain separate.
    static MeshGeometry3D BuildNormals(MeshGeometry3D mesh,CancellationToken token,bool mirrored)
    {
        token.ThrowIfCancellationRequested();
        var points=mesh.Positions;
        var indices=mesh.TriangleIndices;
        var uv=mesh.TextureCoordinates;
        bool textured=uv.Count==points.Count && points.Count!=0;
        int count=indices.Count==0?points.Count:indices.Count;
        if(count%3!=0 || count>3*FaceBudget || points.Count>3*FaceBudget)
            throw new InvalidDataException("模型三角网格超出预览范围。");

        // The same scratch table serves three passes: vertex weld, duplicate
        // removal and edge lookup. Entries store indices into existing buffers.
        int[] slots=new int[Math.Max(points.Count,count)*4/3+7];
        int[] welded=new int[points.Count];
        int Slot(int hash)=>(int)((uint)hash%(uint)slots.Length);
        int Next(int slot)=>slot+1==slots.Length?0:slot+1;
        for(int i=0;i<points.Count;i++){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            var p=points[i];
            if(!double.IsFinite(p.X+p.Y+p.Z))throw new InvalidDataException("无效的模型顶点。");
            int slot=Slot(HashCode.Combine(p.X,p.Y,p.Z));
            while(slots[slot]!=0 && points[slots[slot]-1]!=p)slot=Next(slot);
            if(slots[slot]==0)slots[slot]=i+1;
            welded[i]=slots[slot]-1;
        }

        Array.Clear(slots);
        var corners=new int[count];
        var faces=new Vector3D[count/3];
        int used=0;
        int Source(int i)=>indices.Count==0?i:indices[i];
        int Vertex(int i)=>welded[corners[i]];
        static (int,int,int) Sorted(int a,int b,int c)
        {
            if(a>b)(a,b)=(b,a);
            if(b>c)(b,c)=(c,b);
            if(a>b)(a,b)=(b,a);
            return (a,b,c);
        }
        for(int i=0;i<count;i+=3){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            int a=Source(i),b=Source(i+(mirrored?2:1)),c=Source(i+(mirrored?1:2));
            if((uint)a>=points.Count || (uint)b>=points.Count || (uint)c>=points.Count)
                throw new InvalidDataException("模型顶点索引无效。");
            var ab=points[b]-points[a];var ac=points[c]-points[a];
            var normal=Vector3D.CrossProduct(ab,ac);
            double area=normal.LengthSquared;
            if(!double.IsFinite(area) || area<=ab.LengthSquared*ac.LengthSquared*1e-26)continue;
            var key=Sorted(welded[a],welded[b],welded[c]);
            int slot=Slot(key.GetHashCode());
            while(slots[slot]!=0){
                int prev=slots[slot]-1;
                if(Sorted(Vertex(prev),Vertex(prev+1),Vertex(prev+2))==key)break;
                slot=Next(slot);
            }
            if(slots[slot]!=0)continue;
            slots[slot]=used+1;
            corners[used]=a;corners[used+1]=b;corners[used+2]=c;
            faces[used/3]=normal/Math.Sqrt(area);
            used+=3;
        }
        if(used==0)return new MeshGeometry3D();

        // Negative roots store the number of corners in each smoothing group.
        Array.Clear(slots);
        var parent=slots;
        int groups=used;
        var patches=new int[used/3];
        Array.Fill(patches,-1);
        static int Root(int[] table,int i){
            while(table[i]>=0){
                if(table[table[i]]>=0)table[i]=table[table[i]];
                i=table[i];
            }
            return i;
        }
        static bool Union(int[] table,int a,int b){
            a=Root(table,a);b=Root(table,b);
            if(a==b)return false;
            if(table[a]>table[b])(a,b)=(b,a);
            table[a]+=table[b];table[b]=a;
            return true;
        }
        void Join(int a,int b){
            if(textured && uv[corners[a]]!=uv[corners[b]])return;
            if(Union(parent,a,b))groups--;
        }
        static int Following(int i)=>i%3==2?i-2:i+1;
        const double creaseCosine=.7071067811865476;
        // First isolate planar fans. A rounded bevel can meet a plane at a
        // shallow angle, but its normals must not interpolate across the cap.
        const double coplanar=.99999999;
        var adjacent=new int[used];
        for(int i=0;i<used;i++){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            int j=Following(i),a=Vertex(i),b=Vertex(j);
            int slot=Slot(HashCode.Combine(Math.Min(a,b),Math.Max(a,b)));
            while(slots[slot]!=0){
                int prev=slots[slot]-1,next=Following(prev);
                int u=Vertex(prev),v=Vertex(next);
                if(u==b && v==a){
                    double cosine=Vector3D.DotProduct(faces[prev/3],faces[i/3]);
                    if(cosine>=coplanar)Union(patches,i/3,prev/3);
                    if(cosine>creaseCosine)adjacent[i]=prev+1;
                    break;
                }
                if(u==a && v==b)break;
                slot=Next(slot);
            }
            if(slots[slot]==0)slots[slot]=i+1;
        }

        Array.Fill(parent,-1,0,used);
        for(int i=0;i<used;i++){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            int prev=adjacent[i]-1;
            if(prev<0)continue;
            int a=Root(patches,prev/3),b=Root(patches,i/3);
            if(a!=b){
                int large=-Math.Min(patches[a],patches[b]),small=-Math.Max(patches[a],patches[b]);
                // Equally tessellated strips on cylinders still form a smooth shell.
                if(large>=6 && (small<6 || large>=small*3))continue;
            }
            Join(prev,Following(i));Join(Following(prev),i);
        }

        // Corner-angle weights make the result independent of a quad's diagonal.
        var mapping=adjacent;
        Array.Clear(mapping);
        var output=new Point3DCollection(groups);
        var normals=new Vector3DCollection(groups);
        var triangles=new Int32Collection(used);
        var tex=new PointCollection(textured?groups:0);
        for(int i=0;i<used;i++){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            int root=Root(parent,i),index=mapping[root]-1;
            var point=points[corners[i]];
            if(index<0){
                index=output.Count;mapping[root]=index+1;
                output.Add(point);normals.Add(default);
                if(textured)tex.Add(uv[corners[i]]);
            }
            triangles.Add(index);
            var n=faces[i/3];
            if(parent[root]==-1){normals[index]=n;continue;}
            int j=Following(i);
            var ab=points[corners[j]]-point;var ac=points[corners[Following(j)]]-point;
            double angle=Math.Atan2(Vector3D.DotProduct(Vector3D.CrossProduct(ab,ac),n),Vector3D.DotProduct(ab,ac));
            normals[index]+=n*angle;
        }
        for(int i=0;i<groups;i++){
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            var n=normals[i];
            if(n.LengthSquared<1e-26)n=new Vector3D(0,0,1);
            else n.Normalize();
            normals[i]=n;
        }
        return new MeshGeometry3D{Positions=output,Normals=normals,TriangleIndices=triangles,TextureCoordinates=tex};
    }

#if DEBUG
    internal static void CheckMeshNormals(Action<bool,string> check)
    {
        var mesh=new MeshGeometry3D{
            Positions=new Point3DCollection{new(0,0,0),new(1,0,0),new(1,1,0),new(0,1,0),new(1,0,1),new(0,0,0)},
            TriangleIndices=new Int32Collection{0,1,2, 5,2,3, 2,1,4, 2,1,5, 1,1,4}
        };
        var clean=WithNormals(mesh,CancellationToken.None);
        check(clean.TriangleIndices.Count==9 && clean.Positions.Count==7,"welded planar quad, sharp side and face cleanup");
        bool flat=true;
        for(int i=0;i<6;i++)flat&=clean.Normals[clean.TriangleIndices[i]]==new Vector3D(0,0,1);
        check(flat,"flat plane has no diagonal shading");
        mesh.Positions[4]=new Point3D(2,0,.2);
        var smooth=WithNormals(mesh,CancellationToken.None);
        var n=smooth.Normals[smooth.TriangleIndices[1]];
        check(smooth.Positions.Count==5 && n.X<0 && n.Z>.95 && Math.Abs(n.Length-1)<1e-9,"angle-weighted curved surface");
        mesh.TextureCoordinates=new PointCollection{new(0,0),new(1,0),new(1,1),new(0,1),new(1,0),new(.3,.5)};
        var textured=WithNormals(mesh,CancellationToken.None);
        check(textured.TextureCoordinates.Count==textured.Positions.Count &&
            textured.TextureCoordinates[textured.TriangleIndices[3]]==new System.Windows.Point(.3,.5),"UV seam retained");
        for(int i=0;i<mesh.Positions.Count;i++){
            var p=mesh.Positions[i];mesh.Positions[i]=new Point3D(-p.X,p.Y,p.Z);
        }
        var mirror=BuildNormals(mesh,CancellationToken.None,true);
        check(mirror.Normals[mirror.TriangleIndices[0]].Z>.99,"mirrored mesh winding corrected");
        var cap=new MeshGeometry3D();
        cap.Positions.Add(new Point3D());
        for(int i=0;i<12;i++){
            double t=i*Math.Tau/12;
            cap.Positions.Add(new Point3D(Math.Cos(t),Math.Sin(t),0));
            cap.Positions.Add(new Point3D(1.1*Math.Cos(t),1.1*Math.Sin(t),-.02));
        }
        for(int i=0;i<12;i++){
            int a=i*2+1,b=(i+1)%12*2+1;
            foreach(int v in new[]{0,a,b,a,a+1,b,b,a+1,b+1})cap.TriangleIndices.Add(v);
        }
        var disk=WithNormals(cap,CancellationToken.None);
        bool uniform=true;
        for(int i=0;i<disk.TriangleIndices.Count;i+=9)
            for(int j=0;j<3;j++)uniform&=disk.Normals[disk.TriangleIndices[i+j]].Z>.999999;
        check(uniform,"flat disk isolated from its shallow bevel");
        try{WithNormals(mesh,new CancellationToken(true));check(false,"mesh cancellation");}
        catch(OperationCanceledException){check(true,"mesh cancellation");}
    }
#endif
}