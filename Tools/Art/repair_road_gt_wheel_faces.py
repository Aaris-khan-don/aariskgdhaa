#!/usr/bin/env python3
"""Repair the GT wheel axial face under the existing Unity OBJ X conversion.

Run once on the frozen GT candidate, then use --check for repeatable validation.
Only Chrome is reflected about the original wheel's axial center. Tyre shape,
whole-wheel AABB, pivots, material slots and triangle count remain unchanged.
"""
import argparse
import hashlib
import json
from math import cos, sin, pi
from pathlib import Path

INPUT_SHA256 = {
    'fl': '547eb2897a404848370f742b98fd762221ee87abb0c7049d6394da04c0f18ad0',
    'fr': 'f790bf21ceac54c94c389ca133e7b34f5477d57ff791edb6693f260fbd62ede5',
    'rl': 'f2172c522205145ed3fc9180dcc19b8e712d6e41d6eb09ea38776a80aa184561',
    'rr': 'd1bc44b09ac25ae5d5b9a47b6346f3cf080bd10625c66dd49ef298f9ddee5503',
}
CHROME = 'AarisRoadGT_Chrome'
TYRE = 'AarisRoadGT_Tyre'


def read(text):
    vertices, normals, faces, materials = [], [], [], []
    surface = None
    for line in text.splitlines():
        words = line.split()
        if not words:
            continue
        if words[0] == 'v': vertices.append(tuple(map(float, words[1:])))
        elif words[0] == 'vn': normals.append(tuple(map(float, words[1:])))
        elif words[0] == 'vt': raise ValueError('Unexpected wheel UV contract')
        elif words[0] == 'usemtl': surface = words[1]; materials.append(surface)
        elif words[0] == 'f':
            if len(words) != 4: raise ValueError('Wheel source must be triangulated')
            faces.append((surface, tuple(tuple(int(x)-1 for x in item.split('//')) for item in words[1:])))
    if materials != [CHROME, TYRE]: raise ValueError('Wheel material slot order changed')
    return vertices, normals, faces, materials


def bounds(vertices):
    return [(min(p[i] for p in vertices), max(p[i] for p in vertices)) for i in range(3)]


def outboard_hit(vertices, normals, faces, side, y, z):
    """Nearest front-facing surface from source +X for left, -X for right.

    Native V4 evidence establishes that Unity imports OBJ X with opposite sign.
    Therefore raw FL/RL source +X is the actual native left outboard face.
    """
    hits = []
    for surface, face in faces:
        a,b,c = [vertices[p] for p,n in face]
        d = (b[2]-c[2])*(a[1]-c[1]) + (c[1]-b[1])*(a[2]-c[2])
        if abs(d) < 1e-12: continue
        u = ((b[2]-c[2])*(y-c[1])+(c[1]-b[1])*(z-c[2]))/d
        v = ((c[2]-a[2])*(y-c[1])+(a[1]-c[1])*(z-c[2]))/d
        if min(u,v,1-u-v) < -1e-7: continue
        # Do not accept an inward-facing surface that would be culled.
        if side*sum(normals[n][0] for p,n in face) <= 1e-9: continue
        hits.append((side*(u*a[0]+v*b[0]+(1-u-v)*c[0]), surface))
    if not hits: raise ValueError('Outboard ray missed visible wheel geometry')
    return max(hits)


def visibility_check(data, suffix):
    vertices,normals,faces,materials = data
    side = -1 if suffix.endswith('r') else 1
    advances = []
    for i in range(10):
        theta = 2*pi*i/10 + .12*(.150/.243)
        spoke,material = outboard_hit(vertices,normals,faces,side,-.001+.150*cos(theta),.150*sin(theta))
        gap,gap_material = outboard_hit(vertices,normals,faces,side,-.001+.150*cos(theta+pi/10),.150*sin(theta+pi/10))
        if material != CHROME or gap_material != CHROME: raise ValueError('Unexpected wheel face material')
        advance = spoke-gap
        if advance < .030:
            raise ValueError('Native-outboard spoke hidden by rotor: '+suffix+' spoke '+str(i)+' clearance '+str(advance))
        advances.append(advance)
    # At the hub, the small cap must lead the brake annulus as well.
    cap,_ = outboard_hit(vertices,normals,faces,side,-.001,0)
    gap,_ = outboard_hit(vertices,normals,faces,side,-.001+.150*cos(.4),.150*sin(.4))
    if cap-gap < .025: raise ValueError('Center cap is hidden behind the rotor')
    return {'outboard_source_x_sign':side,'minimum_spoke_rotor_clearance':min(advances),
            'cap_rotor_clearance':cap-gap,'triangles':len(faces),'bounds':bounds(vertices)}


def repair(text, suffix):
    vertices,normals,faces,materials = read(text)
    old_bounds = bounds(vertices)
    sets = {m:{p for surface,face in faces if surface == m for p,n in face} for m in materials}
    if sets[CHROME] & sets[TYRE]: raise ValueError('Unexpected shared Chrome/Tyre position indices')
    original_tyre = {p:vertices[p] for p in sets[TYRE]}
    side = -1 if suffix.endswith('r') else 1
    twice_center = side*(.2437 if suffix.startswith('r') else .1873)
    for p in sets[CHROME]:
        x,y,z = vertices[p]; vertices[p] = (round(twice_center-x,6),y,z)
    mirrored = {}
    normal_ids = {n:i for i,n in enumerate(normals)}
    for surface,face in faces:
        if surface != CHROME: continue
        for p,n in face:
            if n in mirrored: continue
            old = normals[n]; new = (-old[0],old[1],old[2])
            if new not in normal_ids: normal_ids[new] = len(normals); normals.append(new)
            mirrored[n] = normal_ids[new]
    repaired_faces = []
    for surface,face in faces:
        if surface == CHROME:
            face = tuple((p,mirrored[n]) for p,n in (face[0],face[2],face[1]))
        repaired_faces.append((surface,face))
    if bounds(vertices) != old_bounds or any(vertices[p] != original_tyre[p] for p in sets[TYRE]):
        raise ValueError('Wheel envelope or tyre geometry changed')
    lines = ['# GT wheel outboard face corrected for the existing Unity OBJ X conversion',
             'mtllib AarisRoadGT.mtl','o AarisRoadGT_wheel_'+suffix,'s 1']
    lines += ['v %.6f %.6f %.6f'%p for p in vertices]
    lines += ['vn %.6f %.6f %.6f'%n for n in normals]
    for material in materials:
        lines.append('usemtl '+material)
        lines += ['f '+' '.join('%d//%d'%(p+1,n+1) for p,n in face)
                  for surface,face in repaired_faces if surface == material]
    result = '\n'.join(lines)+'\n'
    evidence = visibility_check(read(result), suffix)
    return result, evidence


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--asset-dir', type=Path, required=True)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    pending, report = [], {}
    for suffix, expected in INPUT_SHA256.items():
        path = args.asset_dir/('AarisRoadGT_wheel_'+suffix+'.obj')
        data = path.read_bytes(); actual = hashlib.sha256(data).hexdigest()
        if args.check:
            report[suffix] = visibility_check(read(data.decode()),suffix)
        else:
            if actual != expected: raise ValueError('Unexpected GT wheel revision; no writes performed: '+str(path))
            result,evidence = repair(data.decode(),suffix)
            pending.append((path,result)); report[suffix] = evidence
            report[suffix]['input_sha256'] = actual
            report[suffix]['output_sha256'] = hashlib.sha256(result.encode()).hexdigest()
    for path,result in pending:
        temp = path.with_name(path.name+'.repair-tmp'); temp.write_text(result); temp.replace(path)
    print(json.dumps(report,indent=2))


if __name__ == '__main__': main()
