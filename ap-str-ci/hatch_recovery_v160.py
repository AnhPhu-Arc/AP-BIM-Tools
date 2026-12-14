"""V1.16.0: restore V1.15.8 conversion behavior, isolate optional display
layer transactions, and expose Revit boundary-loss as an incomplete result.
"""
from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

edit("src/HatchDisplayLayers.cs",[
('''            var layer=new LayerTableRecord{
                Name=name,Color=source.Color,LinetypeObjectId=source.LinetypeObjectId,
                LineWeight=kind=="V"?LineWeight.LineWeight000:source.LineWeight,
                IsOff=source.IsOff,IsFrozen=source.IsFrozen,IsPlottable=source.IsPlottable,
                Transparency=source.Transparency
            };
            result=table.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);''',
'''            // Database-dependent properties (notably Transparency) must be
            // assigned only after the record is resident in this database.
            var layer=new LayerTableRecord{Name=name};
            result=table.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);
            layer.Color=source.Color;layer.LinetypeObjectId=source.LinetypeObjectId;
            layer.LineWeight=kind=="V"?LineWeight.LineWeight000:source.LineWeight;
            layer.IsOff=source.IsOff;layer.IsFrozen=source.IsFrozen;layer.IsPlottable=source.IsPlottable;
            layer.Transparency=source.Transparency;'''),
('    internal static ObjectId Get(Database db,Transaction tx,ObjectId sourceId,string kind,Dictionary<string,string> pending){',
'''    // This optional stage runs ONLY after all vector transactions commit.
    // Any layer error rolls back the display change, not the hatch geometry.
    internal static void Apply(Database db,RevitHatchReport report){
        var groups=new Dictionary<Tuple<ObjectId,string>,List<ObjectId>>();
        try{
            using(var tx=db.TransactionManager.StartTransaction()){
                foreach(var id in report.DisplayCandidates){
                    if(id.IsErased)continue;
                    var e=(Entity)tx.GetObject(id,OpenMode.ForRead);
                    string kind=e is Hatch?"F":e is Line?"V":"D";
                    var key=Tuple.Create(e.LayerId,kind);
                    if(!groups.TryGetValue(key,out var ids)){ids=new List<ObjectId>();groups.Add(key,ids);}
                    ids.Add(id);
                }
                tx.Commit();
            }
        }catch(System.Exception ex){
            report.DisplayFailures++;
            report.Notes.Add("Display isolation inventory failed; converted geometry retained: "+ex);
            return;
        }
        foreach(var group in groups){
            var pending=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            try{
                using(var tx=db.TransactionManager.StartTransaction()){
                    var target=Get(db,tx,group.Key.Item1,group.Key.Item2,pending);
                    if(target!=group.Key.Item1)foreach(var id in group.Value){
                        var e=(Entity)tx.GetObject(id,OpenMode.ForWrite,false,true);
                        e.LayerId=target;
                        if(group.Key.Item2=="V")e.LineWeight=LineWeight.LineWeight000;
                    }
                    tx.Commit();
                }
                foreach(var pair in pending)report.DisplayLayers[pair.Key]=pair.Value;
            }catch(System.Exception ex){
                report.DisplayFailures++;
                report.Notes.Add("Display isolation failed for "+group.Key.Item1.Handle+"/"+group.Key.Item2+"; original layers and vector geometry retained: "+ex);
            }
        }
    }
    internal static ObjectId Get(Database db,Transaction tx,ObjectId sourceId,string kind,Dictionary<string,string> pending){''')
])
edit("src/RevitHatchFidelity.cs",[
('internal readonly Dictionary<string,string> DisplayLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);',
'''internal readonly Dictionary<string,string> DisplayLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    internal readonly List<ObjectId> DisplayCandidates=new List<ObjectId>();
    internal int DisplayFailures;'''),
('var glyphs=new List<Entity>();var displayLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);',
 'var glyphs=new List<Entity>();'),
('''                        // Separate true fills from pattern linework. Do not erase,
                        // recolor, move in draw order, or alter the fill boundaries.
                        h.LayerId=HatchDisplayLayers.Get(db,tr,h.LayerId,"F",displayLayers);
                        tr.Commit();
                        foreach(var pair in displayLayers)report.DisplayLayers[pair.Key]=pair.Value;
                        report.Preserved++;continue;''',
'''                        tr.Commit();
                        report.DisplayCandidates.Add(id);
                        report.Preserved++;continue;'''),
('                    ObjectId vectorLayer=ObjectId.Null,dotLayer=ObjectId.Null;\n',''),
('''                        if(output is Line){
                            if(vectorLayer.IsNull)vectorLayer=HatchDisplayLayers.Get(db,tr,h.LayerId,"V",displayLayers);
                            output.LayerId=vectorLayer;
                        }else{
                            if(dotLayer.IsNull)dotLayer=HatchDisplayLayers.Get(db,tr,h.LayerId,"D",displayLayers);
                            output.LayerId=dotLayer;
                        }
                        if(output is Line&&output.LayerId!=h.LayerId)output.LineWeight=LineWeight.LineWeight000;''',''),
('foreach(var pair in displayLayers)report.DisplayLayers[pair.Key]=pair.Value;',
 'report.DisplayCandidates.AddRange(appended.Cast<ObjectId>());'),
('        return report;\n    }',
 '        HatchDisplayLayers.Apply(db,report);\n        report.Notes.Add("Display stage: "+report.DisplayLayers.Count+" mapped layers; "+report.DisplayFailures+" failed groups; conversion geometry committed independently.");\n        return report;\n    }')
])
edit("src/RevitPack.cs",[
('new XAttribute("hatchEngine","1.15.9")',
 'new XAttribute("hatchEngine","1.16.0"),new XAttribute("hatchDisplayFailures",hatchReport.DisplayFailures)')
])
# Record native failure ID, not localized warning text, and mark committed
# imports with missing boundaries as partial rather than "successful".
edit("revit/SmartImport.cs",[
('internal readonly List<string> Warnings=new List<string>();',
 'internal readonly List<string> Warnings=new List<string>();\n        internal bool HatchBoundaryLoss;'),
('if(m.GetSeverity()==FailureSeverity.Warning){Warnings.Add(m.GetDescriptionText());a.DeleteWarning(m);}',
 '''if(m.GetSeverity()==FailureSeverity.Warning){
                    if(m.GetFailureDefinitionId().Equals(BuiltInFailures.ImportFailures.BadFaceFoundInDwg))HatchBoundaryLoss=true;
                    Warnings.Add(m.GetDescriptionText());a.DeleteWarning(m);
                }'''),
('var hatchEngine=(string)root.Attribute("hatchEngine");',
 'var hatchEngine=(string)root.Attribute("hatchEngine");'),
('internal string Geometry,GeometryHash,Layer,Units,HatchStatus;',
 'internal string Geometry,GeometryHash,Layer,Units,HatchStatus;internal bool HatchIncomplete;'),
('if(hatchEngine==null)p.HatchStatus=',
 'if(hatchEngine==null){p.HatchIncomplete=true;p.HatchStatus='),
('current hatch recovery.";\n        else{',
 'current hatch recovery.";}\n        else{'),
('if(retained>0||small>0||shortLines>0)p.HatchStatus+=". WARNING: hatch fidelity not fully verified.";',
 '''int displayFailures=(int?)root.Attribute("hatchDisplayFailures")??0;
            p.HatchIncomplete=retained>0||small>0||shortLines>0||displayFailures>0;
            p.HatchStatus+=", display failures="+displayFailures;
            if(p.HatchIncomplete)p.HatchStatus+=". WARNING: hatch fidelity not fully verified.";'''),
(r'"DWG imported successfully.\nView: "+view.Name',
 r'(failures.HatchBoundaryLoss?"PARTIAL IMPORT: Revit ignored one or more hatch regions.":"DWG imported; hatch appearance requires verification.")+"\nView: "+view.Name')
])
# Native command regression covers an actual nonzero source layer, with
# real database-resident transparency and the independent display stage.
edit("src/RevitHatchNativeTest.cs",[
('var hatch=new Hatch();hatch.SetDatabaseDefaults(db);model.AppendEntity(hatch);tx.AddNewlyCreatedDBObject(hatch,true);',
'''var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                    var sourceLayer=new LayerTableRecord{Name="APX_TEST_PATTERN_SOURCE"};
                    var sourceId=layers.Add(sourceLayer);tx.AddNewlyCreatedDBObject(sourceLayer,true);
                    sourceLayer.Transparency=new Autodesk.AutoCAD.Colors.Transparency((byte)200);
                    var hatch=new Hatch();hatch.SetDatabaseDefaults(db);model.AppendEntity(hatch);tx.AddNewlyCreatedDBObject(hatch,true);
                    hatch.LayerId=sourceId;'''),
('if(report.Converted!=1||report.Strokes<=0||report.Unconverted!=0)',
 'if(report.Converted!=1||report.Strokes<=0||report.Unconverted!=0||report.DisplayFailures!=0||report.DisplayLayers.Count!=1)')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.9" in s;p.write_text(s.replace("1.15.9","1.16.0"),encoding="utf-8")
print("Applied V1.16.0: core conversion independent of optional display stage; resident layer properties; native regression and honest boundary-loss status.")
