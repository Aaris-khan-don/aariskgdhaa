#!/usr/bin/env python3
"""Check APK native payloads for direct loading. Run after apksigner and zipalign."""

from pathlib import Path
import struct
import sys
import zipfile

# ARMv7 devices use 4 KB pages. ARM64 must also work on 16 KB devices.
ABIS = {"arm64-v8a": (2, 183, 16384), "armeabi-v7a": (1, 40, 4096)}
REQUIRED = {"libmain.so", "libunity.so", "libil2cpp.so"}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def check_elf(stream, abi, size):
    bits, machine, page = ABIS[abi]
    header = stream.read(64)
    require(len(header) == 64 and header[:6] == b"\x7fELF" + bytes((bits, 1)), "ELF header")
    require(struct.unpack_from("<HH", header, 16) == (3, machine), "ABI mismatch")
    if bits == 2:
        start = struct.unpack_from("<Q", header, 32)[0]
        stride, count = struct.unpack_from("<HH", header, 54)
        layout = struct.Struct("<IIQQQQQQ")
    else:
        start = struct.unpack_from("<I", header, 28)[0]
        stride, count = struct.unpack_from("<HH", header, 42)
        layout = struct.Struct("<IIIIIIII")
    require(stride == layout.size and start + stride * count <= size, "program header table")
    stream.seek(start)
    loads = 0
    for _ in range(count):
        entry = layout.unpack(stream.read(stride))
        if entry[0] != 1:  # PT_LOAD
            continue
        loads += 1
        offset, address = entry[2:4] if bits == 2 else entry[1:3]
        file_bytes, memory_bytes = entry[5:7] if bits == 2 else entry[4:6]
        # A valid ZIP and aligned headers can still describe a truncated .so.
        # The remainder of a larger in-memory segment is zero-initialized.
        require(file_bytes <= memory_bytes and offset + file_bytes <= size, "ELF load bounds")
        align = entry[-1]
        require(align >= page and not (align & (align - 1)) and
                (address - offset) % align == 0, "ELF alignment")
    require(loads > 0, "missing load segments")


def check_resources(archive, stream):
    # Android 11+ must be able to mmap the resource table. The data offset
    # depends on the local header, whose extra fields can differ from the index.
    resources = [i for i in archive.infolist() if i.filename == "resources.arsc"]
    require(len(resources) == 1 and resources[0].file_size > 0, "missing or duplicate resources.arsc")
    info = resources[0]
    stream.seek(info.header_offset)
    header = stream.read(30)
    require(len(header) == 30 and header[:4] == b"PK\x03\x04", "bad resource header")
    method = struct.unpack_from("<H", header, 8)[0]
    require(method == info.compress_type == zipfile.ZIP_STORED, "compressed resources.arsc")
    name_len, extra_len = struct.unpack_from("<HH", header, 26)
    require(stream.read(name_len) == b"resources.arsc", "resource header name")
    require((stream.tell() + extra_len) % 4 == 0, "unaligned resources.arsc")


def check_apk(path):
    found = {abi: set() for abi in ABIS}
    with zipfile.ZipFile(path) as archive, open(path, "rb") as raw:
        check_resources(archive, raw)
        for info in archive.infolist():
            if not info.filename.startswith("lib/") or not info.filename.endswith(".so"):
                continue
            _, abi, filename = info.filename.split("/")
            require(abi in ABIS and filename not in found[abi], "unexpected native library")
            require(info.compress_type == zipfile.ZIP_STORED, "compressed native library")
            with archive.open(info) as stream:
                check_elf(stream, abi, info.file_size)
            found[abi].add(filename)
    require(all(REQUIRED <= libs for libs in found.values()), "incomplete Unity libraries")
    return sum(map(len, found.values()))


if __name__ == "__main__":
    try:
        checked = check_apk(Path(sys.argv[1]))
    except (OSError, ValueError, struct.error, zipfile.BadZipFile) as exc:
        raise SystemExit("APK_NATIVE_LOAD_LAYOUT_INVALID") from exc
    print("APK_DIRECT_NATIVE_LOAD_VERIFIED libraries=" + str(checked))
