"""Validate saved ground gameplay, forest clearances and references; not a playtest."""
import ast,hashlib,json,re,sys
from pathlib import Path
import numpy as np
import yaml
from tree_sitter import Language,Parser
import tree_sitter_c_sharp
ROOT=Path.cwd()
sys.path.insert(0,str(ROOT/'Tools/MapBuild'))
from ground_review import DAYLIGHT_SHADER,documents,segment_distance

# Script asset in the pinned Universal Render Pipeline package.
URP_CAMERA_DATA_SCRIPT = {'fileID': 11500000, 'guid': 'a79441f348de89743a2939f4d699eac1', 'type': 3}

def refs(value):
    if isinstance(value,dict):
        if 'fileID'in value:yield value
        for v in value.values():yield from refs(v)
    elif isinstance(value,list):
        for v in value:yield from refs(v)

def visual_stage_ids(objects):
    meta=ROOT/'Assets/AarisWorld/Scripts/AarisChunkVisualStage.cs.meta'
    if not meta.exists():
        return set()
    guid=re.search(r'(?m)^guid: ([0-9a-f]+)$',meta.read_text())[1]
    stages=[d for _,_,kind,d in objects if kind=='MonoBehaviour' and
            d.get('m_Script', {}).get('guid')==guid]
    assert len(stages)<=1, 'Only one visual stage may own a detail scene'
    if not stages:
        return set()
    stage=stages[0]
    stage_id=stage['m_GameObject']['fileID']
    game_objects={i:d for _,i,kind,d in objects if kind=='GameObject'}
    expected_roots={d['m_GameObject']['fileID'] for _,_,kind,d in objects if kind=='LODGroup'}
    stage_roots=[r['fileID'] for r in stage['visualRoots']]
    assert len(stage_roots)==len(expected_roots) and set(stage_roots)==expected_roots
    assert game_objects[stage_id]['m_IsActive']==1
    assert all(game_objects[i]['m_IsActive']==0 for i in stage_roots)
    return {stage_id}


def check_midday_sky():
    sky_folder = ROOT / 'Assets/TerrainDemoScene_URP/Prefabs/Skybox'
    material = documents(sky_folder / 'Materials/Sky.mat')[0][3]
    importer = yaml.safe_load((sky_folder / 'Textures/AarisMidday.jpg.meta').read_text())
    shader = material['m_Shader']
    shader_meta = yaml.safe_load((ROOT / (DAYLIGHT_SHADER + '.meta')).read_text())
    assert shader['fileID'] == 4800000 and shader['guid'] == shader_meta['guid']
    texture = next(item['_MainTex']['m_Texture'] for item in material['m_SavedProperties']['m_TexEnvs'] if '_MainTex' in item)
    assert texture['fileID'] == 2800000 and texture['guid'] == importer['guid']
    with (sky_folder / 'Textures/AarisMidday.jpg').open('rb') as source:
        assert source.read(3) == b'\xff\xd8\xff'
    settings = importer['TextureImporter']
    assert settings['textureShape'] == 1
    assert settings['mipmaps']['enableMipMap'] == 1 and settings['isReadable'] == 0
    assert settings['textureSettings']['wrapU'] == 1 and settings['textureSettings']['wrapV'] == 1
    android = next(p for p in settings['platformSettings'] if p['buildTarget'] == 'Android')
    assert android['overridden'] == 1 and android['textureFormat'] == 50 and android['maxTextureSize'] == 2048
    return material


def check(require_native=False):
    objects=documents(ROOT/'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity');byid={i:(c,n,d) for c,i,n,d in objects}
    assert len(byid)==len(objects),'Duplicate saved object ID'
    for c,i,n,d in objects:
        for r in refs(d):
            if r['fileID'] and not r.get('guid'):assert r['fileID'] in byid,(n,i,'Missing local reference',r)
    players=[(i,d) for c,i,n,d in objects if n=='GameObject' and d['m_Name']=='AarisPlayer'];assert len(players)==1
    player_go,player=players[0];components=[byid[r['component']['fileID']] for r in player['m_Component']]
    tags=documents(ROOT/'ProjectSettings/TagManager.asset')[0][3]
    assert tags['layers'][8]=='Player'
    assert all(d['m_Layer']==8 for c,i,n,d in objects if n=='GameObject' and (d['m_Name']=='AarisPlayer' or d['m_Name'].startswith('AarisPlayer_')))
    prefab=documents(ROOT/'Assets/AarisWorld/Player/AarisPlayer.prefab')
    assert all(d['m_Layer']==8 for c,i,n,d in prefab if n=='GameObject')
    controller=next(d for c,n,d in components if c==143);assert controller['m_Height']==1.78 and controller['m_Radius']>.2
    script=ROOT/'Assets/AarisWorld/Scripts/AarisThirdPersonPlayer.cs';script_guid=yaml.safe_load(Path(str(script)+'.meta').read_text())['guid']
    logic=next(d for c,n,d in components if c==114);assert logic['m_Script']['guid']==script_guid
    camera_id=logic['followCamera']['fileID'];assert byid[camera_id][0]==20
    assert sum(c==20 for c,i,n,d in objects)==sum(c==81 for c,i,n,d in objects)==1
    camera_go=byid[camera_id][2]['m_GameObject']['fileID']
    camera_behaviours = {i: d.get('m_Script') for c, i, _, d in objects
                         if c == 114 and d.get('m_GameObject', {}).get('fileID') == camera_go}
    assert list(camera_behaviours.values()) in ([], [URP_CAMERA_DATA_SCRIPT]), \
        f'Expected only optional URP camera data on the player-bound camera, found {camera_behaviours}'
    if camera_behaviours:
        dependencies = json.loads((ROOT/'Packages/manifest.json').read_text())['dependencies']
        assert 'com.unity.render-pipelines.universal' in dependencies, 'URP camera data requires URP'
    assert 3<logic['followDistance']<6 and 3<logic['walkSpeed']<logic['runSpeed']<8
    for limb in ['leftArm','rightArm','leftLeg','rightLeg']:assert byid[logic[limb]['fileID']][0]==4
    assert all(d['m_StaticEditorFlags']==0 for c,i,n,d in objects if n=='GameObject' and d['m_Name'].startswith('AarisPlayer'))
    transforms={i:d for c,i,n,d in objects if n=='Transform'}
    for i,t in transforms.items():
        for child in t['m_Children']:assert transforms[child['fileID']]['m_Father']['fileID']==i,'Transform parent/child mismatch'
    scene_roots=next(d['m_Roots'] for c,i,n,d in objects if n=='SceneRoots')
    assert {r['fileID'] for r in scene_roots}=={i for i,t in transforms.items() if t['m_Father']['fileID']==0}
    assert sum(c==218 for c,i,n,d in objects)==4
    assert sum(c==1 and bool(re.fullmatch('VehicleSpawnPoint_[0-9]+',d['m_Name'])) for c,i,n,d in objects)==45
    layout=json.loads((ROOT/'Docs/MAP_LAYOUT.json').read_text())
    building_names={b['name'] for b in layout['buildings']}
    names={i:d['m_Name'] for c,i,n,d in objects if n=='GameObject'}
    lods=[('Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity',
           names[d['m_GameObject']['fileID']],d)
          for c,i,n,d in objects if n=='LODGroup' and names[d['m_GameObject']['fileID']] in building_names]
    # All authored LOD building visuals now span native built additive
    # scenes. The persistent bootstrap must keep every physical collider and
    # a faithful far-LOD silhouette; counting only bootstrap LODGroups would
    # incorrectly declare 93 real buildings missing.
    detail_folder=ROOT/'Assets/AarisWorld/Scenes/Chunks'
    detail_path=detail_folder/'Aaris_ForestLookout_Detail.unity'
    district_cells=sorted(detail_folder.glob('Aaris_District_*_Detail.unity'))
    if district_cells:assert len(district_cells)==12,'Incomplete native 12-district manifest'
    scene_paths=([detail_path] if detail_path.exists() else [])+district_cells
    forest_lods=0
    all_detail_names=set()
    for cell_path in scene_paths:
        detail=documents(cell_path)
        cell_ids={i for c,i,n,d in detail}
        assert len(cell_ids)==len(detail),'Duplicate saved chunk object ID'
        for c,i,n,d in detail:
            for r in refs(d):
                if r['fileID'] and not r.get('guid'):
                    assert r['fileID'] in cell_ids,(cell_path,n,i,'Missing chunk local reference')
        detail_names={i:d['m_Name'] for c,i,n,d in detail if n=='GameObject'}
        stage_object_ids=visual_stage_ids(detail)
        names_here={name for i,name in detail_names.items() if i not in stage_object_ids}
        assert all_detail_names.isdisjoint(names_here),'Duplicate full detail across chunk scenes'
        all_detail_names.update(names_here)
        detail_lods=[d for c,i,n,d in detail
                     if n=='LODGroup' and
                     detail_names[d['m_GameObject']['fileID']] in building_names]
        assert sum(c==64 for c,i,n,d in detail)==0,\
            'Additive detail must not duplicate persistent physics'
        if cell_path==detail_path:
            assert len(detail_lods)==1
            assert detail_names[detail_lods[0]['m_GameObject']['fileID']]=='ForestLookout_watchtower_01'
            forest_lods=1
        lods+=[(cell_path.relative_to(ROOT).as_posix(),
                detail_names[d['m_GameObject']['fileID']],d) for d in detail_lods]
    if detail_path.exists():assert forest_lods==1
    build=documents(ROOT/'ProjectSettings/EditorBuildSettings.asset')[0][3]
    enabled=[item['path'] for item in build['m_Scenes'] if item['enabled']]
    assert enabled[:2]==['Assets/AarisWorld/Scenes/AarisMatchLoading.unity',
                         'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity']
    assert len(enabled)==2+len(scene_paths)
    assert len(set(enabled))==len(enabled)
    assert set(enabled[2:])=={p.relative_to(ROOT).as_posix() for p in scene_paths}
    assert len(lods)==59 and all(len(d['m_LODs'])==3 for _,_,d in lods)
    # AarisBattleRoyaleHouseBaker saves a residential three-level profile for
    # the homes identified by its durable receipt. Other original buildings
    # retain the map-builder profile; neither profile is interchangeable.
    authoring_path=ROOT/'Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json'
    authored_houses=set()
    if authoring_path.exists():
        authored_houses={(h['scene'],h['name'])
                         for h in json.loads(authoring_path.read_text())['houses']}
    for scene,name,d in lods:
        residential=(scene,name) in authored_houses
        if scene.startswith('Assets/AarisWorld/Scenes/Chunks/'):
            # Keep the two original switch points at the centers of
            # reversible 10% bands. Only the persistent proxy can replace
            # the last level of a loaded district building.
            assert d['m_FadeMode']==1 and d['m_AnimateCrossFading']==0,(scene,name,'Distance fade required')
            expected=[.1045,.04275,0] if residential else [.209,.0665,0]
            widths=[.01228364,.07287449,0] if residential else [.0278129,.04912281,0]
            actual_widths=[level['fadeTransitionWidth'] for level in d['m_LODs']]
            assert actual_widths==widths,(scene,name,'Building LOD band changed',actual_widths,widths)
        else:
            expected=[.11,.045,.008] if residential else [.22,.07,.0025]
        actual=[level['screenRelativeHeight'] for level in d['m_LODs']]
        assert actual==expected,(scene,name,'Building LOD profile changed',actual,expected)
    check_midday_sky()
    sun=next(d for c,i,n,d in objects if n=='Light');assert sun['m_Enabled'] and 1<=sun['m_Intensity']<=1.5
    settings=documents(ROOT/'ProjectSettings/ProjectSettings.asset')[0][3]
    assert settings['activeInputHandler']==0 and settings['AndroidTargetArchitectures']==2 and settings['scriptingBackend']['Android']==1
    for target in ['Android','Standalone','WebGL']:assert 'URP_COMPATIBILITY_MODE' in settings['scriptingDefineSymbols'][target].split(';')
    quality=documents(ROOT/'ProjectSettings/QualitySettings.asset')[0][3]['m_QualitySettings'][0]
    assert quality['globalTextureMipmapLimit']==0 and quality['streamingMipmapsActive']==1 and quality['lodBias']==1
    for name in ['Asphalt','Concrete','Sand','RoadMark']:
        assert 'TextureImporter'in yaml.safe_load((ROOT/f'Assets/AarisWorld/Surfaces/{name}.png.meta').read_text())
    layout=json.loads((ROOT/'Docs/MAP_LAYOUT.json').read_text())
    plan=json.loads((ROOT/'Docs/FOREST_PLANTING_PLAN.json').read_text())['placements'];assert len(plan)==1100
    assert {p['tile'] for p in plan}=={'1_1','1_2','2_1','2_2'}
    pts=np.array([p['position_xz_m'] for p in plan]);segments=np.array([[p[::2],q[::2]] for r in layout['roads'] for p,q in zip(r['points'],r['points'][1:])])
    for chunk in np.array_split(pts,12):assert segment_distance(chunk,segments).min()>16.99
    for s in layout['districts']:
        assert not np.any((np.abs(pts[:,0]-s['x'])<s['width']/2+17.99)&(np.abs(pts[:,1]-s['z'])<s['depth']/2+17.99)),s['name']
    parser=Parser(Language(tree_sitter_c_sharp.language()));syntax=[]
    for path in (ROOT/'Assets/AarisWorld').rglob('*.cs'):
        assert not parser.parse(path.read_bytes()).root_node.has_error,'C# syntax error '+str(path)
        syntax.append(path.relative_to(ROOT).as_posix())
    for path in [ROOT/'Tools/MapBuild/ground_review.py',ROOT/'Tools/MapBuild/ground_native.py']:ast.parse(path.read_text())
    report=json.loads((ROOT/'Docs/GROUND_REVIEW_REPORT.json').read_text())
    if require_native:assert report['native_assets_materialized'],'Native assets are still pending'
    surface_report=ROOT/'Docs/ROAD_SURFACE_REPORT.json'
    if surface_report.exists():
        roads=json.loads(surface_report.read_text())
        assert roads['road_meshes_unchanged'] and roads['paint_meshes_saved']==len(layout['roads'])
        for r in roads['roads']:
            assert .0198<r['saved_min_gap_m']<=r['saved_max_gap_m']<.0202
    map_report=json.loads((ROOT/'Docs/MAP_BUILD_REPORT.json').read_text())
    for path,expected in map_report['terrain_files'].items():
        if not (ROOT/path).exists():assert not require_native,'Terrain file missing';continue
        raw=(ROOT/path).read_bytes()
        if raw.startswith(b'version https://git-lfs'):assert ('oid sha256:'+expected['sha256']).encode() in raw
        else:assert hashlib.sha256(raw).hexdigest()==expected['sha256']
    if (ROOT/'TRANSFER-MANIFEST.json').exists():
        guids={yaml.safe_load(p.read_text())['guid'] for p in (ROOT/'Assets').rglob('*.meta')}
        for c,i,n,d in objects:
            for r in refs(d):
                # The validated camera script is resolved by Unity from Packages.
                if i in camera_behaviours and r is camera_behaviours[i]:
                    continue
                g=r.get('guid')
                if g and not g.startswith('0000000000000000'):assert g in guids,(n,'Unresolved asset GUID',g)
    if report['native_assets_materialized']:
        index=json.loads((ROOT/'Docs/TERRAIN_INDEX.json').read_text())
        total=sum(t['terrain_instances'].get('tree',0) for t in index['tiles'])
        assert total==report['total_tree_count']==856+report['accepted_new_trees']
        assert report['accepted_new_trees']>=900
        for name,counts in report['building_lod_triangles'].items():
            assert counts['lod2_triangles']<=counts['lod0_triangles']
            for level in [1,2]:assert (ROOT/f'Assets/AarisWorld/Models/{name}/Geometry_LOD{level}.asset.meta').exists()
    result={'status':'passed','saved_ground_player_bound':True,'free_flight_camera_removed':True,'terrain_count':4,
        'vehicle_marker_count':45,'building_lod_levels':3,'planned_new_trees':1100,
        'native_assets_materialized':report['native_assets_materialized'],'csharp_syntax_checked':syntax,
        'unity_editor_compilation_tested':False,'unity_runtime_input_tested':False,'android_device_tested':False}
    (ROOT/'Docs/EXPLORER_SETUP_REPORT.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result))
    return result

if __name__=='__main__':check('--native'in sys.argv)
