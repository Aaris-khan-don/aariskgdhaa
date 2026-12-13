"""Regression checks for the actual saved-map structural validator.

Run from any directory with:
    python3 -B Tools/Validation/test_map_mesh_buffers.py

All generated mesh, scene and report fixtures live in /tmp. These tests use
small synthetic payloads for eight observed Unity byte layouts; they do not
certify the complete hydrated project or Unity native import/rendering.
"""
import ast
import contextlib
import copy
import io
import json
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
import unittest

import numpy as np
import yaml

ROOT = Path(__file__).resolve().parents[2]
MAP_BUILD = ROOT / 'Tools' / 'MapBuild'
sys.path.insert(0, str(MAP_BUILD))
from mesh_buffers import MeshStructureError, read_mesh, validate_mesh


# Byte layouts from the Unity 6000.3 saved-map inventory. Descriptors record
# offsets/formats/dimensions only, without claiming original semantic slot IDs.
# Keep fixtures small: source assets and the inventory are not test dependencies.
# (label, Mesh version, index format, stride, active (offset, format, dimension))
OBSERVED_LAYOUTS = (
    ('homes', 12, 0, 64, ((0,0,3),(12,0,3),(24,0,4),(40,0,4),(56,0,2))),
    ('open_homes', 12, 1, 48, ((0,0,3),(12,0,3),(24,0,4),(40,0,2))),
    ('trees', 12, 0, 108, ((0,0,3),(12,0,3),(24,0,4),(40,2,4),
                          (44,0,4),(60,0,4),(76,0,4),(92,0,4))),
    ('legacy_geometry', 10, 1, 48, ((0,0,3),(12,0,3),(24,0,4),(40,0,2))),
    ('surface', 12, 1, 68, ((0,0,3),(12,0,3),(24,0,4),(40,2,4),(44,0,2),(52,0,4))),
    ('district_hlod', 12, 1, 64, ((0,0,3),(12,0,3),(24,0,4),(40,0,4),(56,0,2))),
    ('road_mark', 12, 1, 32, ((0,0,3),(12,0,3),(24,0,2))),
    ('road', 12, 1, 52, ((0,0,3),(12,0,3),(24,2,4),(28,0,2),(36,0,4))),
)
BOUNDS = {'m_Center': {'x': 0.0, 'y': 0.0, 'z': 0.0},
          'm_Extent': {'x': 10.0, 'y': 10.0, 'z': 10.0}}
STANDARD = [(0, 0, 3), (1, 0, 3), (2, 0, 4), (4, 0, 2)]
PINE = [(0, 0, 3), (1, 0, 3), (2, 0, 4), (3, 2, 4),
        (4, 0, 4), (5, 0, 4), (6, 0, 4), (7, 0, 4)]
WIDTH = {0: 4, 1: 2, 2: 1, 3: 1, 4: 2, 5: 2,
         6: 1, 7: 1, 8: 2, 9: 2, 10: 4, 11: 4}


def encoded_mesh(layout=STANDARD, vertices=4, index_format=1, indices=(0, 1, 2, 1, 2, 3), base=0):
    channels = [dict(stream=0, offset=0, format=0, dimension=0) for _ in range(14)]
    vertex = bytearray()
    for attribute, fmt, dimension in layout:
        channels[attribute] = dict(stream=0, offset=len(vertex), format=fmt, dimension=dimension)
        if fmt == 0:
            vertex.extend(struct.pack('<' + 'f' * dimension, *([1.0] * dimension)))
        elif fmt == 1:
            vertex.extend(struct.pack('<' + 'e' * dimension, *([1.0] * dimension)))
        else:
            vertex.extend(b'\xff' * (WIDTH[fmt] * dimension))
    raw = bytes(vertex) * vertices
    index = struct.pack('<' + ('H' if index_format == 0 else 'I') * len(indices), *indices)
    final = [value + base for value in indices]
    sub = dict(serializedVersion=2, firstByte=0, indexCount=len(indices), topology=0,
               baseVertex=base, firstVertex=min(final), vertexCount=max(final) - min(final) + 1,
               localAABB=copy.deepcopy(BOUNDS))
    return dict(serializedVersion=10, m_MeshCompression=0,
                m_StreamData=dict(serializedVersion=2, offset=0, size=0, path=None),
                m_CompressedMesh=dict(m_Vertices=dict(m_NumItems=0, m_Data=None), m_UVInfo=0),
                m_VertexData=dict(serializedVersion=3, m_VertexCount=vertices, m_Channels=channels,
                                  m_DataSize=len(raw), _typelessdata=raw.hex()),
                m_IndexFormat=index_format, m_IndexBuffer=index.hex(), m_SubMeshes=[sub],
                m_LocalAABB=copy.deepcopy(BOUNDS))


def yaml_mesh(mesh):
    return '%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!43 &4300000\n' + yaml.safe_dump({'Mesh': mesh}, sort_keys=False)


def structural_function(source):
    """Execute the actual structural functions, avoiding terrain-builder imports."""
    module = ast.parse(source.read_text())
    functions = [node for node in module.body if isinstance(node, ast.FunctionDef) and node.name != 'validate']
    namespace = dict(Path=Path, json=json, re=re, np=np, yaml=yaml,
                     read_mesh=read_mesh, validate_mesh=validate_mesh)
    exec(compile(ast.Module(body=functions, type_ignores=[]), str(source), 'exec'), namespace)
    return namespace['structural']


@contextlib.contextmanager
def working_directory(path):
    original = Path.cwd()
    os.chdir(path)
    try:
        yield
    finally:
        os.chdir(original)


class BufferTests(unittest.TestCase):
    def setUp(self):
        self.mesh = encoded_mesh()

    def reject(self, mesh=None, text=None):
        with self.assertRaisesRegex(MeshStructureError, text or '.'):
            validate_mesh(self.mesh if mesh is None else mesh)

    def test_original48byte_uint32_layout(self):
        result = validate_mesh(self.mesh)
        self.assertEqual((result['vertices'], result['triangles'], result['stream_strides']), (4, 2, [48]))

    def test_eight_observed_byte_layouts(self):
        self.assertEqual(len(OBSERVED_LAYOUTS), 8)
        for label, version, index_format, stride, descriptors in OBSERVED_LAYOUTS:
            with self.subTest(layout=label):
                layout = [(i, fmt, dim) for i, (_, fmt, dim) in enumerate(descriptors)]
                mesh = encoded_mesh(layout, index_format=index_format)
                mesh['serializedVersion'] = version
                # Independently declared offsets catch accidental fixture drift.
                self.assertEqual(tuple(channel['offset'] for channel in
                                       mesh['m_VertexData']['m_Channels'] if channel['dimension']),
                                 tuple(offset for offset, _, _ in descriptors))
                result = validate_mesh(mesh)
                self.assertEqual(result['mesh_version'], version)
                self.assertEqual(result['index_format'], index_format)
                self.assertEqual(result['stream_strides'], [stride])
                self.assertEqual(result['vertex_bytes'], 4 * stride)
                self.assertEqual(result['triangles'], 2)

    def test_actual_pine_layout_counts_with_synthetic_payload(self):
        first = [i % 158 for i in range(789)]
        second = [158 + i % 2145 for i in range(6768)]
        mesh = encoded_mesh(PINE, 2303, 0, first + second)
        mesh['serializedVersion'] = 12
        mesh['m_SubMeshes'] = [dict(serializedVersion=2, firstByte=0, indexCount=789, topology=0,
                                   baseVertex=0, firstVertex=0, vertexCount=158, localAABB=copy.deepcopy(BOUNDS)),
                              dict(serializedVersion=2, firstByte=1578, indexCount=6768, topology=0,
                                   baseVertex=0, firstVertex=158, vertexCount=2145, localAABB=copy.deepcopy(BOUNDS))]
        result = validate_mesh(mesh)
        self.assertEqual((result['vertex_bytes'], result['index_bytes'], result['triangles']), (248724, 15114, 2519))
        self.assertEqual(result['stream_strides'], [108])

    def test_uint16_indices_are_not_read_as_uint32(self):
        result = validate_mesh(encoded_mesh(index_format=0))
        self.assertEqual((result['index_bytes'], result['triangles']), (12, 2))

    def test_32bit_indices_retain_values_above65535(self):
        mesh = encoded_mesh(vertices=70000, indices=(0, 65536, 69999))
        self.assertEqual(validate_mesh(mesh)['triangles'], 1)

    def test_all12_component_formats_use_their_real_width(self):
        for fmt, width in WIDTH.items():
            with self.subTest(fmt=fmt):
                dimension = 4 // width
                result = validate_mesh(encoded_mesh([(0, 0, 3), (3, fmt, dimension)]))
                self.assertEqual(result['stream_strides'], [16])

    def test_packed_color_bits_that_form_nan_are_valid_integers(self):
        mesh = encoded_mesh([(0, 0, 3), (1, 0, 3), (2, 0, 4), (3, 2, 4), (4, 1, 2)])
        self.assertFalse(np.isfinite(np.frombuffer(bytes.fromhex(mesh['m_VertexData']['_typelessdata']), '<f4')).all())
        self.assertEqual(validate_mesh(mesh)['stream_strides'], [48])

    def test_nonfinite_float32_in_every_active_channel_is_rejected(self):
        for attribute in (0, 1, 2, 4):
            for bad in (float('nan'), float('inf'), -float('inf')):
                with self.subTest(attribute=attribute, bad=bad):
                    mesh = encoded_mesh()
                    raw = bytearray.fromhex(mesh['m_VertexData']['_typelessdata'])
                    offset = mesh['m_VertexData']['m_Channels'][attribute]['offset'] + 3 * 48
                    struct.pack_into('<f', raw, offset, bad)
                    mesh['m_VertexData']['_typelessdata'] = raw.hex()
                    self.reject(mesh, 'nonfinite floating')

    def test_nonfinite_float16_is_rejected(self):
        mesh = encoded_mesh([(0, 0, 3), (4, 1, 2)])
        raw = bytearray.fromhex(mesh['m_VertexData']['_typelessdata'])
        struct.pack_into('<e', raw, 12, float('nan'))
        mesh['m_VertexData']['_typelessdata'] = raw.hex()
        self.reject(mesh, 'nonfinite floating')

    def test_unknown_vertex_format_rejected(self):
        self.mesh['m_VertexData']['m_Channels'][0]['format'] = 12
        self.reject(text='channel format')

    def test_channel_dimensions_rejected(self):
        for dimension in (-1, 5, True, 3.0):
            with self.subTest(dimension=dimension):
                mesh = encoded_mesh()
                mesh['m_VertexData']['m_Channels'][0]['dimension'] = dimension
                self.reject(mesh, 'channel dimension')

    def test_missing_position_rejected(self):
        self.mesh['m_VertexData']['m_Channels'][0]['dimension'] = 0
        self.mesh['m_VertexData']['m_Channels'][1]['offset'] = 0
        self.reject()

    def test_attribute_size_not_multiple4_rejected(self):
        self.mesh['m_VertexData']['m_Channels'][1]['format'] = 1
        self.reject(text='multiple of 4')

    def test_channel_overlap_gap_and_invalid_order_rejected(self):
        for offset in (8, 16, 4, -1, True):
            with self.subTest(offset=offset):
                mesh = encoded_mesh()
                mesh['m_VertexData']['m_Channels'][1]['offset'] = offset
                self.reject(mesh)

    def test_unsupported_multistream_does_not_guess_alignment(self):
        self.mesh['m_VertexData']['m_Channels'][4].update(stream=1, offset=0)
        self.reject(text='unsupported serialized multi-stream')

    def test_invalid_stream_number_rejected(self):
        self.mesh['m_VertexData']['m_Channels'][0]['stream'] = 4
        self.reject(text='channel stream')

    def test_data_size_and_payload_truncation_are_both_rejected(self):
        mesh = encoded_mesh(); mesh['m_VertexData']['m_DataSize'] -= 4
        self.reject(mesh, 'byte size differs')
        mesh = encoded_mesh(); mesh['m_VertexData']['_typelessdata'] = mesh['m_VertexData']['_typelessdata'][:-2]
        self.reject(mesh, 'payload size differs')

    def test_zero_vertices_cannot_pass_vacuously(self):
        self.mesh['m_VertexData']['m_VertexCount'] = 0
        self.reject(text='vertex count')

    def test_unknown_serializations_rejected(self):
        mesh = encoded_mesh(); mesh['serializedVersion'] = 99
        self.reject(mesh, 'unsupported Mesh')
        mesh = encoded_mesh(); mesh['m_VertexData']['serializedVersion'] = 99
        self.reject(mesh, 'unsupported VertexData')
        mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['serializedVersion'] = 99
        self.reject(mesh, 'unsupported serialization')

    def test_compressed_and_external_payloads_do_not_get_skipped(self):
        mesh = encoded_mesh(); mesh['m_MeshCompression'] = 1
        self.reject(mesh, 'compressed Mesh')
        mesh = encoded_mesh(); mesh['m_CompressedMesh']['m_Vertices']['m_NumItems'] = 2
        self.reject(mesh, 'nonempty compressed')
        mesh = encoded_mesh(); mesh['m_StreamData'].update(size=12, path='mesh.resS')
        self.reject(mesh, 'external Mesh')

    def test_malformed_hex_rejected(self):
        for value in ('00g0', '000', 0, '00 00'):
            with self.subTest(value=value):
                mesh = encoded_mesh(); mesh['m_IndexBuffer'] = value
                self.reject(mesh)

    def test_unknown_index_format_and_empty_buffer_rejected(self):
        mesh = encoded_mesh(); mesh['m_IndexFormat'] = 2
        self.reject(mesh, 'index format')
        mesh = encoded_mesh(); mesh['m_IndexBuffer'] = ''
        self.reject(mesh, 'empty or misaligned')

    def test_index_width_alignment_rejected(self):
        self.mesh['m_IndexBuffer'] += '0000'
        self.reject(text='misaligned')

    def test_out_of_mesh_index_rejected_for_both_widths(self):
        for fmt in (0, 1):
            mesh = encoded_mesh(index_format=fmt, indices=(0, 1, 99))
            mesh['m_SubMeshes'][0].update(firstVertex=0, vertexCount=4)
            self.reject(mesh, 'out-of-range final')

    def test_base_vertex_is_applied_before_bounds_validation(self):
        mesh = encoded_mesh(vertices=8, indices=(0, 1, 2), base=5)
        self.assertEqual(validate_mesh(mesh)['triangles'], 1)
        mesh['m_SubMeshes'][0]['baseVertex'] = 6
        self.reject(mesh, 'out-of-range final')

    def test_negative_final_indices_do_not_uint_wrap(self):
        self.mesh['m_SubMeshes'][0]['baseVertex'] = -1
        self.reject(text='out-of-range final')

    def test_declared_submesh_vertex_range_contains_every_index(self):
        self.mesh['m_SubMeshes'][0]['vertexCount'] = 3
        self.reject(text='escape its declared vertex range')

    def test_submesh_vertex_range_must_fit_mesh(self):
        self.mesh['m_SubMeshes'][0]['firstVertex'] = 2
        self.reject(text='vertex range exceeds')

    def test_firstbyte_and_count_bounds(self):
        for first in (1, 2, 28):
            mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['firstByte'] = first
            self.reject(mesh, 'starts outside or between')
        mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['indexCount'] = 9
        self.reject(mesh, 'out-of-range index span')

    def test_triangle_topology_and_complete_triangles_required(self):
        mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['topology'] = 3
        self.reject(mesh, 'not triangle topology')
        mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['indexCount'] = 5
        self.reject(mesh, 'incomplete triangle')

    def test_duplicate_spans_cannot_cancel_missing_spans_in_sum(self):
        sub = self.mesh['m_SubMeshes'][0]
        sub['indexCount'] = 3
        self.mesh['m_SubMeshes'].append(copy.deepcopy(sub))
        self.assertEqual(sum(s['indexCount'] for s in self.mesh['m_SubMeshes']), 6)
        self.reject(text='overlap or leave a gap')

    def test_unused_index_tail_rejected(self):
        self.mesh['m_SubMeshes'][0]['indexCount'] = 3
        self.reject(text='complete index buffer')

    def test_nonfinite_or_negative_bounds_rejected(self):
        mesh = encoded_mesh(); mesh['m_LocalAABB']['m_Center']['x'] = float('nan')
        self.reject(mesh, 'nonfinite component')
        mesh = encoded_mesh(); mesh['m_SubMeshes'][0]['localAABB']['m_Extent']['z'] = -1
        self.reject(mesh, 'negative extent')


class FileAndSceneTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='aaris-map-mesh-fixture-', dir='/tmp')
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.asset = self.root / 'Assets/AarisWorld/Generated/fixture.asset'
        self.asset.parent.mkdir(parents=True)
        self.asset.write_text(yaml_mesh(encoded_mesh()))
        self.scene = self.root / 'Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity'
        self.scene.parent.mkdir(parents=True)
        self.scene.write_text('\n'.join('--- !u!1 &' + str(i+1) + '\nGameObject:\n  m_Name: Terrain_' + tag
                                        for i, tag in enumerate(('1_1','1_2','2_1','2_2'))) + '\n')
        (self.root / 'Docs').mkdir()
        (self.root / 'Docs/MAP_LAYOUT.json').write_text('{"vehicle_spawns": []}')
        self.structural = structural_function(MAP_BUILD / 'validate_map.py')

    def run_structural(self):
        with working_directory(self.root), contextlib.redirect_stdout(io.StringIO()):
            return self.structural(self.root / 'fresh-report.json')

    def test_full_structural_mode_keeps_report_and_scope(self):
        before = self.asset.read_bytes()
        result = self.run_structural()
        self.assertEqual((result['mesh_assets_checked'], result['unique_mesh_triangles']), (1, 2))
        self.assertTrue((self.root / 'fresh-report.json').is_file())
        self.assertEqual(self.asset.read_bytes(), before)
        self.assertFalse((self.root / 'Docs/MAP_STRUCTURE_REPORT.json').exists())

    def test_digit_only_hex_keeps_leading_zeros(self):
        mesh = encoded_mesh(); mesh['m_VertexData']['_typelessdata'] = '0' * (48 * 4 * 2)
        self.asset.write_text(yaml_mesh(mesh).replace("'" + mesh['m_VertexData']['_typelessdata'] + "'", mesh['m_VertexData']['_typelessdata']))
        self.assertEqual(validate_mesh(read_mesh(self.asset))['vertices'], 4)

    def test_duplicate_yaml_fields_rejected(self):
        self.asset.write_text(yaml_mesh(encoded_mesh()).replace('  m_MeshCompression: 0', '  m_MeshCompression: 1\n  m_MeshCompression: 0'))
        with self.assertRaisesRegex(MeshStructureError, 'Duplicate YAML key'):
            read_mesh(self.asset)

    def test_pointer_wrong_class_and_multiple_documents_rejected(self):
        for text in ('version https://git-lfs.github.com/spec/v1\n',
                     yaml_mesh(encoded_mesh()).replace('!u!43', '!u!114'),
                     yaml_mesh(encoded_mesh()) + '\n--- !u!43 &4300001\nMesh: {}\n'):
            self.asset.write_text(text)
            with self.assertRaises(MeshStructureError):
                read_mesh(self.asset)

    def test_leaf_symlink_is_rejected(self):
        target = self.asset.with_suffix('.target')
        self.asset.rename(target); self.asset.symlink_to(target)
        with self.assertRaisesRegex(MeshStructureError, 'not a regular'):
            read_mesh(self.asset)

    def test_structural_accepts_trees_with_108byte_vertex_layout(self):
        mesh = encoded_mesh(PINE)
        mesh['serializedVersion'] = 12
        self.asset.write_text(yaml_mesh(mesh))
        self.assertEqual(self.run_structural()['mesh_layouts_checked'][0]['stream_strides'], [108])

    def test_structural_accepts_uint16_indices(self):
        self.asset.write_text(yaml_mesh(encoded_mesh(index_format=0)))
        self.assertEqual(self.run_structural()['unique_mesh_triangles'], 2)

    def test_structural_accepts_packed_integer_color_bits(self):
        layout = [(0,0,3),(1,0,3),(2,0,4),(3,2,4),(4,1,2)]
        self.asset.write_text(yaml_mesh(encoded_mesh(layout)))
        self.assertEqual(self.run_structural()['unique_mesh_triangles'], 2)

    def test_structural_rejects_invalid_base_vertex(self):
        mesh = encoded_mesh()
        mesh['m_SubMeshes'][0]['baseVertex'] = 100
        self.asset.write_text(yaml_mesh(mesh))
        with self.assertRaisesRegex(MeshStructureError, 'out-of-range final'):
            self.run_structural()
        self.assertFalse((self.root / 'fresh-report.json').exists())

    def test_structural_rejects_duplicated_submesh_spans(self):
        mesh = encoded_mesh()
        mesh['m_SubMeshes'][0]['indexCount'] = 3
        mesh['m_SubMeshes'].append(copy.deepcopy(mesh['m_SubMeshes'][0]))
        self.asset.write_text(yaml_mesh(mesh))
        with self.assertRaisesRegex(MeshStructureError, 'overlap or leave a gap'):
            self.run_structural()
        self.assertFalse((self.root / 'fresh-report.json').exists())

    def test_scene_duplicate_object_ids_still_fail(self):
        self.scene.write_text(self.scene.read_text().replace('&2', '&1'))
        with self.assertRaises(AssertionError): self.run_structural()

    def test_scene_missing_local_reference_still_fails(self):
        self.scene.write_text(self.scene.read_text() + '  m_GameObject: {fileID: 999}\n')
        with self.assertRaises(AssertionError): self.run_structural()

    def test_scene_four_terrain_check_still_fails(self):
        self.scene.write_text(self.scene.read_text().replace('Terrain_2_2', 'ChangedTile'))
        with self.assertRaises(AssertionError): self.run_structural()

    def test_scene_spawn_count_check_still_fails(self):
        (self.root / 'Docs/MAP_LAYOUT.json').write_text('{"vehicle_spawns": [{}]}')
        with self.assertRaises(AssertionError): self.run_structural()

    def test_unresolved_asset_guid_still_fails_full_source_checkout(self):
        (self.root / 'TRANSFER-MANIFEST.json').write_text('{}')
        material = self.asset.with_suffix('.mat')
        material.write_text('Material:\n  m_Shader: {fileID: 4800000, guid: ' + '1' * 32 + ', type: 3}\n')
        with self.assertRaises(AssertionError): self.run_structural()

    def test_resolved_guid_passes_without_suppressing_other_checks(self):
        (self.root / 'TRANSFER-MANIFEST.json').write_text('{}')
        self.asset.with_suffix('.mat').write_text('Material:\n  m_Shader: {fileID: 4800000, guid: ' + '1' * 32 + ', type: 3}\n')
        self.asset.with_suffix('.shader.meta').write_text('fileFormatVersion: 2\nguid: ' + '1' * 32 + '\n')
        self.asset.with_suffix('.shader').write_text('Shader "Fixture" {}\n')
        self.assertEqual(self.run_structural()['unresolved_asset_guids'], [])

    def reference(self, guid='1' * 32):
        self.asset.with_suffix('.mat').write_text('Material:\n  m_Shader: {fileID: 4800000, guid: ' + guid + ', type: 3}\n')

    def package(self, version='17.3.0', suffix='5495a1eecd3c', guid='1' * 32, location='Editor/Fixture.cs'):
        name = 'com.unity.render-pipelines.universal'
        packages = self.root/'Packages'; packages.mkdir(exist_ok=True)
        (packages/'manifest.json').write_text(json.dumps({'dependencies': {name: '17.3.0'}}))
        (packages/'packages-lock.json').write_text(json.dumps({'dependencies': {
            name: {'version': '17.3.0', 'depth': 0, 'source': 'builtin', 'dependencies': {}}}}))
        folder = self.root/'Library/PackageCache'/(name + '@' + suffix)
        folder.mkdir(parents=True, exist_ok=True)
        (folder/'package.json').write_text(json.dumps({'name': name, 'version': version}))
        target = folder/location; target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text('// controlled package asset\n')
        target.with_name(target.name + '.meta').write_text('fileFormatVersion: 2\nguid: ' + guid + '\n')
        return folder, target

    def test_package_hash_suffix_resolves_actual_name_and_version(self):
        self.reference(); folder, target = self.package()
        result = self.run_structural()
        self.assertEqual(result['resolved_packages'], [{'name': 'com.unity.render-pipelines.universal',
            'version': '17.3.0', 'path': str(folder.relative_to(self.root))}])
        self.assertEqual(result['resolved_asset_guids']['1' * 32]['asset'], str(target.relative_to(self.root)))

    def test_package_stale_version_cannot_satisfy_guid(self):
        self.reference(); self.package(version='16.0.0')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_only_locked_version_contributes_metadata(self):
        self.reference(); self.package(suffix='current')
        self.package(version='16.0.0', suffix='stale')
        self.assertEqual(self.run_structural()['unresolved_asset_guids'], [])

    def test_unlocked_package_cannot_satisfy_guid(self):
        self.reference(); folder, _ = self.package()
        (self.root/'Packages/packages-lock.json').write_text('{"dependencies": {}}')
        (self.root/'Packages/manifest.json').write_text('{"dependencies": {}}')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_two_matching_package_copies_are_ambiguous(self):
        self.reference(); self.package(suffix='copy1'); self.package(suffix='copy2')
        with self.assertRaisesRegex(AssertionError, 'Ambiguous locked package'): self.run_structural()

    def test_package_name_must_match_cache_directory(self):
        self.reference(); folder, _ = self.package()
        (folder/'package.json').write_text('{"name":"com.other.package","version":"17.3.0"}')
        with self.assertRaisesRegex(AssertionError, 'directory/identity mismatch'): self.run_structural()

    def test_package_lock_must_agree_with_direct_manifest(self):
        self.reference(); self.package()
        (self.root/'Packages/manifest.json').write_text('{"dependencies":{"com.unity.render-pipelines.universal":"16.0.0"}}')
        with self.assertRaisesRegex(AssertionError, 'differs from resolved lock'): self.run_structural()

    def test_package_metadata_cannot_omit_lock(self):
        self.reference(); self.package(); (self.root/'Packages/packages-lock.json').unlink()
        with self.assertRaisesRegex(AssertionError, 'Missing or oversized'): self.run_structural()

    def test_duplicate_package_json_key_rejected(self):
        self.reference(); folder, _ = self.package()
        (folder/'package.json').write_text('{"name":"com.other","name":"com.unity.render-pipelines.universal","version":"17.3.0"}')
        with self.assertRaisesRegex(AssertionError, 'Duplicate package JSON key'): self.run_structural()

    def test_unsupported_package_source_fails_explicitly(self):
        self.reference(); self.package()
        path = self.root/'Packages/packages-lock.json'
        path.write_text(path.read_text().replace('"builtin"', '"git"'))
        with self.assertRaisesRegex(AssertionError, 'Unsupported or invalid'): self.run_structural()

    def test_embedded_override_cannot_use_stale_cached_copy(self):
        self.reference(); self.package()
        folder=self.root/'Packages/com.unity.render-pipelines.universal'; folder.mkdir()
        (folder/'package.json').write_text('{"name":"com.unity.render-pipelines.universal","version":"17.3.0"}')
        with self.assertRaisesRegex(AssertionError, 'Embedded package resolution'): self.run_structural()

    def test_nonimported_package_sample_guid_remains_missing(self):
        self.reference(); self.package(location='Samples~/Fixture.cs')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_hidden_package_guid_remains_missing(self):
        self.reference(); self.package(location='.hidden/Fixture.cs')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_package_asset_must_exist_alongside_meta(self):
        self.reference(); _, target=self.package(); target.unlink()
        with self.assertRaisesRegex(AssertionError, 'no regular asset'): self.run_structural()

    def test_project_meta_alone_no_longer_satisfies_guid(self):
        self.reference(); self.asset.with_suffix('.shader.meta').write_text('guid: ' + '1' * 32 + '\n')
        with self.assertRaisesRegex(AssertionError, 'no regular asset'): self.run_structural()

    def test_referenced_package_lfs_pointer_rejected(self):
        self.reference(); _, target=self.package()
        target.write_text('version https://git-lfs.github.com/spec/v1\noid sha256:'+'a'*64+'\nsize 12\n')
        with self.assertRaisesRegex(AssertionError, 'unhydrated LFS pointer'): self.run_structural()

    def test_package_target_symlink_rejected(self):
        self.reference(); _, target=self.package(); original=target.with_suffix('.original')
        target.rename(original); target.symlink_to(original)
        with self.assertRaisesRegex(AssertionError, 'no regular asset'): self.run_structural()

    def test_package_meta_symlink_rejected(self):
        self.reference(); _, target=self.package(); meta=target.with_name(target.name+'.meta')
        original=meta.with_suffix('.original'); meta.rename(original); meta.symlink_to(original)
        with self.assertRaisesRegex(AssertionError, 'Symlink GUID input'): self.run_structural()

    def test_duplicate_referenced_guid_across_assets_and_package_rejected(self):
        self.reference(); self.package()
        self.asset.with_suffix('.shader').write_text('Shader "Fixture" {}')
        self.asset.with_suffix('.shader.meta').write_text('guid: ' + '1' * 32 + '\n')
        with self.assertRaisesRegex(AssertionError, 'Duplicate referenced asset GUID'): self.run_structural()

    def test_old_package_guid_exemption_is_removed(self):
        self.reference('933532a4fcc9baf4fa0491de14d08ed7')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_guid_gate_does_not_depend_on_transfer_manifest(self):
        self.reference()
        self.assertFalse((self.root/'TRANSFER-MANIFEST.json').exists())
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_actual_orphan_hdrp_script_is_not_whitelisted(self):
        self.reference('aa486462e6be1764e89c788ba30e61f7')
        self.package(guid='d0353a89b1f911e48b9e16bdc9f2e058')
        with self.assertRaisesRegex(AssertionError, 'Unresolved asset GUIDs'): self.run_structural()

    def test_malformed_reference_cannot_match_only_a_valid_prefix(self):
        self.package()
        for guid in ('1' * 33, '1' * 31, '1' * 32 + 'invalid'):
            with self.subTest(guid=guid):
                self.reference(guid)
                with self.assertRaisesRegex(AssertionError, 'Malformed serialized asset GUID'): self.run_structural()

    def test_unity_builtin_resource_guids_remain_valid(self):
        for guid in ('0000000000000000e000000000000000', '0000000000000000f000000000000000'):
            self.reference(guid); self.assertEqual(self.run_structural()['unresolved_asset_guids'], [])



if __name__ == '__main__':
    unittest.main(verbosity=2)
