"""Assertions on saved map structure and measured ground geometry.

These checks do not substitute for a Unity import, render, navigation or playtest.
They fail the assembly before generated assets can reach the repository branch.
"""
import hashlib,json,math,re
from pathlib import Path
import numpy as np
import yaml
from sculpt import SEA,STEP,sample
from mesh_buffers import read_mesh, validate_mesh

def validate(t,sites,roads,buildings,spawns,models):
    checks={};h=t.h
    def check(name,condition,detail):
        checks[name]={'passed':bool(condition),'detail':detail}
        assert condition,(name,detail)
    check('exactly_four_1000m_tiles',len(t.sources)==4 and h.shape==(4097,4097),list(t.sources))
    seams=[]
    for a,b,axis in [('1_1','2_1','X'),('1_2','2_2','X'),('1_1','1_2','Z'),('2_1','2_2','Z')]:
        def tile(tag):
            i,j=map(int,tag.split('_'));return np.asarray(t.data[tag]['m_Heightmap']['m_Heights']).reshape(2049,2049)
        aa,bb=tile(a),tile(b);diff=aa[:,-1]-bb[:,0] if axis=='X' else aa[-1,:]-bb[0,:]
        seams.append({'tiles':[a,b],'axis':axis,'maximum_difference_m':float(np.max(np.abs(diff))*800/32766)})
    check('all_terrain_edges_match',all(s['maximum_difference_m']==0 for s in seams),seams)
    boundary=np.r_[h[0],h[-1],h[:,0],h[:,-1]]
    check('outer_edges_below_ocean',float(boundary.max())<SEA-20,{'highest_boundary_m':float(boundary.max()),'sea_level_m':SEA})
    check('at_least_ten_districts',len(sites)>=10,len(sites))
    placed={b['model'] for b in buildings}
    check('all_17_unique_models_used',len(models)==17 and placed==set(models),sorted(placed))
    foundations=[]
    for b in buildings:
        if b['model']=='CanalTown':continue
        q=b['aabb_xz_m'];xx,zz=np.meshgrid(np.linspace(q[0],q[2],7),np.linspace(q[1],q[3],7));yy=sample(h,xx,zz)
        foundations.append(float(np.max(np.abs(yy-b['ground_y_m']))))
    check('building_foundations_flat',max(foundations)<.03,{'max_deviation_m':max(foundations),'instances':len(buildings)})
    occupied=[]
    for i,a in enumerate(buildings):
        for b in buildings[i+1:]:
            q=a['aabb_xz_m'];r=b['aabb_xz_m']
            if q[0]<r[2] and q[2]>r[0] and q[1]<r[3] and q[3]>r[1]:occupied.append([a['name'],b['name']])
    check('no_building_aabb_overlap',not occupied,occupied)
    spawn_stats=[]
    for sp in spawns:
        x,y,z=sp['position_m'];ex,ez=sp['exit_world_xz_m'];xx,zz=np.meshgrid(np.linspace(x-3,x+3,7),np.linspace(min(z-6,ez),max(z+6,ez),13));yy=sample(h,xx,zz)
        distance=float(np.max(np.abs(yy-y)));grounderr=abs(float(sample(h,x,z))-y)
        yaw=math.degrees(math.atan2(ex-x,ez-z));yawerr=abs(((yaw-sp['yaw_degrees']+180)%360)-180)
        spawn_stats.append({'name':sp['name'],'ground_error_m':grounderr,'pad_max_deviation_m':distance,'exit_yaw_error_degrees':yawerr,'position_m':sp['position_m']})
    check('empty_vehicle_bays_flat_and_grounded',len(spawns)>=26 and max(s['pad_max_deviation_m'] for s in spawn_stats)<.03 and max(s['ground_error_m'] for s in spawn_stats)<.001,spawn_stats)
    check('vehicle_yaw_faces_exit',all(s['exit_yaw_error_degrees']<.001 for s in spawn_stats),'Unity +Z points towards the connecting street')
    categories={s['name'] for s in sites if any(v['district']==s['name'] for v in spawns)}
    check('every_district_has_vehicle_bays',len(categories)==len(sites),sorted(categories))
    # Inspect retained native instances, including terrain rocks/shrubs, in each full bay/corridor.
    blocked=[]
    for tag,data in t.data.items():
        i,j=map(int,tag.split('_'))
        for inst in data['m_DetailDatabase']['m_TreeInstances']:
            p=inst['position'];x=(i-2)*1000+p['x']*1000;z=(j-2)*1000+p['z']*1000
            for sp in spawns:
                sx,sy,sz=sp['position_m'];ez=sp['exit_world_xz_m'][1]
                if abs(x-sx)<8 and min(sz-9,ez-3)<z<max(sz+9,ez+3):blocked.append(sp['name'])
    check('no_terrain_instances_in_vehicle_bays',not blocked,blocked)
    external=[r for r in roads if 'sites' in r];connected={0}
    for _ in sites:
        for r in external:
            a,b=r['sites']
            if a in connected or b in connected:connected.update([a,b])
    check('connected_district_road_graph',len(connected)==len(sites),{'connected_districts':len(connected),'road_links':len(external)})
    grades=[]
    for r in external:
        p=np.array(r['points']);dist=np.linalg.norm(np.diff(p[:,[0,2]],axis=0),axis=1);grade=np.abs(np.diff(p[:,1]))/np.maximum(dist,.01)
        grades.append({'road':r['name'],'max_grade_percent':float(grade.max()*100),'length_m':float(dist.sum())})
    check('roads_have_bounded_grades',max(v['max_grade_percent'] for v in grades)<12,grades)
    road_obstacles=[]
    for r in roads:
        p=np.asarray(r['points'])
        # Densify long straight internal streets before measuring building clearance.
        coords=[]
        for a,b in zip(p[:-1],p[1:]):
            n=max(2,int(np.linalg.norm(b[[0,2]]-a[[0,2]])))
            coords.extend(np.linspace(a,b,n))
        a=np.asarray(coords);margin=r['width']/2+.25
        for b in buildings:
            q=b['aabb_xz_m'];dx=np.maximum(np.maximum(q[0]-a[:,0],a[:,0]-q[2]),0);dz=np.maximum(np.maximum(q[1]-a[:,2],a[:,2]-q[3]),0)
            if np.min(np.hypot(dx,dz))<margin:road_obstacles.append([r['name'],b['name']])
    check('no_roads_through_buildings',not road_obstacles,road_obstacles)
    canals=[]
    for b in buildings:
        if 'canal_basin' not in b:continue
        x,z=b['canal_basin']['center_xz_m'];bed=float(sample(h,x,z));ground=b['ground_y_m']
        canals.append({'district':b['district'],'ground_m':ground,'bed_m':bed,'model_root_y_m':b['position_m'][1]})
    check('canal_bed_excavated_under_authored_water',all(abs(c['ground_m']-c['bed_m']-1.25)<.03 for c in canals),canals)
    # Actual data-file hashes are supplied for rechecking a checkout independently.
    files={str(p.relative_to(Path.cwd())):{'sha256':hashlib.sha256(p.read_bytes()).hexdigest(),'size':p.stat().st_size} for p in t.sources.values()}
    return {'schema_version':1,'status':'offline_checks_passed','unity_editor_import_tested':False,'unity_render_tested':False,'unity_build_tested':False,
        'scene':'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity','map_size_m':[2000,2000],'area_m2':4000000,
        'district_count':len(sites),'building_instance_count':len(buildings),'unique_model_count':len(models),'vehicle_spawn_count':len(spawns),
        'checks':checks,'terrain_files':files,'limitations':['A Unity 6000.3.26f1 import, shader compilation, visual inspection and target-device playtest remain required.',
            'Some source packs contain exterior shells or authored closed doors. No promise that every building is enterable.',
            'The ocean is visual only; swim, damage, map boundary and vehicle gameplay systems are not included.',
            'Roads are graded using an 8% planning target; final measured slopes and maximum appear above after intersections and flat district transitions.',
            'Ground-review LOD meshes and target-device performance require verification after native authoring.']}

def _guid_require(condition, message):
    if not condition:
        raise AssertionError(message)


def _guid_text(path, root):
    """Read only regular project metadata; do not follow checkout/cache links."""
    _guid_require(path.is_relative_to(root), 'GUID input is outside the project: ' + str(path))
    _guid_require(not any(part.is_symlink() for part in (path, *path.parents)),
                  'Symlink GUID input: ' + str(path))
    _guid_require(path.is_file() and path.stat().st_size <= 16 * 1024 * 1024,
                  'Missing or oversized GUID metadata: ' + str(path))
    return path.read_text(encoding='utf-8-sig')


def _guid_json(path, root):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            _guid_require(key not in result, 'Duplicate package JSON key: ' + str(path) + ': ' + key)
            result[key] = value
        return result
    value = json.loads(_guid_text(path, root), object_pairs_hook=unique)
    _guid_require(isinstance(value, dict), 'Package metadata must be an object: ' + str(path))
    return value


def resolved_package_roots(root):
    """Resolve the supported registry/builtin lock entries to unambiguous copies.

    Unity 6 cache directory suffixes may be content hashes. Actual package.json
    identity/version must agree with packages-lock.json; a stale cache, an
    unrelated package or an unimported Samples~ folder cannot satisfy a GUID.
    This offline check deliberately rejects unsupported local/git sources.
    """
    manifests = [root/'Packages/manifest.json', root/'Packages/packages-lock.json']
    cache = root/'Library/PackageCache'
    if not any(p.exists() or p.is_symlink() for p in manifests) and not cache.exists():
        return [], []
    project = _guid_json(manifests[0], root).get('dependencies')
    locked = _guid_json(manifests[1], root).get('dependencies')
    _guid_require(isinstance(project, dict) and isinstance(locked, dict), 'Missing package dependencies')
    for name, version in project.items():
        _guid_require(name in locked and isinstance(locked[name], dict) and
                      locked[name].get('version') == version,
                      'Project dependency differs from resolved lock: ' + name)
    for name, record in locked.items():
        _guid_require(isinstance(record, dict) and record.get('source') in ('registry', 'builtin') and
                      isinstance(record.get('version'), str),
                      'Unsupported or invalid resolved package: ' + name)
    inputs = list(manifests)
    candidates = {name: [] for name in locked}
    # Embedded overrides need their own resolution contract; do not silently
    # use an older cached package when an override is present.
    embedded = sorted((root/'Packages').glob('*/package.json'))
    _guid_require(not embedded, 'Embedded package resolution is not supported by this offline validator')
    for manifest in sorted(cache.glob('*/package.json')):
        inputs.append(manifest)
        value = _guid_json(manifest, root)
        name, version = value.get('name'), value.get('version')
        folder = manifest.parent.name
        _guid_require(isinstance(name, str) and isinstance(version, str) and
                      (folder == name or folder.startswith(name + '@')),
                      'Package directory/identity mismatch: ' + str(manifest))
        if name in locked and version == locked[name]['version']:
            candidates[name].append(manifest.parent)
    roots = []
    for name, paths in sorted(candidates.items()):
        _guid_require(len(paths) <= 1, 'Ambiguous locked package copies: ' + name)
        if paths:
            roots.append((name, locked[name]['version'], paths[0]))
    return roots, inputs


def asset_guid_index(root):
    packages, inputs = resolved_package_roots(root)
    metas = list((root/'Assets').rglob('*.meta'))
    for name, version, directory in packages:
        for path in directory.rglob('*.meta'):
            # Unity intentionally does not import package sample/docs folders
            # ending in ~, or hidden folders. Their GUIDs are not dependencies.
            if any(part.startswith('.') or part.endswith('~') for part in path.relative_to(directory).parts):
                continue
            metas.append(path)
    guids = {}
    for path in sorted(metas):
        matches = re.findall(r'(?m)^guid: ([0-9a-fA-F]{32})\s*$', _guid_text(path, root))
        _guid_require(len(matches) == 1, 'Missing or repeated meta GUID: ' + str(path))
        guids.setdefault(matches[0].lower(), []).append(path)
    inputs.extend(metas)
    return guids, packages, inputs


def asset_guid_dependencies(root, references):
    guids, packages, inputs = asset_guid_index(root)
    missing, resolved = [], {}
    for path in references:
        for guid in re.findall(r'\bguid:\s*([^\s,}]+)', _guid_text(path, root)):
            _guid_require(re.fullmatch('[0-9a-fA-F]{32}', guid) is not None,
                          'Malformed serialized asset GUID: ' + str(path) + ': ' + guid)
            guid = guid.lower()
            if re.fullmatch('0{16}[ef]0{15}', guid):
                continue  # Unity's two serialized builtin-resource GUIDs.
            paths = guids.get(guid, [])
            if not paths:
                missing.append((str(path), guid)); continue
            _guid_require(len(paths) == 1, 'Duplicate referenced asset GUID: ' + guid)
            meta = paths[0]; target = meta.with_suffix('')
            _guid_require(target.is_file() and not target.is_symlink() and
                          not any(part.is_symlink() for part in target.parents),
                          'Meta GUID has no regular asset: ' + str(meta))
            if guid not in resolved:
                with target.open('rb') as stream:
                    prefix = stream.read(128)
                _guid_require(not prefix.startswith(b'version https://git-lfs.github.com/spec/v1'),
                              'Referenced asset is an unhydrated LFS pointer: ' + str(target))
                inputs.append(target)
                resolved[guid] = {'meta': str(meta.relative_to(root)), 'asset': str(target.relative_to(root))}
    return missing, resolved, packages, sorted(set(inputs))


def structural(report_path=None):
    """Check generated Mesh buffers, local scene references and native asset GUIDs."""
    root=Path.cwd();assets=root/'Assets/AarisWorld';count=0;triangles=0
    layouts={}
    for p in sorted(assets.rglob('*.asset')):
        measured=validate_mesh(read_mesh(p),p)
        count+=1;triangles+=measured['triangles']
        key=json.dumps({name:measured[name] for name in ('mesh_version','vertex_data_version',
                        'index_format','stream_strides','active_attributes','channel_layout')},sort_keys=True)
        layouts[key]=layouts.get(key,0)+1
    if not count:raise AssertionError('No Mesh assets in the structural validation scope')
    scene=(root/'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity').read_text()
    ids=re.findall(r'(?m)^--- !u!\d+ &(-?\d+)',scene);assert len(ids)==len(set(ids))
    roots=set(map(int,ids))|{0};localrefs=[int(m) for m in re.findall(r'\{fileID: (-?\d+)\}',scene)];assert set(localrefs)<=roots,set(localrefs)-roots
    assert len(re.findall(r'(?m)^  m_Name: Terrain_[12]_[12]$',scene))==4
    spawn_names=re.findall(r'm_Name: (VehicleSpawnPoint_\d+)\n',scene);layout=json.loads((root/'Docs/MAP_LAYOUT.json').read_text());assert len(spawn_names)==len(layout['vehicle_spawns'])
    references=[*(assets.rglob('*.mat')),*(assets.rglob('*.prefab')),root/'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity']
    missing,resolved,packages,_=asset_guid_dependencies(root,references)
    _guid_require(not missing, 'Unresolved asset GUIDs: ' + str(missing))
    report={'mesh_assets_checked':count,'unique_mesh_triangles':triangles,'scene_objects_and_components_checked':len(ids),'unresolved_asset_guids':missing}
    report['mesh_layouts_checked']=[dict(json.loads(key),mesh_count=value) for key,value in sorted(layouts.items())]
    report['resolved_asset_guids']=resolved
    report['resolved_packages']=[{'name':name,'version':version,'path':str(path.relative_to(root))}
                                 for name,version,path in packages]
    destination=Path(report_path) if report_path is not None else root/'Docs/MAP_STRUCTURE_REPORT.json'
    destination.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report),flush=True)
    return report
if __name__=='__main__':
    import argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--report',type=Path,help='Explicit report path; use /tmp for diagnostic runs')
    structural(parser.parse_args().report)
