"""Read the actual CS:GO BSP including the texture projections for brush models."""

import io
import os
import re
import struct
from pathlib import Path
from zipfile import ZipFile

import numpy as np

BUILD = Path(".build")
ORIG = Path(os.environ["MAP_ORIG"])
BSP = ZipFile(ORIG).read("blahhh_go.bsp")
if BSP[:8] != b"VBSP\x15\0\0\0":
    raise ValueError("Expected the BLAHHH GO v21 map")


def lump(index):
    start, size = struct.unpack_from("<ii", BSP, 8 + 16 * index)
    return BSP[start : start + size]


def original_name(name):
    if name.startswith("maps/blahhh_go/"):
        name = re.sub(r"(_-?\d+){3}$|_wvt_patch$", "", name[15:])
    return name


def short(name):
    return name.replace("nippertextures/blah/nmb_", "~")


def materials():
    strings = lump(43)
    names = [
        original_name(strings[i:].split(b"\0")[0].decode().lower())
        for (i,) in struct.iter_unpack("<i", lump(44))
    ]
    textures = [
        (names[k], w, h) for k, w, h in struct.iter_unpack("<12xiii8x", lump(2))
    ]
    return [
        (textures[k], np.array(a).reshape(2, 4))
        for *a, k in struct.iter_unpack("<8f36xi", lump(6))
    ]


def extract(target):
    with ZipFile(io.BytesIO(lump(40))) as archive:
        for path in archive.namelist():
            name = path.lower().replace("\\", "/")
            if re.fullmatch(
                r"materials/(nippertextures/blah|skybox)/[a-z0-9_]+\.(vmt|vtf)", name
            ):
                out = target / name
                out.parent.mkdir(exist_ok=True, parents=True)
                out.write_bytes(archive.read(path))


def faces():
    verts = np.frombuffer(lump(3), "<f4").reshape(-1, 3)
    edges = np.frombuffer(lump(12), "<u2").reshape(-1, 2)
    surfedges = np.frombuffer(lump(13), "<i4")
    corners = verts[edges[np.abs(surfedges), (surfedges < 0).astype(int)]]
    tex = materials()
    defs = list(struct.iter_unpack("<4xihhh42x", lump(7)))
    entities = [
        dict(re.findall(r'"([^"]+)" "([^"]*)"', s))
        for s in lump(0).decode("latin1").split("}")
    ]
    models = {e["model"]: e for e in entities if "model" in e}
    for model, (first, num) in enumerate(struct.iter_unpack("<40xii", lump(14))):
        ent = models.get(f"*{model}", {})
        origin = np.fromstring(ent.get("origin", "0 0 0"), sep=" ")
        for i in range(first, first + num):
            start, n, info, disp = defs[i]
            (name, w, h), coord = tex[info]
            if n < 3 or name.startswith("tools/") or name == "dev/dev_waterbeneath2":
                continue
            proj = coord / np.array([[w], [h]])
            proj[:, 3] -= proj[:, :3] @ origin
            yield (
                i,
                name,
                corners[start : start + n] + origin,
                proj,
                disp,
                ent.get("targetname", ""),
            )
