"""Tyre normal-map import, wrapped UVs, and usable tangent-frame contracts."""
import importlib.util
from math import isfinite, sqrt
from pathlib import Path
import re
import struct
import unittest
import zlib

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / 'Assets/Resources/AarisVehicles/Authored'
SPEC = importlib.util.spec_from_file_location('bike_tread_generator',ROOT/'Tools/Art/generate_road_bike_tread.py')
TREAD = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(TREAD)


def dot(a,b): return sum(x*y for x,y in zip(a,b))
def cross(a,b): return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
def sub(a,b): return tuple(x-y for x,y in zip(a,b))


def read_obj(path):
    positions,normals,uvs,tyres = [],[],[],[]
    material = None
    for line in path.read_text().splitlines():
        t = line.split()
        if not t: continue
        if t[0]=='v': positions.append(tuple(map(float,t[1:])))
        elif t[0]=='vn': normals.append(tuple(map(float,t[1:])))
        elif t[0]=='vt': uvs.append(tuple(map(float,t[1:])))
        elif t[0]=='usemtl': material=t[1]
        elif t[0]=='f' and material=='Tyre':
            tyres.append([tuple(int(i)-1 for i in word.split('/')) for word in t[1:]])
    return positions,normals,uvs,tyres


class BikeTyreDetail(unittest.TestCase):
    def test_both_lods_have_seam_safe_uvs_and_finite_tangent_frames(self):
        for name,segments in (('AarisRoadBike',40),('AarisRoadBike_LOD1',24)):
            positions,normals,uvs,tyres=read_obj(ASSETS/(name+'.obj'))
            self.assertTrue(tyres and uvs)
            self.assertTrue(all(isfinite(v) for uv in uvs for v in uv))
            self.assertAlmostEqual(min(v for u,v in uvs),0.)
            self.assertAlmostEqual(max(v for u,v in uvs),10.)
            front,rear=0,0
            for face in tyres:
                self.assertEqual(len(face),3)
                self.assertTrue(all(len(corner)==3 for corner in face))
                self.assertTrue(all(0<=p<len(positions) and 0<=u<len(uvs) and 0<=n<len(normals) for p,u,n in face))
                p=[positions[i] for i,u,n in face]; uv=[uvs[u] for i,u,n in face]
                self.assertLessEqual(max(q[1] for q in uv)-min(q[1] for q in uv),10/segments+2e-6,
                    'A seam triangle must not stretch one repeated tile over the whole circumference')
                self.assertLessEqual(max(q[0] for q in uv)-min(q[0] for q in uv),.18)
                e1,e2=sub(p[1],p[0]),sub(p[2],p[0]); d1,d2=sub(uv[1],uv[0]),sub(uv[2],uv[0])
                determinant=d1[0]*d2[1]-d1[1]*d2[0]
                self.assertGreater(abs(determinant),1e-7,'Normal mapping requires a nondegenerate UV triangle')
                tangent=tuple((e1[k]*d2[1]-e2[k]*d1[1])/determinant for k in range(3))
                bitangent=tuple((e2[k]*d1[0]-e1[k]*d2[0])/determinant for k in range(3))
                normal=tuple(sum(normals[n][k] for i,u,n in face) for k in range(3))
                normal=tuple(v/sqrt(dot(normal,normal)) for v in normal)
                projected=tuple(tangent[k]-normal[k]*dot(tangent,normal) for k in range(3))
                self.assertGreater(dot(projected,projected),1e-7)
                self.assertGreater(abs(dot(cross(normal,projected),bitangent)),1e-7,
                    'The imported tangent frame must have a defined handedness on both sidewalls')
                if sum(v[2] for v in p)>0: front+=1
                else: rear+=1
            self.assertEqual(front,rear)

    def test_one_small_normal_tile_is_repeatable_and_has_bounded_unit_normals(self):
        data=(ASSETS/TREAD.NAME).read_bytes()
        self.assertEqual(data[:8],b'\x89PNG\r\n\x1a\n')
        payload=bytearray(); offset=8; size=None
        while offset<len(data):
            length=struct.unpack('>I',data[offset:offset+4])[0]; kind=data[offset+4:offset+8]
            chunk=data[offset+8:offset+8+length]
            if kind==b'IHDR': size=struct.unpack('>IIBBBBB',chunk)
            if kind==b'IDAT': payload.extend(chunk)
            offset+=length+12
        self.assertEqual(size,(64,256,8,6,0,0,0))
        rows=zlib.decompress(payload); stride=64*4+1
        self.assertTrue(all(rows[i*stride]==0 for i in range(256)))
        pixels=b''.join(rows[i*stride+1:(i+1)*stride] for i in range(256))
        self.assertEqual(pixels,TREAD.pixels(),'The committed texture must be reproducible from its original generator')
        detailed=0
        for i in range(0,len(pixels),4):
            n=tuple(v/255*2-1 for v in pixels[i:i+3])
            self.assertAlmostEqual(sqrt(dot(n,n)),1.,delta=.015)
            self.assertGreater(n[2],.50,'Extreme normal slopes can sparkle or fold the rubber shading')
            self.assertEqual(pixels[i+3],255)
            if n[0]*n[0]+n[1]*n[1]>.04: detailed+=1
        self.assertGreater(detailed,1200,'The tyre map must contain real channel detail rather than a flat normal')
        for u in (.07,.2,.3,.425,.5,.575,.7,.8,.93):
            a,b=TREAD.normal(u,0),TREAD.normal(u,1)
            self.assertLess(sum(abs(a[k]-b[k]) for k in range(3)),1e-8)

    def test_importers_preserve_guids_and_supply_normal_map_tangents(self):
        for name,guid in (('AarisRoadBike','c52eefa9fdea5f56848ac4c493360120'),
                          ('AarisRoadBike_LOD1','65fa12a4bcc4553eb75c35328796d385')):
            meta=(ASSETS/(name+'.obj.meta')).read_text()
            self.assertIn('guid: '+guid,meta)
            self.assertRegex(meta,r'(?m)^\s+tangentImportMode: 3$')
            self.assertRegex(meta,r'(?m)^\s+normalImportMode: 0$')
            self.assertRegex(meta,r'(?m)^\s+isReadable: 0$')
        normal=(ASSETS/(TREAD.NAME+'.meta')).read_text()
        for name,value in (('textureType',1),('sRGBTexture',0),('enableMipMap',1),
                           ('isReadable',0),('maxTextureSize',256),('wrapU',1),('wrapV',0)):
            self.assertRegex(normal,r'(?m)^\s+'+name+': '+str(value)+'$')


if __name__=='__main__': unittest.main()
