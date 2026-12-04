#!/usr/bin/env python3
"""Generate the original 64 x 256 shared road-bike tread normal (standard library only)."""
import argparse
from math import sin, cos, pi, sqrt, floor
from pathlib import Path
import struct
import uuid
import zlib

WIDTH, HEIGHT = 64, 256
NAME = "AarisRoadBikeTyreNormal.png"
TILE_WIDTH_METRES, TILE_LENGTH_METRES = .24, 2*pi*.332/10


def smooth(a,b,x):
    t = max(0.,min(1.,(x-a)/(b-a)))
    return t*t*(3-2*t)


def periodic_distance(x):
    return abs(x-floor(x+.5))


def height(u,v):
    # Smooth sidewalls retain two restrained moulding ribs. The road tread has
    # a continuous center strip, narrow longitudinal drainage and staggered
    # shoulder channels; there are no large off-road lugs or branding decals.
    edge = min(u,1-u)
    if edge < .035: return 0.
    h = 0.
    for center in (.075,.140):
        h += .00022*(1-smooth(.004,.014,abs(edge-center)))
    for center in (.425,.575):
        h -= .0015*(1-smooth(.010,.023,abs(u-center)))
    for side in (-1,1):
        local = u if side < 0 else 1-u
        support = smooth(.175,.225,local)*(1-smooth(.445,.480,local))
        for phase in (0.,.5):
            path = phase + (.25 if side > 0 else 0.) + .64*(.48-local)
            d = periodic_distance(v-path)
            h -= .0022*support*(1-smooth(.012,.032,d))
            # Short shallow sipes subdivide the large wet-weather tread blocks.
            sipe_support = smooth(.235,.265,local)*(1-smooth(.345,.375,local))
            d = periodic_distance(v-path-.21)
            h -= .00065*sipe_support*(1-smooth(.004,.012,d))
    return h


def normal(u,v):
    du,dv = 1/(WIDTH*4),1/(HEIGHT*4)
    x = -(height(u+du,v)-height(u-du,v))/(2*du*TILE_WIDTH_METRES)
    y = -(height(u,v+dv)-height(u,v-dv))/(2*dv*TILE_LENGTH_METRES)
    slope = sqrt(x*x+y*y)
    if slope > 1.6: x *= 1.6/slope; y *= 1.6/slope
    scale = 1/sqrt(x*x+y*y+1)
    return x*scale,y*scale,scale


def pixels():
    result = bytearray()
    for row in range(HEIGHT):
        for column in range(WIDTH):
            values = [normal((column+dx)/WIDTH,1-(row+dy)/HEIGHT)
                      for dx,dy in ((.25,.25),(.75,.25),(.25,.75),(.75,.75))]
            n = [sum(v[i] for v in values)/4 for i in range(3)]
            scale = 1/sqrt(sum(v*v for v in n))
            result.extend(max(0,min(255,round((v*scale*.5+.5)*255))) for v in n)
            result.append(255)
    return bytes(result)


def png_chunk(kind,data):
    return struct.pack('>I',len(data))+kind+data+struct.pack('>I',zlib.crc32(kind+data)&0xffffffff)


def generate(directory):
    directory.mkdir(parents=True,exist_ok=True)
    data = pixels()
    rows = b''.join(b'\0'+data[row*WIDTH*4:(row+1)*WIDTH*4] for row in range(HEIGHT))
    png = (b'\x89PNG\r\n\x1a\n'+png_chunk(b'IHDR',struct.pack('>IIBBBBB',WIDTH,HEIGHT,8,6,0,0,0))+
           png_chunk(b'IDAT',zlib.compress(rows,9))+png_chunk(b'IEND',b''))
    path = directory/NAME; path.write_bytes(png)
    meta = path.with_suffix(path.suffix+'.meta')
    if not meta.exists():
        guid = uuid.uuid5(uuid.NAMESPACE_URL,'aaris-original-road-bike-tread-normal-v1').hex
        meta.write_text('''fileFormatVersion: 2
guid: '''+guid+'''
TextureImporter:
  serializedVersion: 13
  externalObjects: {}
  mipmaps:
    mipMapMode: 0
    enableMipMap: 1
    sRGBTexture: 0
    linearTexture: 1
    fadeOut: 0
    borderMipMap: 0
    mipMapsPreserveCoverage: 0
    alphaTestReferenceValue: 0.5
    mipMapFadeDistanceStart: 1
    mipMapFadeDistanceEnd: 3
  bumpmap:
    convertToNormalMap: 0
    externalNormalMap: 1
    heightScale: 0.25
    normalMapFilter: 0
    flipGreenChannel: 0
  isReadable: 0
  streamingMipmaps: 0
  maxTextureSize: 256
  textureSettings:
    serializedVersion: 2
    filterMode: 2
    aniso: 2
    mipBias: 0
    wrapU: 1
    wrapV: 0
    wrapW: 1
  nPOTScale: 0
  textureFormat: 1
  textureType: 1
  textureShape: 1
  alphaIsTransparency: 0
  alphaSource: 0
  platformSettings:
  - serializedVersion: 3
    buildTarget: DefaultTexturePlatform
    maxTextureSize: 256
    resizeAlgorithm: 0
    textureFormat: -1
    textureCompression: 1
    compressionQuality: 50
    crunchedCompression: 0
    allowsAlphaSplitting: 0
    overridden: 0
  userData:
  assetBundleName:
  assetBundleVariant:
''')
    print('BIKE_TREAD_NORMAL',WIDTH,HEIGHT,len(png),'bytes',path)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output-dir',type=Path,required=True)
    generate(parser.parse_args().output_dir)
