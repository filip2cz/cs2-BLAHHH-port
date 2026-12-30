"""Assign materials for BLAHHH, with explicit handling of the remade locations."""

import json
from collections import Counter, defaultdict
from itertools import groupby
from pathlib import Path

import numpy as np
from match import Geometry, dot, draws, unit
from original import BUILD, short

ROOT = "materials/blahhh_go/"
PREFIX = "nippertextures/blah/nmb_"


def material(name):
    return ROOT + name.replace("~", PREFIX) + ".vmat"


def rules():
    names = {}
    for line in Path(__file__).with_name("materials.txt").read_text().splitlines():
        parts = line.partition("#")[0].split()
        if not parts:
            continue
        for stem in parts[1:]:
            assert stem not in names
            names[stem] = parts[0]
    return names


def same_surface(d, normals, area, results, exact, old):
    """Preserve whole faces when one remake polygon spans several GO brushes."""
    # Adjacent coplanar triangles sharing vertices (and thus the same UV seam)
    # must not turn into two halves of a wall with a diagonal stripe.
    if len(set(results)) < 2:
        return
    sets = list(range(len(results)))

    def root(i):
        while i != sets[i]:
            sets[i] = sets[sets[i]]
            i = sets[i]
        return i

    edges = {}
    for i, tri in enumerate(np.array(d["indices"]).reshape(-1, 3)):
        if area[i] < 0.01:
            continue
        for a, b in ((tri[0], tri[1]), (tri[1], tri[2]), (tri[2], tri[0])):
            key = min(a, b), max(a, b)
            j = edges.setdefault(key, i)
            if j != i and normals[i] @ normals[j] > 0.99999:
                sets[root(i)] = root(j)
    components = defaultdict(list)
    for i in range(len(sets)):
        components[root(i)].append(i)
    for group in components.values():
        hits = Counter()
        for i in group:
            weight = 1 if exact[i] and old[i] == results[i] else 0.2
            hits[results[i]] += area[i] * weight
        use = hits.most_common(1)[0][0]
        for i in group:
            results[i] = use
    # Zero-area strip separators do not need an extra draw call.
    for i in np.flatnonzero(area < 0.001):
        if i:
            results[i] = results[i - 1]


def ct_spawn_faces(geom, xyz, normals):
    """Match the relocated CT corridor, excluding the black chutes to the diner."""
    # The floor moved from z=0 to 128 and the center from y=-3744 to -2512.
    # Only the texture lookup uses the original coordinates.
    source = xyz - [0, 1232, 128]
    faces = np.flatnonzero(
        (geom.centers[:, 1] < -3000)
        & np.isin(geom.names, ["~white", "cs_italy/ironmetal01"])
    )
    centers = source.mean(1)[:, None, :]
    # The corridor is axis aligned. Its two side passages are shorter in
    # CS2, so use the closest parallel face even at their recessed ends.
    nearest = np.clip(centers, geom.min[faces], geom.max[faces])
    distance = np.linalg.norm(centers - nearest, axis=2)
    distance[normals @ geom.normals[faces].T > -0.999] = np.inf
    return source, faces[distance.argmin(1)], distance.min(1)


def assignments(geom, d, default, ids, dist, area):
    xyz = d["xyz"]
    stem = d["name"].split("/")[-1]
    normal = unit(np.cross(xyz[:, 1] - xyz[:, 0], xyz[:, 2] - xyz[:, 0]))
    if stem == "primary_white":
        xyz, ids, dist = ct_spawn_faces(geom, xyz, normal)
        exact = dist <= 64
        if not exact[area > 0.001].all():
            raise ValueError("Unmatched CT spawn surface")
    else:
        aligned = dot(normal, geom.normals[ids]) < -0.999
        exact = (dist < 1.05) & aligned
    center = xyz.mean((0, 1))
    # The laser emitters were moved out to the ends of the longer beams.
    if (
        stem == "officelight_emitter_001_white"
        and 1600 < center[0] < 2210
        and 150 < center[1] < 550
    ):
        default = "~green"
    results = [default] * len(ids)
    old = geom.names[ids]
    custom = stem.startswith("blahhh_")
    # These are panels rather than their surrounding walls. The two parts of
    # the original triptych now share a single material.
    if stem == "blahhh_paint1":
        default = "~boschhell" if xyz[:, :, 1].mean() > 640 else "~boschgarden"
        results = [default] * len(ids)
    if stem == "door_simple_01_interior":
        default = "~door1" if (old == "~door1").any() else "~door2"
        results = [default] * len(ids)
    # Render-only metal trims, projections and thin signs may share the same
    # plane as a different original face. Prefer their explicit names.
    named = custom or stem in {
        "white_1",
        "black_grid_8",
        "black",
        "door_simple_01_interior",
        "break_wooden_door_01",
        "inferno_glass_01_b",
        "anubis_water_coast",
        "water_train_chemical_spill",
        "prodventa",
        "italy_trim_decal_1",
    }
    split = stem in {
        "blahhh_redgrid1",
        "blahhh_glowceil01",
        "blahhh_solid_red",
        "blahhh_solid_lblue",
        "blahhh_solid_yellow",
        "blahhh_goopy1",
        "blahhh_redgrid2",
        "blahhh_strobe_rbgy",
    }
    allow = {
        "~space",
        "~redgrid",
        "~redgrid_t",
        "~ahh",
        "~red",
        "~yellowdark",
        "~green",
        "~blue",
        "~or_light",
        "~colors",
        "~redgoop",
        "~meat",
        "~chip",
    }
    hits = Counter()
    for i in np.flatnonzero(exact):
        k = str(old[i])
        if (not named or (split and k in allow)) and area[i] > 0.001:
            hits[k] += area[i]
    if hits and sum(hits.values()) > 0.44 * area.sum():
        results = [hits.most_common(1)[0][0]] * len(ids)
    for i in np.flatnonzero(exact):
        k = str(old[i])
        if k in hits and hits[k] >= 1:
            results[i] = k

    same_surface(d, normal, area, results, exact, old)

    # Restore S1's texture axes, leaving the lightmap UV and positions intact.
    # Do not project flat faces onto curved surfaces and authored prop unwraps.
    maps = {}
    if d["uvfmt"] == "R32G32_FLOAT" and default != "liquids/inferno_water":
        candidates = defaultdict(list)
        for i in np.flatnonzero(exact):
            if results[i] != old[i] or geom.disp[ids[i]]:
                continue
            proj = geom.faces[ids[i]][3]
            vtx = xyz[i] @ proj[:, :3].T + proj[:, 3]
            for j in range(3):
                candidates[d["indices"][3 * i + j]].append((area[i], vtx[j]))
        for ix, vs in candidates.items():
            value = max(vs, key=lambda x: x[0])[1]
            maps[ix] = value.round(6).tolist()
        # A partial projection on a shared edge would stretch otherwise
        # unchanged triangles. Only move complete connected components.
        if maps and len(maps) != len(d["vertices"]):
            indices = np.asarray(d["indices"]).reshape(-1, 3)
            while True:
                keep = len(maps)
                for tri in indices:
                    if any(ix not in maps for ix in tri):
                        for ix in tri:
                            maps.pop(ix, None)
                if keep == len(maps):
                    break
    # The sliding images have moved relative to their original door origins.
    # Preserve the remake's local [0,1] UVs instead of projecting world space.
    if stem in {
        "blahhh_babysidepop",
        "blahhh_babydoors",
        "blahhh_crazyface1",
        "blahhh_crazypic1",
        "blahhh_crazypic2",
        "blahhh_eye",
        "blahhh_ear",
    }:
        maps.clear()
    # The remake combined two paintings into an atlas. Each original canvas
    # now occupies its entire texture, including the moving right-hand panel.
    if stem in {
        "blahhh_paint1",
        "blahhh_paint2",
        "blahhh_paint3",
        "blahhh_paint_circnew",
        "blahhh_paint_brainnew",
    }:
        coords = np.array([a[3:] for a in d["vertices"].values()], dtype=float)
        if stem in {"blahhh_paint_circnew", "blahhh_paint_brainnew"}:
            coords[:, 0] /= np.max(coords[:, 0])
        else:
            coords = (coords - coords.min(0)) / np.maximum(
                np.ptp(coords, axis=0), 0.001
            )
            if stem == "blahhh_paint2":
                coords[:, 0] *= 0.74
        maps = {int(key): uv.tolist() for key, uv in zip(d["vertices"], coords)}
    # The yellow room has a starfield on the walls and a grid on the floor.
    # Its far wall has been brought forward by 8 units.
    if stem == "blahhh_yellowgrid1" and center[1] < -1000:
        wall = (xyz[:, :, 1] < -2160).all(1) & (np.abs(normal[:, 1]) > 0.99)
        space = next(
            p
            for _, n, poly, p, _, _ in geom.faces
            if short(n) == "~space" and abs(poly[:, 1].mean() + 2176) < 1
        )
        floor = next(
            p
            for _, n, poly, p, _, _ in geom.faces
            if short(n) == "~yellowgrid"
            and abs(poly[:, 2].mean() + 136) < 1
            and poly[:, 1].mean() < -1000
        )
        for i in range(len(xyz)):
            if wall[i]:
                results[i] = "~space"
                proj = space
            elif abs(normal[i, 2]) > 0.999 and abs(xyz[i, :, 2].mean() + 136) < 0.1:
                proj = floor
            else:
                continue
            if d["uvfmt"] == "R32G32_FLOAT":
                for k, pt in enumerate(xyz[i]):
                    maps[d["indices"][3 * i + k]] = (
                        (proj[:, :3] @ pt + proj[:, 3]).round(6).tolist()
                    )
        # Both side walls in GO were open sky. The remake closes them
        # with grid panels. Keep the geometry and the original starfield.
        for i, tri in enumerate(xyz):
            if (np.max(tri[:, 0]) <= -519 or np.min(tri[:, 0]) >= 679) and abs(
                normal[i, 0]
            ) > 0.98:
                results[i] = "~spacez"
                if d["uvfmt"] == "R32G32_FLOAT":
                    for k, pt in enumerate(tri):
                        maps[d["indices"][3 * i + k]] = [
                            round(pt[1] / 256, 6),
                            round(-pt[2] / 256, 6),
                        ]
    if default == "~houses1":
        # The original scenery is a long continuous image over multiple walls.
        # The author rebuilt it out of individual building facades. Select
        # the nearest facing plane to continue the panorama over the new walls.
        houses = np.flatnonzero(geom.names == "~houses1")
        for i, tri in enumerate(xyz):
            if results[i] != "~houses1":
                continue
            if not exact[i]:
                results[i] = "~facade"
            if d["uvfmt"] != "R32G32_FLOAT" or abs(normal[i, 2]) > 0.4:
                continue
            penalty = 350 * (1 + geom.normals[houses] @ normal[i])
            nearest = houses[
                np.argmin(
                    np.linalg.norm(geom.centers[houses] - tri.mean(0), axis=1) + penalty
                )
            ]
            proj = geom.faces[nearest][3]
            for k, pt in enumerate(tri):
                uv = proj[:, :3] @ pt + proj[:, 3]
                maps.setdefault(d["indices"][3 * i + k], uv.round(6).tolist())
    groups = []
    for name, run in groupby(results):
        groups.append({"name": material(name), "count": 3 * sum(1 for _ in run)})
    return groups, maps


def build():
    src = np.load(BUILD / "matches.npz")
    geom = Geometry()
    lookup = rules()
    at = 0
    patches = []
    audit = Counter()
    excluded = Counter()
    used = Counter()
    total = changed = 0
    for d in draws():
        n = len(d["xyz"])
        indices = slice(at, at + n)
        at += n
        name = d["name"]
        stem = name.split("/")[-1]
        beam = stem == "lightshaft_001" and n == 8 and d["xyz"][:, :, 0].mean() > 1600
        if not beam and (name.startswith(("effects/", "tools/")) or stem not in lookup):
            if stem.startswith("blahhh_") or (
                d["uvfmt"] == "R32G32_FLOAT"
                and not name.startswith(("effects/", "tools/"))
            ):
                raise ValueError(f"Unmapped {name}")
            excluded[stem] += 1
            continue
        groups, tex = assignments(
            geom,
            d,
            "glass/offlightcover" if beam else lookup[stem],
            src["ids"][indices],
            src["dist"][indices],
            src["areas"][indices],
        )
        total += len(d["vertices"])
        changed += len(tex)
        for g in groups:
            key = short(g["name"][len(ROOT) : -5])
            used[key] += g["count"] // 3
            audit[d["original"], key] += g["count"] // 3
        patches.append(
            {
                "path": d["path"],
                "mesh": d["MeshIndex"],
                "draw": d["idc"],
                "old": d["original"],
                "groups": groups,
                "uv": tex,
            }
        )
    assert at == len(src["ids"])
    sphere = json.loads((BUILD / "sky" / "draws.jsonl").read_text())
    patches.append(
        {
            "path": sphere["path"],
            "mesh": 0,
            "draw": 0,
            "old": sphere["name"],
            "groups": [{"name": material("~spacez"), "count": len(sphere["indices"])}],
            "uv": {},
        }
    )
    audit[sphere["name"], "~spacez"] += len(sphere["indices"]) // 3
    (BUILD / "changes.json").write_text(json.dumps(patches, separators=(",", ":")))
    aliases = {"~spacez": "skybox/nmb_spacez", "~facade": "~houses1"}
    (BUILD / "audit.tsv").write_text(
        "CS2\tCS:GO\tOutput\tTriangles\n"
        + "".join(
            f"{n}\t{aliases.get(m, m).replace('~', PREFIX)}\t{material(m)}\t{k}\n"
            for (n, m), k in sorted(audit.items())
        )
    )
    print(
        "materials",
        len(used),
        "draws",
        len(patches),
        "meshes",
        len({d["path"] for d in patches}),
        "split",
        sum(len(d["groups"]) > 1 for d in patches),
        "after",
        sum(len(d["groups"]) for d in patches),
        "triangles",
        sum(used.values()),
        "projected",
        changed,
        "/",
        total,
    )
    print("unused:", sorted(set(geom.names.tolist()) - used.keys()))
    print("Preserved prop, effect and tool materials:", len(excluded))


if __name__ == "__main__":
    build()
