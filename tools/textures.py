"""Convert only the map's materials. No VMAP import or map recompilation."""

import os
import re
import shutil
from pathlib import Path

from cs2porter import config, skybox, vtf
from cs2porter import materials as porter_materials
from cs2porter.materials import MaterialConverter
from cs2porter.models import build_vmdl
from cs2porter.sources import AssetSources
from original import BUILD, extract, materials, short

config.work_root = lambda: str(BUILD.resolve() / "porter-work")


class LocalMaterials:
    # Build our own copies even when a Source 2 material has the same name.
    def in_cs2(self, path):
        return False

    def in_addon(self, path):
        return False


def convert():
    embedded = BUILD / "embedded"
    extract(embedded)
    sources = AssetSources(str(embedded.resolve()), gamedirs=[os.environ["MAP_LEGACY"]])
    root = BUILD / "source"
    root.mkdir(exist_ok=True)
    # Keep the actual lightmapped cs_italy/black texture, including its original shader.
    porter_materials.BLACK_MATERIALS = frozenset()
    converter = MaterialConverter(
        sources,
        LocalMaterials(),
        str(root.resolve()),
        overwrite=True,
        convert_cs2_existing=True,
    )
    names = {m for (m, _, _), _ in materials() if not m.startswith("tools/")}
    for m in sorted(names):
        r = converter.convert(m)
        print(short(m), r.status, r.detail, flush=True)
        if r.status != "created":
            raise RuntimeError(f"Conversion failed on {m}")
    status, info = skybox.build_skybox(
        sources,
        str(root.resolve()),
        "nmb_spacez",
        overwrite=True,
        paths=skybox.sky_paths("blahhh_go"),
    )
    if status != "created":
        raise RuntimeError(info)
    print(info)
    variants()


def variants():
    # The remake has a spinning sphere in front of env_sky. All six CS:GO
    # skybox faces are identical. Use the same image on the sphere as well.
    sky = BUILD / "embedded/materials/skybox"
    faces = [p.read_bytes() for p in sky.glob("nmb_spacez??.vtf")]
    if len(faces) != 6 or len(set(faces)) != 1:
        raise ValueError("Unexpected skybox")
    folder = BUILD / "source/materials/nippertextures/blah"
    vtf.image_from_bytes(faces[0], ".vtf").save(folder / "nmb_spacez.tga")
    sphere = (
        (folder / "nmb_space.vmat")
        .read_text()
        .replace("nmb_space.tga", "nmb_spacez.tga")
    )
    (folder / "nmb_spacez.vmat").write_text(sphere)
    # AnimatedTexture on the strobe is unlit in Source 1. The animation
    # shader needs a full self-illumination mask to keep the bright frames.
    strobe = folder / "nmb_ahh.vmat"
    text = strobe.read_text()
    if "F_SELF_ILLUM" not in text:
        text = text.replace(
            "F_TEXTURE_ANIMATION 1",
            'F_TEXTURE_ANIMATION 1\n\tF_SELF_ILLUM 1\n\tTextureSelfIllumMask "[1 1 1 1]"\n\tg_flSelfIllumBrightness "1.0"',
        )
        strobe.write_text(text)
    # The original house panorama had transparent sky above the rooftops.
    # Solid building walls in the remake need to stay opaque.
    house = (folder / "nmb_houses1.vmat").read_text()
    opaque = [
        line
        for line in house.splitlines()
        if not any(
            k in line
            for k in ("F_TRANSLUCENT", "TextureLayer1Translucency", "g_flOpacityScale")
        )
    ]
    (folder / "nmb_facade.vmat").write_text("\n".join(opaque) + "\n")


def stage():
    content = Path(os.environ["TEXTURE_CONTENT"])
    source = BUILD / "source" / "materials"
    target = content / "materials" / "blahhh_go"
    for src in source.rglob("*"):
        if not src.is_file():
            continue
        dest = target / src.relative_to(source)
        dest.parent.mkdir(exist_ok=True, parents=True)
        if src.suffix == ".vmat":
            txt = src.read_text(encoding="utf-8")
            txt = re.sub(r'"materials/(?!default/)', '"materials/blahhh_go/', txt)
            dest.write_text(txt, encoding="utf-8")
        else:
            shutil.copyfile(src, dest)

    # Let the game tools assign the native resource IDs. This mesh is only
    # a compilation aid and is never shipped with the map.
    models = content / "models" / "blahhh_go"
    models.mkdir(exist_ok=True, parents=True)
    smd = [
        "version 1",
        "nodes",
        '0 "root" -1',
        "end",
        "skeleton",
        "time 0",
        "0 0 0 0 0 0 0",
        "end",
        "triangles",
    ]
    remaps = []
    for i, vmat in enumerate(sorted(target.rglob("*.vmat"))):
        src = f"tex{i}"
        remaps.append((src, vmat.relative_to(content).as_posix()))
        n = i * 16
        smd += [
            src,
            f"0 {n} 0 0 0 0 1 0 0",
            f"0 {n + 8} 0 0 0 0 1 1 0",
            f"0 {n} 8 0 0 0 1 0 1",
        ]
    smd.append("end")
    (models / "refs.smd").write_text("\n".join(smd) + "\n")
    (models / "refs.vmdl").write_text(
        build_vmdl("models/blahhh_go", ["refs.smd"], None, remaps, [])
    )
    (BUILD / "materials.txt").write_text(
        "".join(str(p) + "\n" for p in sorted(target.rglob("*.vmat"))), encoding="utf-8"
    )


if __name__ == "__main__":
    convert()
    stage()
