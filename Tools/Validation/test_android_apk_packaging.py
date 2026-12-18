"""Exercise actual APK layout inspection on small synthetic ARM ELF libraries."""
import importlib.util
import io
from pathlib import Path
import struct
import tempfile
import unittest
import zipfile


TOOL = Path(__file__).resolve().parents[1] / "Codespaces/verify_android_packaging.py"
SPEC = importlib.util.spec_from_file_location("apk_layout", TOOL)
layout = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(layout)


def lib(abi, align64, addr):
    is64 = abi == "arm64-v8a"
    header = bytearray(64)
    struct.pack_into("<4sBB10xHH", header, 0, b"\x7fELF", 2 if is64 else 1, 1, 3, 183 if is64 else 40)
    if is64:
        struct.pack_into("<Q14xHH", header, 32, 64, 56, 1)
        return header + struct.pack("<IIQQQQQQ", 1, 5, 0, addr, 0, 120, 120, align64)
    struct.pack_into("<I10xHH", header, 28, 64, 32, 1)
    return header + struct.pack("<IIIIIIII", 1, 0, 0, 0, 96, 96, 5, 4096)


class AndroidPackagingTests(unittest.TestCase):
    def check(self, align64=16384, addr=0, omit=None, swap=False, compressed=False, resources="stored"):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "candidate.apk"
            with zipfile.ZipFile(path, "w") as apk:
                if resources == "unaligned":
                    apk.writestr("x", b"wrong-offset")
                if resources != "missing":
                    compression = zipfile.ZIP_DEFLATED if resources == "compressed" else zipfile.ZIP_STORED
                    apk.writestr("resources.arsc", b"table", compress_type=compression)
                for abi in ("arm64-v8a", "armeabi-v7a"):
                    for name in ("libmain.so", "libunity.so", "libil2cpp.so", "libplugin.so"):
                        if (abi, name) == omit:
                            continue
                        payload = lib("arm64-v8a" if swap else abi, align64, addr)
                        method = zipfile.ZIP_DEFLATED if compressed else zipfile.ZIP_STORED
                        apk.writestr(f"lib/{abi}/{name}", payload, compress_type=method)
            return layout.check_apk(path)

    def test_accepts_16k_arm64_and_4k_arm32(self):
        self.assertEqual(self.check(), 8)
        self.assertEqual(self.check(align64=65536, addr=65536), 8)

    def test_resources_must_be_present_stored_and_aligned(self):
        for mode in ("missing", "compressed", "unaligned"):
            with self.subTest(mode=mode), self.assertRaisesRegex(ValueError, "resources.arsc"):
                self.check(resources=mode)

    def test_rejects_bad_segments(self):
        for options in (dict(align64=4096), dict(align64=24576), dict(addr=4096)):
            with self.subTest(options=options), self.assertRaisesRegex(ValueError, "ELF alignment"):
                self.check(**options)

    def test_requires_native_libraries_of_both_abis(self):
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.check(omit=("arm64-v8a", "libil2cpp.so"))
        with self.assertRaisesRegex(ValueError, "ELF header"):
            self.check(swap=True)
        with self.assertRaisesRegex(ValueError, "compressed"):
            self.check(compressed=True)

    def test_loads_must_fit_both_the_file_and_the_memory_mapping(self):
        for abi, fmt, start in (("arm64-v8a", "<QQ", 64 + 32), ("armeabi-v7a", "<II", 64 + 16)):
            data = lib(abi, 16384, 0)
            size = len(data)
            for file_size, memory_size in ((size + 1, size + 1), (size, size - 1)):
                struct.pack_into(fmt, data, start, file_size, memory_size)
                with self.subTest(abi=abi, sizes=(file_size, memory_size)), self.assertRaisesRegex(
                        ValueError, "ELF load bounds"):
                    layout.check_elf(io.BytesIO(data), abi, size)
            struct.pack_into(fmt, data, start, size, size + 8192)
            layout.check_elf(io.BytesIO(data), abi, size)


if __name__ == "__main__":
    unittest.main()
