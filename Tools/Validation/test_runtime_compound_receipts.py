#!/usr/bin/env python3
"""Execute production receipt/pack state in C#; native pickup physics has a separate gate."""
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"

STUBS = r'''
using System;
namespace UnityEngine {
 public struct Vector3 {
  public float x,y,z; public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
  public float sqrMagnitude {get{return x*x+y*y+z*z;}}
  public static Vector3 operator -(Vector3 a,Vector3 b){return new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);}
 }
 public static class Mathf {public static float Abs(float x){return Math.Abs(x);}public static float Sqrt(float x){return (float)Math.Sqrt(x);}}
}
namespace Aaris.MapReview {
 internal sealed class AarisLootCandidate {public string kind,origin;public float x,y,z;public int slot;}
 public sealed class AarisWeaponSpec {public string id;public AarisWeaponSpec(string value){id=value;}}
 public static class AarisWeaponCatalog {
  static readonly AarisWeaponSpec[] all={new AarisWeaponSpec("SMG"),new AarisWeaponSpec("AssaultRifle"),
   new AarisWeaponSpec("Shotgun"),new AarisWeaponSpec("BattleRifle"),new AarisWeaponSpec("DMR"),new AarisWeaponSpec("Sniper")};
  public static AarisWeaponSpec Get(string id){foreach(var item in all)if(item.id==id)return item;return null;}
 }
 public static class AarisWeaponRandom {
  public static float Next01(ref uint seed){seed=unchecked(seed*1664525u+1013904223u);return (seed>>8)*(1f/16777216f);}
 }
}
'''

HARNESS = r'''
using System;
using Aaris.MapReview;
using UnityEngine;
class Cases {
 static int checks;
 static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
 static Vector3 P(float x){return new Vector3(x,3,20);}
 static bool Record(AarisCompoundLootReceipts ledger,int generation,string name,float x,out int index){
  return ledger.TryRecord(generation,name,P(x),new Vector3(x+.82f,3,20.25f),new Vector3(x-.82f,3,20.55f),out index);
 }
 static AarisLootCandidate[] StaticSlots(int homes){
  var slots=new AarisLootCandidate[homes*3];
  for(int i=0;i<slots.Length;i++)slots[i]=new AarisLootCandidate{kind="indoor",origin="Small_cabin_"+(i/3),
   x=(i/3)*20+i%3,y=3,z=20,slot=i%3};return slots;
 }
 static void BeforeAndAfter(){
  var ledger=new AarisCompoundLootReceipts(101);int a,b,c;
  Check(Record(ledger,101,"ARX_A",10,out a),"first pending receipt");
  Check(Record(ledger,101,"ARX_B",30,out b),"second pending receipt");
  Check(ledger.Count==2&&ledger.PendingCount==2&&ledger.AppliedCount==0,"pre-init receipt retention");
  var plan=new AarisCompoundLootPlan(StaticSlots(1));var choices=new AarisWeaponSpec[57];uint seed=7;
  plan.ApplyWeapons(choices,ref seed);
  Check(plan.HomeCount==1&&plan.AuthoredHomeCount==1&&plan.RuntimeHomeCount==0,"pending not a planned live home");
  Check(choices[0]!=null&&choices[1]==null&&choices[2]==null,"distinct static roles");
  for(int i=0;i<2;i++){
   AarisCompoundLootReceipt receipt;Check(ledger.TryGet(i,out receipt),"pending readable");int home;
   Check(plan.TryAppendRuntimeHome(receipt,3+i*3,4+i*3,5+i*3,out home),"flush at initialization");
   Check(ledger.Acknowledge(i),"one acknowledgement");
  }
  Check(ledger.PendingCount==0&&plan.HomeCount==3,"pending drain exact");
  Check(Record(ledger,101,"ARX_C",50,out c),"late placement accepted");
  AarisCompoundLootReceipt late;Check(ledger.TryGet(c,out late),"late readable");int lateHome;
  Check(plan.TryAppendRuntimeHome(late,9,10,11,out lateHome)&&ledger.Acknowledge(c),"late append");
  Check(plan.GetHome(lateHome).IsRuntime&&!plan.GetHome(lateHome).IsPremium,"runtime basic guarantee");
  Check(plan.GetHome(lateHome).Center.x==50&&late.Generation==101,"actual pose/generation retained");
  int duplicate;Check(!Record(ledger,101,"ARX_A",400,out duplicate)&&duplicate==a,"duplicate identity rejected");
  AarisCompoundLootReceipt original;Check(ledger.TryGet(a,out original)&&original.Primary.x==10,"duplicate cannot move original");
  Check(!ledger.Acknowledge(a),"duplicate cannot increment acknowledgement");
  int ignored;Check(!plan.TryAppendRuntimeHome(original,12,13,14,out ignored),"duplicate cannot append/restock pack");
  Check(plan.HomeCount==4&&plan.RuntimeHomeCount==3&&ledger.AppliedCount==3,"duplicate state unchanged");
 }
 static void LimitsAndRestart(){
  var ledger=new AarisCompoundLootReceipts(201);int index;
  Check(!Record(ledger,202,"WrongScene",1,out index),"reject different scene generation");
  Check(!Record(ledger,201,"",1,out index),"reject missing origin");
  Check(!ledger.TryRecord(201,"NaN",P(float.NaN),P(1),P(2),out index),"reject nonfinite position");
  Check(!ledger.TryRecord(201,"Collapsed",P(0),P(0),P(0),out index),"reject overlapping role points");
  Check(!Record(ledger,201,"Outside",956,out index),"reject outside playable map");
  Check(!ledger.TryRecord(201,"DifferentFloor",P(0),new Vector3(1,7,20),P(2),out index),"reject different floor");
  for(int i=0;i<18;i++)Check(Record(ledger,201,"Runtime_"+i,i*10,out index),"bounded valid receipt");
  Check(ledger.Count==18&&ledger.PendingCount==18,"capacity has eighteen receipts");
  Check(!Record(ledger,201,"Overflow",200,out index)&&index==-1,"overflow fails without overwrite");
  AarisCompoundLootReceipt receipt;Check(!ledger.TryGet(-1,out receipt)&&!ledger.TryGet(18,out receipt),"out-of-range read");
  Check(!ledger.Acknowledge(18),"out-of-range acknowledgement");
  ledger.Close();Check(ledger.Count==0&&ledger.PendingCount==0&&ledger.AppliedCount==0,"scene destruction clears ledger");
  Check(!ledger.TryGet(0,out receipt)&&!Record(ledger,201,"Old",1,out index),"closed scene cannot leak/reopen receipts");
  var next=new AarisCompoundLootReceipts(202);
  Check(next.Count==0&&Record(next,202,"Runtime_0",0,out index),"fresh match can independently place same site");
  Check(next.TryGet(0,out receipt)&&receipt.Generation==202,"fresh match has new generation");
 }
 static void StableReservedTail(){
  var plan=new AarisCompoundLootPlan(StaticSlots(3));var first=plan.GetHome(0);
  Check(plan.HomeCount==3&&plan.AuthoredHomeCount==3,"reserved tail not counted as live");
  var ledger=new AarisCompoundLootReceipts(301);int receiptIndex;
  for(int i=0;i<18;i++){
   Check(Record(ledger,301,"Expansion_"+i,i*10,out receiptIndex),"record within capacity");
   AarisCompoundLootReceipt receipt;ledger.TryGet(receiptIndex,out receipt);int index;
   Check(plan.TryAppendRuntimeHome(receipt,9+i*3,10+i*3,11+i*3,out index),"append into reserved tail");
   var home=plan.GetHome(index);
   Check(home.FirstIndex==9+i*3&&home.SecondIndex==10+i*3&&home.ThirdIndex==11+i*3,"stable distinct candidate IDs");
   Check(home.IsRuntime&&!home.IsPremium,"no runtime premium promotion");
  }
  Check(plan.HomeCount==21&&plan.RuntimeHomeCount==18,"exact ready count");
  Check(plan.GetHome(0).Origin==first.Origin&&plan.GetHome(0).FirstIndex==first.FirstIndex,"static prefix preserved");
  int extra;Check(!plan.TryAppendRuntimeHome(new AarisCompoundLootReceipt("Nineteenth",P(0),P(1),P(2),301),63,64,65,out extra),"home tail cannot grow");
  Check(!plan.TryFindHome("NeverPlaced",out extra),"unplaced origin absent");
 }
 static int Main(string[] args){try{
  switch(args[0]){case "timing":BeforeAndAfter();break;case "reset":LimitsAndRestart();break;case "capacity":StableReservedTail();break;case "variety":Variety();break;case "rematch":Rematch();break;default:throw new Exception("unknown case");}
  Console.WriteLine("PASS "+args[0]+" assertions="+checks);return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
 static void Variety(){
  for(uint match=1;match<=32;match++){
   var slots=StaticSlots(6);
   for(int i=12;i<slots.Length;i++)slots[i].origin="Anchor_warehouse_loading_dock_"+(i/3);
   var plan=new AarisCompoundLootPlan(slots);
   var choices=new AarisWeaponSpec[slots.Length];
   uint seed=match;
   plan.ApplyWeapons(choices,ref seed);
   Check(choices[0]!=choices[3]&&choices[0]!=choices[6]&&choices[3]!=choices[6],
    "first three neighbouring ordinary homes use distinct primaries");
   Check(choices[12]!=choices[15],"neighbouring premium anchors use distinct primaries");
   for(int i=0;i<slots.Length;i+=3){
    var first=choices[i];
    var second=AarisCompoundLootPlan.SelectRoomPrimary(first,null,first,ref seed);
    var third=AarisCompoundLootPlan.SelectRoomPrimary(first,second,second,ref seed);
    var fourth=AarisCompoundLootPlan.SelectRoomPrimary(first,second,third,ref seed);
    Check(second!=null&&third!=null&&fourth!=null,"empty room");
    Check(second!=first&&third!=second&&third!=first&&fourth!=third&&fourth!=second&&fourth!=first,"room variety");
    if(i>=12)Check(fourth!=second&&fourth!=first,"premium home repeats basic role");
   }
   for(int i=0;i<slots.Length;i+=3)
    Check(choices[i]!=null&&choices[i+1]==null&&choices[i+2]==null,"preserve primary, ammo and healing roles");
  }
 }
 static void Rematch(){
  var history=new AarisCompoundLootPlan.RoomHistory();
  var slots=StaticSlots(6);
  for(int i=12;i<slots.Length;i++)slots[i].origin="Town_warehouse_loading_dock_"+(i/3);
  var seen=new string[7,4];
  var extras=new System.Collections.Generic.HashSet<string>();
  for(uint match=1;match<=512;match++){
   var plan=new AarisCompoundLootPlan(slots);
   var choices=new AarisWeaponSpec[slots.Length];
   uint seed=match%7==0?1u:match;
   plan.ApplyWeapons(choices,ref seed,history);
   for(int i=0;i<=6;i++){
    bool expansion=i==6;
    string origin=expansion?"Added_Home":slots[i*3].origin;
    var room=new AarisWeaponSpec[4];
    room[0]=expansion?AarisCompoundLootPlan.SelectPrimary(default(AarisCompoundLootPlan.Home),
     ref seed,history.Previous(origin,0)):choices[i*3];
    if(expansion)history.Remember(origin,0,room[0]);
    for(int j=0;j<room.Length;j++){
     if(j>0){
      room[j]=AarisCompoundLootPlan.SelectRoomPrimary(room[0],room[1],room[j-1],
       ref seed,history.Previous(origin,j));
      history.Remember(origin,j,room[j]);
      extras.Add(room[j].id);
     }
     Check(room[j]!=null&&room[j].id!=seen[i,j],"same address repeated on replay");
     for(int k=0;k<j;k++)Check(room[k]!=room[j],"duplicate primary inside home");
     seen[i,j]=room[j].id;
    }
   }
  }
  Check(extras.Count==6,"room rolls exclude a fighting primary");
 }
}
'''


class RuntimeCompoundReceipts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        compiler, runtime = shutil.which("mcs"), shutil.which("mono")
        if compiler is None or runtime is None:
            raise RuntimeError("This required production C# gate needs mcs and mono; it must not be skipped")
        cls.temporary = tempfile.TemporaryDirectory(prefix="aaris-compound-receipts-", dir="/tmp")
        cls.directory = Path(cls.temporary.name)
        (cls.directory / "Stubs.cs").write_text(STUBS)
        (cls.directory / "Cases.cs").write_text(HARNESS)
        cls.executable = cls.directory / "Cases.exe"
        result = subprocess.run([compiler, "-langversion:latest", "-out:" + str(cls.executable),
            str(cls.directory / "Stubs.cs"), str(SCRIPTS / "AarisCompoundLootPlan.cs"),
            str(cls.directory / "Cases.cs")], text=True, capture_output=True, timeout=60)
        (cls.directory / "compile.log").write_text(result.stdout + result.stderr)
        if result.returncode:
            raise AssertionError(result.stdout + result.stderr)
        cls.runtime = runtime

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def run_case(self, case):
        result = subprocess.run([self.runtime, str(self.executable), case], text=True,
                                capture_output=True, timeout=15)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertRegex(result.stdout, r"PASS " + case + r" assertions=\d+")

    def test_real_state_before_and_after_loot_initialization(self):
        self.run_case("timing")

    def test_capacity_invalid_input_and_real_scene_generation_reset(self):
        self.run_case("reset")

    def test_reserved_tail_never_moves_existing_home_indices(self):
        self.run_case("capacity")

    def test_nearby_home_loadouts_keep_both_tiers_varied(self):
        self.run_case("variety")

    def test_four_different_primaries_and_no_same_room_repeat_across_512_matches(self):
        self.run_case("rematch")

    def test_duplicate_production_hook_cannot_clear_consumption(self):
        source = (SCRIPTS / "AarisWeaponLootWorld.cs").read_text()
        registration = source.split("internal bool TryRegisterRuntimeCompound(", 1)[1].split(
            "private static void FillRuntimeCandidate(", 1)[0]
        self.assertLess(registration.index("CompoundPlan.TryFindHome(receipt.Origin"),
                        registration.index("FillRuntimeCandidate(candidates[first]"))
        self.assertIn("return CompoundPlan.GetHome(existing).IsRuntime;", registration)
        self.assertNotRegex(registration, r"consumed\s*\[")
        self.assertNotIn("IndexPlannedCandidates();", registration)
        self.assertIn("nearbyCandidateCellsCached = false;", registration)
        medical = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text()
        self.assertIn("for (int i = GuaranteedCompoundCount; i < plan.HomeCount; i++)", medical)
        self.assertIn("medicalSites.Count + RuntimeMedicalCapacity - runtimeMedicalSlotsUsed", medical)


if __name__ == "__main__":
    unittest.main()
