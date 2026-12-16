#!/usr/bin/env python3
"""Enable Unity's built-in VR support in KSP without starting VR at boot.

Rewrites the enabledVRDevices list of the BuildSettings object in
KSP_x64_Data/globalgamemanagers.  The default list written here is
["None", "OpenVR"]: Unity boots with the first device ("None", i.e. flat
screen, SteamVR is not launched) and the mod can later switch to OpenVR with
XRSettings.LoadDeviceByName("OpenVR").

This replaces vrinstaller.exe, which writes ["OpenVR"] and therefore makes
Unity launch SteamVR as soon as the game starts.

Works on the stock file and on a file already patched by vrinstaller.
Only handles what KSP 1.12.x ships: serialized file format 21 (Unity 2019.4),
little endian, no type trees.

Usage:
    python patch_globalgamemanagers.py <KSP root or globalgamemanagers path>
    python patch_globalgamemanagers.py <path> --devices OpenVR      (vrinstaller behaviour)
    python patch_globalgamemanagers.py <path> --devices ""          (stock: no VR)
    python patch_globalgamemanagers.py <path> --show                (print the list, change nothing)

The original file is kept next to it as globalgamemanagers.bakNNNN.
"""
import argparse
import os
import shutil
import struct
import sys

BUILD_SETTINGS_CLASS_ID = 141
MONO_BEHAVIOUR_CLASS_ID = 114
SUPPORTED_FORMAT = 21
ALIGN = 8  # object alignment in the data section


class SerializedFile:
    def __init__(self, data):
        self.data = data
        self.metadata_size, self.file_size, self.format, self.data_offset = struct.unpack_from(">IIII", data, 0)
        big_endian = data[16]
        if self.format != SUPPORTED_FORMAT:
            raise ValueError(f"unsupported serialized file format {self.format} (expected {SUPPORTED_FORMAT})")
        if big_endian:
            raise ValueError("big endian files are not supported")
        if self.file_size != len(data):
            raise ValueError(f"header says {self.file_size} bytes but the file has {len(data)}")

        pos = 20
        end = data.index(b"\0", pos)
        self.unity_version = data[pos:end].decode("ascii")
        pos = end + 1
        self.platform, type_tree = struct.unpack_from("<iB", data, pos)
        pos += 5
        if type_tree:
            raise ValueError("files with type trees are not supported")

        (type_count,) = struct.unpack_from("<i", data, pos)
        pos += 4
        self.class_ids = []
        for _ in range(type_count):
            (class_id,) = struct.unpack_from("<i", data, pos)
            pos += 4 + 1 + 2  # class id, isStripped, scriptTypeIndex
            if class_id == MONO_BEHAVIOUR_CLASS_ID:
                pos += 16  # script id
            pos += 16  # old type hash
            self.class_ids.append(class_id)

        (object_count,) = struct.unpack_from("<i", data, pos)
        pos += 4
        self.objects = []  # dicts: entry (offset of the table entry), path_id, start, size, class_id
        for _ in range(object_count):
            pos = (pos + 3) & ~3
            path_id, start, size, type_index = struct.unpack_from("<qIIi", data, pos)
            self.objects.append({
                "entry": pos, "path_id": path_id, "start": start, "size": size,
                "class_id": self.class_ids[type_index],
            })
            pos += 20
        self.after_object_table = pos
        if pos > 20 + self.metadata_size:
            raise ValueError("object table runs past the metadata block")
        for o in self.objects:
            if self.data_offset + o["start"] + o["size"] > len(data):
                raise ValueError(f"object {o['path_id']} runs past the end of the file")

    def object_bytes(self, o):
        a = self.data_offset + o["start"]
        return self.data[a:a + o["size"]]

    def build_settings(self):
        found = [o for o in self.objects if o["class_id"] == BUILD_SETTINGS_CLASS_ID]
        if len(found) != 1:
            raise ValueError(f"expected exactly one BuildSettings object, found {len(found)}")
        return found[0]


def read_string_vector(buf, pos):
    (count,) = struct.unpack_from("<i", buf, pos)
    pos += 4
    if not 0 <= count < 10000:
        raise ValueError("implausible string count; BuildSettings layout not recognised")
    out = []
    for _ in range(count):
        (n,) = struct.unpack_from("<i", buf, pos)
        pos += 4
        if not 0 <= n <= len(buf) - pos:
            raise ValueError("implausible string length; BuildSettings layout not recognised")
        out.append(buf[pos:pos + n].decode("utf-8"))
        pos = (pos + n + 3) & ~3
    return out, pos


def write_string_vector(strings):
    out = struct.pack("<i", len(strings))
    for s in strings:
        b = s.encode("utf-8")
        out += struct.pack("<i", len(b)) + b + b"\0" * (-len(b) % 4)
    return out


def locate_vr_devices(obj):
    """BuildSettings starts with: scenes, preloadedPlugins, enabledVRDevices (all string vectors)."""
    scenes, pos = read_string_vector(obj, 0)
    if not scenes or not all(s.endswith(".unity") for s in scenes):
        raise ValueError("BuildSettings does not start with a scene list; layout not recognised")
    _plugins, pos = read_string_vector(obj, pos)
    devices, end = read_string_vector(obj, pos)
    return devices, pos, end


def get_devices(data):
    f = SerializedFile(data)
    return locate_vr_devices(f.object_bytes(f.build_settings()))[0]


def patch(data, devices):
    f = SerializedFile(data)
    target = f.build_settings()
    old_obj = f.object_bytes(target)
    _old, a, b = locate_vr_devices(old_obj)
    new_obj = old_obj[:a] + write_string_vector(devices) + old_obj[b:]

    old_start = f.data_offset + target["start"]
    old_end = old_start + target["size"]
    # Space the object occupied up to the next object (or end of file), i.e. including padding.
    later = [o["start"] for o in f.objects if o["start"] > target["start"]]
    old_slot_end = f.data_offset + min(later) if later else len(data)
    if any(data[old_end:old_slot_end]):
        raise ValueError("unexpected non-zero bytes after BuildSettings")
    new_slot = len(new_obj) + (-len(new_obj) % ALIGN) if later else len(new_obj)
    delta = new_slot - (old_slot_end - old_start)

    out = bytearray(data[:old_start] + new_obj + b"\0" * (new_slot - len(new_obj)) + data[old_slot_end:])
    struct.pack_into(">I", out, 4, len(out))
    for o in f.objects:
        start = o["start"] + delta if o["start"] > target["start"] else o["start"]
        size = len(new_obj) if o is target else o["size"]
        struct.pack_into("<qIIi", out, o["entry"], o["path_id"], start, size,
                         struct.unpack_from("<i", data, o["entry"] + 16)[0])
    return bytes(out)


def verify(original, patched, devices):
    """Re-read the patched file and check that only the device list changed."""
    a, b = SerializedFile(original), SerializedFile(patched)
    if original[:4] != patched[:4] or original[8:20] != patched[8:20]:
        raise AssertionError("header changed")
    if len(a.objects) != len(b.objects):
        raise AssertionError("object count changed")
    first, last = a.objects[0]["entry"], a.after_object_table
    if original[20:first] != patched[20:first] or original[last:a.data_offset] != patched[last:b.data_offset]:
        raise AssertionError("metadata outside the object table changed")
    spans = []
    for oa, ob in zip(a.objects, b.objects):
        if (oa["path_id"], oa["class_id"]) != (ob["path_id"], ob["class_id"]):
            raise AssertionError("object identity changed")
        if ob["start"] % ALIGN:
            raise AssertionError(f"object {ob['path_id']} is not {ALIGN}-byte aligned")
        spans.append((ob["start"], ob["start"] + ob["size"]))
        if oa["class_id"] == BUILD_SETTINGS_CLASS_ID:
            da, sa, ea = locate_vr_devices(a.object_bytes(oa))
            db, sb, eb = locate_vr_devices(b.object_bytes(ob))
            if db != list(devices):
                raise AssertionError(f"device list is {db}, expected {list(devices)}")
            if a.object_bytes(oa)[:sa] != b.object_bytes(ob)[:sb] or a.object_bytes(oa)[ea:] != b.object_bytes(ob)[eb:]:
                raise AssertionError("BuildSettings changed outside the device list")
        elif a.object_bytes(oa) != b.object_bytes(ob):
            raise AssertionError(f"object {oa['path_id']} changed")
    spans.sort()
    for (s0, e0), (s1, _e1) in zip(spans, spans[1:]):
        if e0 > s1:
            raise AssertionError("objects overlap")
    return len(a.objects)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("path", help="KSP root folder, KSP_x64_Data folder, or the globalgamemanagers file")
    ap.add_argument("--devices", default="None,OpenVR",
                    help='comma separated device list to write (default "None,OpenVR"; "" for none)')
    ap.add_argument("--show", action="store_true", help="print the current list and exit")
    ap.add_argument("--output", help="write the patched file here instead of replacing the original")
    args = ap.parse_args()

    path = args.path
    for candidate in (os.path.join(path, "KSP_x64_Data", "globalgamemanagers"), os.path.join(path, "globalgamemanagers")):
        if os.path.isdir(path) and os.path.isfile(candidate):
            path = candidate
            break
    if not os.path.isfile(path):
        sys.exit(f"ERROR: cannot find globalgamemanagers at {args.path}")

    with open(path, "rb") as fh:
        original = fh.read()
    current = get_devices(original)
    print(f"{path}\n  current enabledVRDevices: {current}")
    if args.show:
        return

    devices = [d for d in args.devices.split(",") if d]
    if current == devices and not args.output:
        print("  already as requested, nothing to do")
        return

    patched = patch(original, devices)
    count = verify(original, patched, devices)
    print(f"  new enabledVRDevices: {devices}")
    print(f"  verified: {count} objects re-read, all others byte-identical; {len(original)} -> {len(patched)} bytes")

    if args.output:
        with open(args.output, "wb") as fh:
            fh.write(patched)
        print(f"SUCCESS: wrote {args.output}")
        return

    for n in range(10000):
        backup = f"{path}.bak{n:04d}"
        if not os.path.exists(backup):
            break
    else:
        sys.exit("ERROR: too many backups")
    shutil.copy2(path, backup)
    tmp = path + ".mod"
    with open(tmp, "wb") as fh:
        fh.write(patched)
    os.replace(tmp, path)
    print(f"SUCCESS: patched in place, previous file kept as {backup}")


if __name__ == "__main__":
    main()
