#!/usr/bin/env python3
"""Exercise production flight C# and its extracted HLSL math, without Unity/APK.

The HLSL arithmetic is adapted to small C++ vector types for differential tests.
This is NOT a graphics-driver or complete URP shader compilation test.
"""
import argparse
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def function(source, name):
    start = re.search(r'^(?:float3|float|void) ' + re.escape(name) + r'\(', source, re.M)
    if not start:
        raise AssertionError('Missing production HLSL function: ' + name)
    opening = source.index('{', start.start())
    depth = 1
    end = opening + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start.start():end]


CPP_TYPES = r'''
#include <algorithm>
#include <cmath>
#include <iomanip>
#include <iostream>
#include <stdexcept>
struct float3 {
 float x,y,z;
 float3(float a=0,float b=0,float c=0):x(a),y(b),z(c){}
 float3& operator*=(float s){x*=s;y*=s;z*=s;return *this;}
};
struct float4 {
 float x,y,z,w;
 float4(float a=0,float b=0,float c=0,float d=0):x(a),y(b),z(c),w(d){}
 float4(float3 v,float d):x(v.x),y(v.y),z(v.z),w(d){}
 float4& operator*=(float s){x*=s;y*=s;z*=s;w*=s;return *this;}
};
float3 operator+(float3 a,float3 b){return {a.x+b.x,a.y+b.y,a.z+b.z};}
float3 operator-(float3 a,float3 b){return {a.x-b.x,a.y-b.y,a.z-b.z};}
float3 operator*(float3 a,float s){return {a.x*s,a.y*s,a.z*s};}
float3 operator*(float s,float3 a){return a*s;}
float3 xyz(float4 a){return {a.x,a.y,a.z};}
void setXYZ(float4& a,float3 v){a.x=v.x;a.y=v.y;a.z=v.z;}
float dot(float3 a,float3 b){return a.x*b.x+a.y*b.y+a.z*b.z;}
float dot(float4 a,float4 b){return a.x*b.x+a.y*b.y+a.z*b.z+a.w*b.w;}
float3 cross(float3 a,float3 b){return {a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x};}
float rsqrt(float a){return 1.0f/std::sqrt(a);}
float frac(float a){return a-std::floor(a);}
float abs(float a){return std::fabs(a);}
float max(float a,float b){return std::max(a,b);}
float clamp(float a,float lo,float hi){return std::max(lo,std::min(hi,a));}
float saturate(float a){return clamp(a,0.0f,1.0f);}
float lerp(float a,float b,float t){return a+(b-a)*t;}
void sincos(float a,float& s,float& c){s=std::sin(a);c=std::cos(a);}
bool finite(float3 a){return std::isfinite(a.x)&&std::isfinite(a.y)&&std::isfinite(a.z);}
void require(bool value,const char* name){if(!value)throw std::runtime_error(name);}
'''

CPP_MAIN = r'''
int main(int argc,char**) {
 try {
  if(argc>1) {
   float3 sources[]={{0,1,0},{0,-1,0},{1,0,0},{0,0,1},{0.0001f,-1,0}};
   float3 grounds[]={{0,1,0},{0.4f,0.8f,0.2f},{0,-1,0}};
   float seeds[]={0,0.499f,0.5f,0.99f};
   float times[]={0,0.1f,0.3f,1,10};
   float settles[]={0,0.2f,0.5f,1};
   int cases=0;
   for(auto source:sources)for(auto ground:grounds)for(float seed:seeds)
    for(float t:times)for(float settle:settles) {
     float3 u,v,n;
     AarisLeafFrame(source,ground,{12,3,-8},3.5f,{seed,0.4f,1.5f,0.7f},t,settle,u,v,n);
     require(finite(u)&&finite(v)&&finite(n),"non-finite orientation");
     require(abs(dot(u,u)-1)<0.0001f&&abs(dot(v,v)-1)<0.0001f&&abs(dot(n,n)-1)<0.0001f,"card changed scale");
     require(abs(dot(u,v))<0.0001f&&abs(dot(u,n))<0.0001f&&abs(dot(v,n))<0.0001f,"card frame lost orthogonality");
     if(settle==1)require(dot(n,AarisLeafSafeNormal(ground))>0.9998f,"contact normal mismatch");
     if(t==0&&settle==0)require(dot(n,AarisLeafSafeNormal(source))>0.9998f,"release normal mismatch");
     cases++;
    }
   std::cout<<"AARIS_LEAF_SHADER_MATH_PASS orientation_cases="<<cases<<"\n";
   return 0;
  }
  std::cout<<std::setprecision(9);
  float a[20];
  while(std::cin>>a[0]) {
   for(int i=1;i<20;i++)if(!(std::cin>>a[i]))return 3;
   auto p=AarisLeafPosition({a[0],a[1],a[2]},{a[3],a[4],a[5]},
      {a[6],a[7],a[8]},a[9],{a[10],a[11],a[12],a[13]},{a[14],0,a[15]},a[16]);
   std::cout<<p.x<<' '<<p.y<<' '<<p.z<<'\n';
  }
 } catch(const std::exception& error) {std::cerr<<error.what()<<'\n';return 2;}
}
'''


def shader_math(directory):
    compiler = shutil.which('g++') or shutil.which('clang++')
    if not compiler:
        raise SystemExit('C++ compiler missing for production HLSL arithmetic checks')
    source = (ROOT / 'Assets/Resources/Shaders/AarisLeafMotion.hlsl').read_text()
    names = ['AarisLeafWave', 'AarisLeafPosition',
             'AarisLeafSafeNormal', 'AarisLeafRotate', 'AarisLeafFrame']
    math_source = '\n'.join(function(source, name) for name in names)
    # Only language adapters: out references and the one writable XYZ swizzle.
    math_source = math_source.replace('out float3 ', 'float3& ')
    math_source = math_source.replace('rotation.xyz *= settle;',
                                      'setXYZ(rotation, xyz(rotation) * settle);')
    math_source = re.sub(r'\b([A-Za-z_]\w*)\.xyz\b', r'xyz(\1)', math_source)
    math_source = re.sub(r'(?<![\w.])(\d+\.\d+)(?![\w.])', r'\1f', math_source)
    path = directory / 'leaf-shader-math.cpp'
    path.write_text(CPP_TYPES + math_source + CPP_MAIN)
    executable = directory / 'leaf-shader-math'
    subprocess.run([compiler, '-std=c++17', '-O2', '-Wall', '-Wextra', str(path),
                    '-o', str(executable)], check=True, timeout=60)
    subprocess.run([str(executable), '--orientation'], check=True, timeout=30)
    # Both passes must use exactly the same vertex/alpha implementation.
    shader = (ROOT / 'Assets/Resources/Shaders/AarisFallingLeaves.shader').read_text()
    assert shader.count('#pragma vertex AarisLeafVert') == 2
    assert shader.count('#include "AarisLeafMotion.hlsl"') == 2
    assert '"LightMode"="DepthOnly"' in shader
    assert '"LightMode"="UniversalForwardOnly"' in shader
    assert 'float4(2.0, 2.0, 0.0, 1.0)' in source
    assert '_Time.' not in source and '_WindEnergy' not in source
    # One atlas read for both cutouts. A 64px tile at the coarsest
    # permitted mip must still span at least eight texels.
    sample = source.split('half4 AarisLeafTexture(', 1)[1].split('return texel;', 1)[0]
    assert sample.count('SAMPLE_TEXTURE2D') == 1
    assert 'SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_BaseMap, input.uv, mip)' in sample
    assert 'fwidth(input.uv) * 512.0' in sample and 'clip(texel.a - cutoff)' in sample
    cap = float(re.search(r'float mip = min\(([\d.]+), log2', sample)[1])
    assert 64 / (2 ** math.ceil(cap)) >= 8
    curve = re.search(r'_Cutoff \* lerp\(([\d.]+)h, ([\d.]+)h, saturate\(\(span - 1.0\) \* ([\d.]+)\)', sample)
    near, far, rate = map(float, curve.groups())
    # The sparse needle cards average around 6/255 alpha. Preserve
    # transparent gaps while retaining these filtered fragments at distance.
    assert 0 < 0.20 * far < 6 / 255 < 0.20 * near < 0.20
    assert 0 < rate <= 1 and (8 - 1) * rate >= 1
    print('AARIS_LEAF_SHARED_PASS_CONTRACT_PASS', flush=True)
    return executable


def csharp(directory):
    editor_data = os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if editor_data:
        editor = Path(editor_data)
        mono = editor / 'MonoBleedingEdge/bin/mono'
        compiler = [str(mono), str(editor / 'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono, mcs = shutil.which('mono'), shutil.which('mcs')
        if not mono or not mcs:
            raise SystemExit('C# toolchain missing: set AARIS_UNITY_EDITOR_DATA or use existing mono-mcs')
        compiler = [mcs]
    executable = directory / 'leaf-motion-tests.exe'
    sources = [ROOT / 'Assets/AarisWorld/Scripts/AarisLeafMotion.cs',
               ROOT / 'Assets/AarisWorld/Scripts/AarisFoliageReactions.cs',
               ROOT / 'Assets/AarisWorld/Scripts/AarisLandscapeWind.cs',
               ROOT / 'Assets/AarisWorld/Scripts/AarisWindTreeIndex.cs',
               ROOT / 'Tools/Validation/LeafMotionUnityStubs.cs',
               ROOT / 'Tools/Validation/FoliageReactionTests.cs',
               ROOT / 'Tools/Validation/LivingWindTests.cs',
               ROOT / 'Tools/Validation/LeafMotionTests.cs']
    subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+',
                   '-out:' + str(executable)] + [str(path) for path in sources],
                   check=True, timeout=60)
    subprocess.run([str(mono), str(executable)], check=True, cwd=ROOT, timeout=60)
    return subprocess.check_output([str(mono), str(executable), '--fixtures'],
                                   text=True, timeout=60)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--shader-math-only', action='store_true')
    parser.add_argument('--csharp-only', action='store_true')
    args = parser.parse_args()
    if args.shader_math_only and args.csharp_only:
        parser.error('Choose only one partial mode')
    with tempfile.TemporaryDirectory(prefix='aaris-leaf-motion-', dir='/tmp') as temporary:
        directory = Path(temporary)
        shader = None if args.csharp_only else shader_math(directory)
        if args.shader_math_only:
            return
        fixtures = csharp(directory)
        if args.csharp_only:
            return
        actual = subprocess.check_output([str(shader)], input=fixtures, text=True, timeout=30).splitlines()
        expected = fixtures.splitlines()
        assert len(actual) == len(expected) == 400
        worst = 0.0
        for line, result in zip(expected, actual):
            cpu = list(map(float, line.split()))[-3:]
            gpu_math = list(map(float, result.split()))
            assert len(gpu_math) == 3
            for reference, observed in zip(cpu, gpu_math):
                difference = abs(reference - observed)
                worst = max(worst, difference)
                assert math.isfinite(observed) and difference <= 0.00025, (reference, observed)
        print(f'AARIS_LEAF_POSITION_DIFFERENTIAL_PASS samples={len(actual)} max_error_m={worst:.9g}')


if __name__ == '__main__':
    main()
