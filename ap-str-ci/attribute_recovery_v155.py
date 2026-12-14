from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
# Do not change field, crop, hatch, graphics, import, or pack code.
edit("src/AttributeExport.cs",[
('    DBText Single(DBText a){',r'''    // Two-point modes are distinct from centered/right/top justification.
    internal static bool TwoPoint(DBText a)=>a.HorizontalMode==TextHorizontalMode.TextAlign||a.HorizontalMode==TextHorizontalMode.TextFit;
    static void Adjust(DBText text,Database database){
        var prior=HostApplicationServices.WorkingDatabase;
        try{if(prior!=database)HostApplicationServices.WorkingDatabase=database;text.AdjustAlignment(database);}
        finally{if(prior!=database)HostApplicationServices.WorkingDatabase=prior;}
    }
    static bool SameValue(Entity t,string value)=>string.Equals(Value(t),value,StringComparison.Ordinal);
    static bool SamePlacement(Entity t,DBText source,Point3d anchor){
        if(!Close(Anchor(t),anchor,source.Height))return false;
        if(t is DBText text&&TwoPoint(source)){
            return text.HorizontalMode==source.HorizontalMode&&text.VerticalMode==source.VerticalMode&&
                Close(text.Position,source.Position,source.Height)&&Close(text.AlignmentPoint,source.AlignmentPoint,source.Height);
        }
        return true;
    }
    static Extents3d? Footprint(Entity e){
        try{var x=e.GeometricExtents;if(Finite(x.MinPoint)&&Finite(x.MaxPoint))return x;}catch(SysException){}
        return null;
    }
    static bool SameFootprint(Extents3d? source,Entity target,double height){
        var result=Footprint(target);
        if(!source.HasValue||!result.HasValue)return false;
        // The recovery path must verify actual geometry, not merely a relaxed anchor.
        double tol=Math.Max(1e-6,Math.Abs(height)*.005);
        return source.Value.MinPoint.DistanceTo(result.Value.MinPoint)<=tol&&source.Value.MaxPoint.DistanceTo(result.Value.MaxPoint)<=tol;
    }
    static string Diagnose(DBText source,Entity output,string value,Point3d anchor){
        string result="source mode="+source.HorizontalMode+"/"+source.VerticalMode+"; source position="+source.Position+
            "; expected anchor="+anchor+"; actual anchor="+Anchor(output)+"; exact text="+SameValue(output,value)+
            "; expected length="+(value??"").Length+"; actual length="+(Value(output)??"").Length;
        if(output is DBText text)result+="; output position="+text.Position+"; output mode="+text.HorizontalMode+"/"+text.VerticalMode;
        var a=Footprint(source);var b=Footprint(output);
        return result+"; source bounds="+(a.HasValue?a.Value.MinPoint+" - "+a.Value.MaxPoint:"unavailable")+
            "; output bounds="+(b.HasValue?b.Value.MinPoint+" - "+b.Value.MaxPoint:"unavailable");
    }
    // Called only after the original path fails. The original entity is
    // still resident and untouched. No invented values, dropped text,
    // relaxed global checks, or new geometry on the source drawing.
    internal static string Recover(DBText source,Entity target,string value,Point3d anchor,Database database,Extents3d? sourceBounds){
        var reasons=new List<string>();
        try{
            if(target is DBText t){
                t.TextString=value;
                t.HorizontalMode=source.HorizontalMode;t.VerticalMode=source.VerticalMode;
                // Apply both points after modes: setters may adjust position.
                t.Position=source.Position;
                if(!source.IsDefaultAlignment||TwoPoint(source))t.AlignmentPoint=source.AlignmentPoint;
                Adjust(t,database);
                if(t.IsDefaultAlignment)t.Position=source.Position;
                else if(!TwoPoint(source))t.AlignmentPoint=anchor;
                Adjust(t,database);
            }else if(target is MText m){
                m.Contents=value;m.Location=anchor;
            }
            if(SameValue(target,value)&&SamePlacement(target,source,anchor)&&SameFootprint(sourceBounds,target,source.Height))
                return "native anchor restored";
            reasons.Add("native anchor verification failed");
        }catch(SysException ex){reasons.Add("native anchor: "+ex.Message);}
        // Last resort: represent the same displayed single-line text using
        // its evaluated baseline, rather than running a second justification
        // calculation. Retain height, width, rotation, mirroring, text style.
        // Accept only when source position and actual footprint agree.
        if(target is DBText plain){
            try{
                plain.HorizontalMode=TextHorizontalMode.TextLeft;plain.VerticalMode=TextVerticalMode.TextBase;
                plain.TextStyleId=source.TextStyleId;plain.Normal=source.Normal;
                plain.TextString=value;plain.Height=source.Height;plain.WidthFactor=source.WidthFactor;
                plain.Oblique=source.Oblique;plain.Rotation=source.Rotation;
                plain.IsMirroredInX=source.IsMirroredInX;plain.IsMirroredInY=source.IsMirroredInY;
                plain.Thickness=source.Thickness;plain.Position=source.Position;
                Adjust(plain,database);
                if(SameValue(plain,value)&&Close(plain.Position,source.Position,source.Height)&&
                    SameFootprint(sourceBounds,plain,source.Height))
                    return "verified displayed baseline";
                reasons.Add("baseline geometry verification failed");
            }catch(SysException ex){reasons.Add("baseline: "+ex.Message);}
        }
        throw new InvalidOperationException("Attribute recovery rejected: "+string.Join(" | ",reasons)+"; "+Diagnose(source,target,value,anchor));
    }
    DBText Single(DBText a){'''),
('if(!a.IsDefaultAlignment)t.AlignmentPoint=a.AlignmentPoint;','if(!a.IsDefaultAlignment||TwoPoint(a))t.AlignmentPoint=a.AlignmentPoint;'),
('if(t is DBText single)single.AdjustAlignment(db);\n                if(!string.Equals(Value(t),value,StringComparison.Ordinal)||!Close(Anchor(t),anchor,a.Height))\n                    throw new InvalidOperationException("Attribute replacement changed text or alignment anchor.");',r'''// Preserve the established fast path; only use recovery for a
                // failed adjustment or failed fidelity check.
                string adjustmentError=null;
                try{if(t is DBText single)Adjust(single,db);}
                catch(SysException ex){adjustmentError=ex.Message;}
                if(adjustmentError!=null||!SameValue(t,value)||!SamePlacement(t,a,anchor)){
                    var originalBounds=Footprint(a);
                    string diagnostic=Diagnose(a,t,value,anchor);
                    string method=Recover(a,t,value,anchor,db,originalBounds);
                    Notes.Add("Attribute alignment recovered; handle="+a.Handle+"; method="+method+"; "+diagnostic+
                        (adjustmentError==null?"":"; initial adjustment="+adjustmentError));
                }''')
])
# Add native regression exercises without changing existing fixture expected
# counts. They run within the existing native APX self-test, not SDK-only CI.
edit("src/AttributeNativeTest.cs",[
('    internal static string Run(string output){',r'''    static void RunAlignmentRecovery(){
        var prior=HostApplicationServices.WorkingDatabase;
        try{
            using(var db=new Database(true,true)){
                HostApplicationServices.WorkingDatabase=db;
                using(var tr=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                    foreach(var mode in new[]{TextHorizontalMode.TextLeft,TextHorizontalMode.TextCenter,TextHorizontalMode.TextRight,TextHorizontalMode.TextAlign,TextHorizontalMode.TextFit}){
                        var a=new AttributeReference();a.SetDatabaseDefaults(db);a.Tag="APX_SYNTHETIC";a.TextString="APX 123";
                        a.Height=3;a.HorizontalMode=mode;a.VerticalMode=TextVerticalMode.TextBase;
                        a.Position=new Point3d(20,30,0);
                        if(!a.IsDefaultAlignment)a.AlignmentPoint=new Point3d(80,45,0);
                        // Native geometry on a resident ATTRIB must be tested in
                        // an INSERT, not as a standalone Model Space entity.
                        var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForWrite);
                        var def=new BlockTableRecord{Name="APX_ALIGN_"+Guid.NewGuid().ToString("N")};bt.Add(def);tr.AddNewlyCreatedDBObject(def,true);
                        var b=new BlockReference(Point3d.Origin,def.ObjectId);Add(tr,model,b);
                        b.AttributeCollection.AppendAttribute(a);tr.AddNewlyCreatedDBObject(a,true);a.AdjustAlignment(db);
                        var anchor=a.IsDefaultAlignment?a.Position:a.AlignmentPoint;
                        var sourceBounds=a.GeometricExtents;
                        var t=new DBText();t.SetDatabaseDefaults(db);t.TextStyleId=a.TextStyleId;t.TextString=a.TextString;
                        t.Height=a.Height;t.WidthFactor=a.WidthFactor;t.Rotation=a.Rotation;t.Normal=a.Normal;
                        t.HorizontalMode=mode;t.VerticalMode=a.VerticalMode;t.Position=a.Position+new Vector3d(10,10,0);
                        if(!a.IsDefaultAlignment)t.AlignmentPoint=a.AlignmentPoint+new Vector3d(10,10,0);
                        Add(tr,model,t);
                        string recovered=AttributeExport.Recover(a,t,a.TextString,anchor,db,sourceBounds);
                        var after=t.GeometricExtents;
                        if(t.TextString!=a.TextString||after.MinPoint.DistanceTo(sourceBounds.MinPoint)>.015||
                           after.MaxPoint.DistanceTo(sourceBounds.MaxPoint)>.015||string.IsNullOrEmpty(recovered))
                            throw new InvalidOperationException("Native alignment recovery regression: "+mode);
                        bool rejected=false;
                        try{AttributeExport.Recover(a,t,a.TextString,anchor,db,null);}
                        catch(InvalidOperationException){rejected=true;}
                        if(!rejected)throw new InvalidOperationException("Unverified geometry recovery was accepted.");
                    }
                    tr.Abort();
                }
            }
        }finally{HostApplicationServices.WorkingDatabase=prior;}
    }
    internal static string Run(string output){
        RunAlignmentRecovery();''')
])
# Only release version metadata outside Attribute files.
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.4" in s;p.write_text(s.replace("1.15.4","1.15.5"),encoding="utf-8")
print("Applied V1.15.5: attribute-only recovery with strict exact text and verified native footprint; original engines untouched.")
