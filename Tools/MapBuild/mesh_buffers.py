"""Read-only structural checks for the map's inline Unity Mesh YAML buffers.

Unity 6000.3's VertexAttributeDescriptor/VertexAttributeFormat and
SubMeshDescriptor APIs define attribute sizes/order and final index semantics:
https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Rendering.VertexAttributeDescriptor.html
https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Rendering.SubMeshDescriptor.html
Numeric enums: Unity-Technologies/UnityCsReference, branch 6000.3,
Runtime/Export/Graphics/GraphicsEnums.cs. This is not a Unity importer.
"""

from pathlib import Path
import re

import numpy as np
import yaml


# (component bytes, floating-point numpy dtype); integer/normalized formats
# cannot contain IEEE NaN/Infinity and must never be reinterpreted as floats.
FORMATS = {
    0: (4, '<f4'), 1: (2, '<f2'), 2: (1, None), 3: (1, None),
    4: (2, None), 5: (2, None), 6: (1, None), 7: (1, None),
    8: (2, None), 9: (2, None), 10: (4, None), 11: (4, None),
}
MAX_ASSET_BYTES = 256 * 1024 * 1024
MAX_BUFFER_BYTES = 128 * 1024 * 1024


class MeshStructureError(AssertionError):
    pass


def require(condition, path, message):
    if not condition:
        raise MeshStructureError(str(path) + ': ' + message)


def integer(value, path, name, minimum=0, maximum=2**31 - 1):
    require(type(value) is int and minimum <= value <= maximum, path,
            name + ' must be an integer in [' + str(minimum) + ', ' + str(maximum) + ']')
    return value


def hex_buffer(value, path, name):
    require(isinstance(value, str) and len(value) <= MAX_BUFFER_BYTES * 2,
            path, name + ' must be a bounded hex string')
    require(re.fullmatch(r'(?:[0-9a-fA-F]{2})*', value) is not None,
            path, name + ' contains invalid or incomplete hex bytes')
    return bytes.fromhex(value)


class MeshLoader(yaml.CSafeLoader):
    """Reject duplicate keys instead of silently accepting the final value."""


def unique_mapping(loader, node, deep=False):
    result = {}
    for key_node, value_node in node.value:
        key = loader.construct_object(key_node, deep=deep)
        if key in result:
            raise MeshStructureError('Duplicate YAML key: ' + str(key))
        result[key] = loader.construct_object(value_node, deep=deep)
    return result


MeshLoader.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, unique_mapping)


def read_mesh(path):
    path = Path(path)
    require(path.is_file() and not path.is_symlink(), path, 'not a regular mesh asset')
    require(0 < path.stat().st_size <= MAX_ASSET_BYTES, path, 'asset exceeds bounded YAML size')
    text = path.read_text(encoding='utf-8')
    require(not text.startswith('version https://git-lfs.github.com/spec/'), path,
            'unhydrated Git LFS pointer')
    headers = list(re.finditer(r'(?m)^--- !u!(\d+) &(-?\d+)\s*$', text))
    require(len(headers) == 1 and headers[0][1] == '43', path,
            'expected exactly one Unity class43 Mesh YAML document')
    body = text[headers[0].end():]
    # YAML may otherwise parse digit-only hex as numbers and discard zeros.
    # Empty buffers also become explicit strings and are rejected where needed.
    body = re.sub(r'(?m)^(\s*(?:_typelessdata|m_IndexBuffer):)[ \t]*([0-9a-fA-F]*)[ \t]*$',
                  lambda match: match[1] + ' "' + match[2] + '"', body)
    document = yaml.load(body, Loader=MeshLoader)
    require(isinstance(document, dict) and set(document) == {'Mesh'}
            and isinstance(document['Mesh'], dict), path, 'invalid Mesh YAML root')
    return document['Mesh']


def finite_bounds(value, path, name):
    require(isinstance(value, dict), path, name + ' is missing')
    for field in ('m_Center', 'm_Extent'):
        vector = value.get(field)
        require(isinstance(vector, dict) and set(vector) == {'x', 'y', 'z'},
                path, name + '.' + field + ' is not a vector')
        for component in vector.values():
            require(type(component) in (int, float) and np.isfinite(component),
                    path, name + ' contains a nonfinite component')
            if field == 'm_Extent':
                require(component >= 0, path, name + ' has a negative extent')


def validate_mesh(mesh, path='<mesh>'):
    """Validate every declared vertex attribute and referenced triangle index.

    The observed 1,492-mesh saved-map contract is inline, uncompressed Mesh versions 10/12,
    VertexData version 3, one tightly packed stream. Other encodings fail explicitly;
    this code does not guess serialized multi-stream alignment or decompress.
    """
    require(type(mesh.get('serializedVersion')) is int
            and mesh['serializedVersion'] in (10, 12), path, 'unsupported Mesh serializedVersion')
    require(type(mesh.get('m_MeshCompression')) is int and mesh['m_MeshCompression'] == 0,
            path, 'compressed Mesh requires native validation')
    external = mesh.get('m_StreamData')
    require(isinstance(external, dict) and type(external.get('size')) is int
            and external['size'] == 0 and type(external.get('offset')) is int
            and external['offset'] == 0 and external.get('path') in (None, ''),
            path, 'external Mesh stream data is unsupported')
    compressed = mesh.get('m_CompressedMesh')
    require(isinstance(compressed, dict), path, 'compressed-mesh metadata is missing')
    for name, packed in compressed.items():
        if isinstance(packed, dict):
            require(type(packed.get('m_NumItems')) is int and packed['m_NumItems'] == 0
                    and packed.get('m_Data') in (None, '', []),
                    path, 'nonempty compressed vector ' + name + ' is unsupported')

    vd = mesh.get('m_VertexData')
    require(isinstance(vd, dict) and vd.get('serializedVersion') == 3,
            path, 'unsupported VertexData serializedVersion')
    vertices = integer(vd.get('m_VertexCount'), path, 'vertex count', 1)
    size = integer(vd.get('m_DataSize'), path, 'vertex data size', 1, MAX_BUFFER_BYTES)
    channels = vd.get('m_Channels')
    require(isinstance(channels, list) and len(channels) == 14,
            path, 'expected 14 Unity vertex attribute descriptors')
    active = []
    strides = {}
    for attribute, channel in enumerate(channels):
        require(isinstance(channel, dict), path, 'invalid channel descriptor')
        dimension = integer(channel.get('dimension'), path, 'channel dimension', 0, 4)
        if dimension == 0:
            continue
        stream = integer(channel.get('stream'), path, 'channel stream', 0, 3)
        offset = integer(channel.get('offset'), path, 'channel offset', 0, 255)
        code = integer(channel.get('format'), path, 'channel format', 0, 11)
        width, dtype = FORMATS[code]
        extent = width * dimension
        require(extent % 4 == 0, path, 'attribute byte size must be a multiple of 4')
        require(offset == strides.get(stream, 0), path,
                'channel offsets overlap, contain gaps, or violate Unity attribute order')
        strides[stream] = offset + extent
        active.append((attribute, stream, offset, dimension, code, width, dtype))
    require(active and active[0][0] == 0, path, 'position attribute is missing')
    require(set(strides) == {0}, path,
            'unsupported serialized multi-stream layout; native offset proof required')
    stride = strides[0]
    require(size == vertices * stride, path,
            'vertex byte size differs from declared channels/count')
    raw = hex_buffer(vd.get('_typelessdata'), path, 'vertex data')
    require(len(raw) == size, path, 'vertex payload size differs from m_DataSize')
    for attribute, stream, offset, dimension, code, width, dtype in active:
        if dtype is not None:
            values = np.ndarray((vertices, dimension), dtype=dtype, buffer=raw,
                                offset=offset, strides=(stride, width))
            require(np.isfinite(values).all(), path,
                    'nonfinite floating vertex attribute ' + str(attribute))

    index_format = integer(mesh.get('m_IndexFormat'), path, 'index format', 0, 1)
    index_width = 2 if index_format == 0 else 4
    index_raw = hex_buffer(mesh.get('m_IndexBuffer'), path, 'index buffer')
    require(index_raw and len(index_raw) % index_width == 0, path,
            'empty or misaligned index buffer')
    indices = np.frombuffer(index_raw, '<u2' if index_format == 0 else '<u4')
    subs = mesh.get('m_SubMeshes')
    require(isinstance(subs, list) and subs, path, 'submeshes are missing')
    ranges = []
    triangles = 0
    for number, sub in enumerate(subs):
        name = 'submesh' + str(number)
        require(isinstance(sub, dict) and sub.get('serializedVersion') == 2,
                path, name + ' has unsupported serialization')
        require(type(sub.get('topology')) is int and sub['topology'] == 0,
                path, name + ' is not triangle topology')
        first_byte = integer(sub.get('firstByte'), path, name + '.firstByte')
        count = integer(sub.get('indexCount'), path, name + '.indexCount')
        base = integer(sub.get('baseVertex'), path, name + '.baseVertex', -(2**31))
        first_vertex = integer(sub.get('firstVertex'), path, name + '.firstVertex', 0, vertices)
        vertex_count = integer(sub.get('vertexCount'), path, name + '.vertexCount', 0, vertices)
        require(first_byte % index_width == 0 and first_byte <= len(index_raw),
                path, name + ' starts outside or between index elements')
        start = first_byte // index_width
        require(count % 3 == 0 and start + count <= len(indices), path,
                name + ' has an incomplete triangle or out-of-range index span')
        require(first_vertex + vertex_count <= vertices, path,
                name + ' vertex range exceeds the mesh')
        if count:
            # Widen before adding baseVertex: uint16/uint32 must not wrap.
            final_indices = indices[start:start + count].astype(np.int64) + base
            minimum, maximum = int(final_indices.min()), int(final_indices.max())
            require(0 <= minimum <= maximum < vertices, path,
                    name + ' has an out-of-range final vertex index')
            require(first_vertex <= minimum and maximum < first_vertex + vertex_count,
                    path, name + ' index values escape its declared vertex range')
            ranges.append((start, start + count))
        finite_bounds(sub.get('localAABB'), path, name + '.localAABB')
        triangles += count // 3
    # Preserve and strengthen the original complete-buffer accounting. These
    # generated map assets own disjoint submesh spans; repeated/unused spans
    # must not cancel in a sum and conceal missing or duplicate index data.
    end = 0
    for start, next_end in sorted(ranges):
        require(start == end, path, 'submesh index spans overlap or leave a gap')
        end = next_end
    require(end == len(indices), path, 'submeshes do not account for the complete index buffer')
    finite_bounds(mesh.get('m_LocalAABB'), path, 'mesh.localAABB')
    return {'mesh_version': mesh['serializedVersion'], 'vertex_data_version': vd['serializedVersion'],
            'vertices': vertices, 'triangles': triangles, 'vertex_bytes': size,
            'index_bytes': len(index_raw), 'index_format': index_format,
            'stream_strides': [stride], 'active_attributes': len(active),
            'channel_layout': [{'attribute': attribute, 'stream': stream, 'offset': offset,
                                'format': code, 'dimension': dimension}
                               for attribute, stream, offset, dimension, code, width, dtype in active]}
