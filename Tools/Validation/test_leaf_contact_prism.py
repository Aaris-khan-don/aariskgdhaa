#!/usr/bin/env python3
"""Check production contact-envelope arithmetic and the shared query budget.

The selected pure C# methods are compiled as equivalent C++ scalar/vector
arithmetic. This is not a Unity/PhysX query test or a complete C# compilation.
No Unity player or APK is built. Temporary executables live only in /tmp.
"""
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
RUNTIME = ROOT / "Assets/AarisWorld/Scripts/AarisFallingLeaves.cs"


def method(source, name):
    match = re.search(r"^        (?:internal static|private) (?:void|bool) "
                      + re.escape(name) + r"\(", source, re.M)
    if match is None:
        raise AssertionError("Missing production contact method: " + name)
    opening = source.index("{", match.start())
    end, depth = opening + 1, 1
    while depth:
        depth += (source[end] == "{") - (source[end] == "}")
        end += 1
    result = source[match.start():end]
    # Language-only adapters. No replacement of the production arithmetic.
    result = result.replace("internal static ", "").replace("private ", "")
    result = result.replace("out Vector3 ", "Vector3& ").replace("out float ", "float& ")
    result = result.replace("Vector3.Min", "Vector3::Min").replace("Vector3.Max", "Vector3::Max")
    result = result.replace("Vector3.one", "Vector3(1, 1, 1)")
    return result.replace("Time.frameCount", "frame")


CPP = r'''
#include <algorithm>
#include <cmath>
#include <iostream>
#include <random>
#include <stdexcept>
struct Vector3 {
 float x,y,z;
 Vector3(float a=0,float b=0,float c=0):x(a),y(b),z(c){}
 static Vector3 Min(Vector3 a,Vector3 b){return {std::min(a.x,b.x),std::min(a.y,b.y),std::min(a.z,b.z)};}
 static Vector3 Max(Vector3 a,Vector3 b){return {std::max(a.x,b.x),std::max(a.y,b.y),std::max(a.z,b.z)};}
};
Vector3 operator+(Vector3 a,Vector3 b){return {a.x+b.x,a.y+b.y,a.z+b.z};}
Vector3 operator-(Vector3 a,Vector3 b){return {a.x-b.x,a.y-b.y,a.z-b.z};}
Vector3 operator*(Vector3 a,float n){return {a.x*n,a.y*n,a.z*n};}
void require(bool pass,const char* name){if(!pass)throw std::runtime_error(name);}
'''

MAIN = r'''
int main() {
 try {
  std::mt19937 random(193);
  std::uniform_real_distribution<float> unit(0,1);
  int points=0;
  for(int sample=0;sample<2000;sample++) {
   Vector3 start{unit(random)*2000-1000,unit(random)*30,unit(random)*2000-1000};
   Vector3 end=start+Vector3(unit(random)*8-4,unit(random)*6-3,unit(random)*8-4);
   float radius=.06f+unit(random)*1.5f;
   Vector3 center,half;
   float distance;
   ContactOverlapPrism(start,end,radius,center,half,distance);
   Vector3 minimum{center.x-half.x,center.y-distance-half.y,center.z-half.z};
   Vector3 maximum=center+half;
   require(std::isfinite(distance)&&distance>0,"invalid downward sweep");
   require(center.y-half.y>std::max(start.y,end.y)+radius,"cast starts inside original envelope");
   // Every sampled sphere on the original centre segment must fit inside the
   // downward swept prism, including both cap spheres and opposite directions.
   for(int i=0;i<98;i++) {
    float t=i==0?0:i==1?1:unit(random);
    float z=unit(random)*2-1,angle=unit(random)*6.283185307f;
    float radial=std::sqrt(std::max(0.f,1-z*z));
    Vector3 point=start+(end-start)*t+Vector3(radial*std::cos(angle),z,radial*std::sin(angle))*radius;
    constexpr float epsilon=.00025f;
    require(point.x>=minimum.x-epsilon&&point.x<=maximum.x+epsilon&&
            point.y>=minimum.y-epsilon&&point.y<=maximum.y+epsilon&&
            point.z>=minimum.z-epsilon&&point.z<=maximum.z+epsilon,
            "refinement shrank original sphere-capsule envelope");
    points++;
   }
  }
  // Existing broad-flutter cases start their last sphere below its radius.
  // The production prism must start above y=0 and sweep through it with a
  // positive contact distance. These are geometric predictions, not PhysX.
  int planeCases=0;
  for(float radius:{.2f,.5f,.8f})for(float height:{.04f,.15f,.4f,.7f}) {
   if(height>=radius)continue;
   Vector3 center,half;float distance;
   ContactOverlapPrism({0,height,0},{.5f,.025f,.2f},radius,center,half,distance);
   float firstPlaneDistance=center.y-half.y;
   require(firstPlaneDistance>0&&firstPlaneDistance<=distance,"flat floor remains initial overlap");
   planeCases++;
  }
  Budget budget;
  budget.BeginFrame();
  budget.landingPlansThisFrame=2;
  // Multiple plans and their failed attempts share the actual production
  // admission counter; a same-frame BeginFrame call must not reset it.
  for(int i=0;i<budget.MaximumPhysicsQueriesPerFrame;i++) {
   if(i==17)budget.BeginFrame();
   require(budget.TryPhysicsQuery(),"budget ended early");
  }
  require(!budget.TryPhysicsQuery()&&budget.exhaustedPhysicsBudget,"query escaped shared ceiling");
  require(budget.physicsQueriesThisFrame==budget.MaximumPhysicsQueriesPerFrame,"denied query changed counter");
  require(budget.landingPlansThisFrame==2,"same frame reset landing budget");
  budget.frame++;
  budget.BeginFrame();
  require(budget.physicsQueriesThisFrame==0&&budget.TryPhysicsQuery(),"next frame did not recover");
  require(budget.landingPlansThisFrame==0,"landing budget did not recover");
  std::cout<<"AARIS_LEAF_CONTACT_PRISM_PASS capsule_points="<<points<<" plane_cases="<<planeCases
           <<" shared_query_limit="<<budget.MaximumPhysicsQueriesPerFrame<<"\n";
 } catch(const std::exception& error){std::cerr<<error.what()<<'\n';return 2;}
}
'''


def main():
    compiler = shutil.which("g++") or shutil.which("clang++")
    if not compiler:
        raise SystemExit("A C++ compiler is required for the production arithmetic checks")
    source = RUNTIME.read_text()
    limit = re.search(r"private const int MaximumPhysicsQueriesPerFrame = (\d+);", source)
    if limit is None:
        raise AssertionError("Missing shared physics-query budget")
    budget = ("struct Budget { int frame=1, admissionFrame=-1, queryCount=0, blastCount=0, "
              "physicsQueriesThisFrame=0, landingPlansThisFrame=0; bool exhaustedPhysicsBudget=false; "
              "static constexpr int MaximumPhysicsQueriesPerFrame=" + limit.group(1) + ";\n"
              + method(source, "BeginFrame") + "\n" + method(source, "TryPhysicsQuery") + "\n};\n")
    with tempfile.TemporaryDirectory(prefix="aaris-leaf-contact-", dir="/tmp") as temporary:
        directory = Path(temporary)
        cpp = directory / "contact.cpp"
        executable = directory / "contact"
        cpp.write_text(CPP + method(source, "ContactOverlapPrism") + "\n" + budget + MAIN)
        subprocess.run([compiler, "-std=c++17", "-O2", "-Wall", "-Wextra", str(cpp),
                        "-o", str(executable)], check=True, timeout=60)
        subprocess.run([str(executable)], check=True, timeout=30)


if __name__ == "__main__":
    main()
