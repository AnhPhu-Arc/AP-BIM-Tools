using System;
using System.Linq;
namespace APBeamV28
{
    internal class Program {
        static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);}
        static void Main(){
            var x=BeamRules.Row(200,25,8,20,3,true);
            Check(x.SequenceEqual(new double[]{43,100,157}),"Dầm 770643: tim thép");
            bool rejected=false;try{BeamRules.Row(200,25,8,20,4,true);}catch(ArgumentException){rejected=true;}
            Check(rejected,"4D20 phải bị chặn");
            var st=BeamRules.Stations(6600,50,1650,1650,100,200);
            Check(st.First()==50&&st.Last()==6550,"Mép đai");
            Check(st.Zip(st.Skip(1),(a,b)=>b-a).All(d=>d>0&&d<=200.001),"Bước và không trùng");
            Check(st.Zip(st.Skip(1),(a,b)=>new{a,b}).Where(pair=>pair.b<=1650||pair.a>=4950).All(pair=>pair.b-pair.a<=100.001),"Vùng gối");
            rejected=false;try{BeamRules.Stations(1000,50,600,600,100,200);}catch(ArgumentException){rejected=true;}
            Check(rejected,"Phân vùng giao nhau phải bị chặn");
            Console.WriteLine("PASS: 6 geometry regression checks; no Revit runtime qualification.");
        }
    }
}
