"""Find overlapping CS:GO surfaces and their texture coordinates in world space."""

import json
import re
from collections import Counter, defaultdict

import numpy as np
from original import BUILD, faces, short
from scipy.spatial import cKDTree

BASE = BUILD / "base"


def transforms():
    ent = (BASE / "default_ents.vents_c.txt").read_text(encoding="utf-8")
    result = {}
    for block in ent.split("values = \n"):
        m = re.search(r'model = "(maps/[^"]+\.vmdl)"', block)
        origin = re.search(r'origin = "([^"]+)"', block)
        if m and origin:
            result[m[1] + "_c"] = np.fromstring(origin[1], sep=" ")
    node = (BASE / "n0.vwnod_c.txt").read_text(encoding="utf-8")
    for block in node.split("m_vTransform = ")[1:]:
        m = re.search(r'm_renderableModel = resource:"([^"]+)"', block)
        if m:
            mat = np.array(
                [
                    float(x)
                    for x in re.findall(r"-?\d+\.\d+", block.split("m_flFade")[0])
                ]
            ).reshape(3, 4)
            result[m[1] + "_c"] = mat
    return result


def draws():
    offset = transforms()
    for line in (BASE / "draws.jsonl").open(encoding="utf-8"):
        v = json.loads(line)
        path = v["path"]
        v["original"] = v["name"]
        v["name"] = v["original"].removeprefix("materials/").removesuffix(".vmat")
        if v["original"].startswith("materials/models/"):
            continue
        v["xyz"] = np.array(
            [v["vertices"][str(j)][:3] for j in v["indices"]], dtype=float
        ).reshape(-1, 3, 3)
        origin = offset.get(path, np.zeros(3))
        if origin.ndim == 2:
            v["xyz"] = v["xyz"] @ origin[:, :3].T + origin[:, 3]
        else:
            v["xyz"] += origin
        yield v


def dot(a, b):
    return np.einsum("...i,...i->...", a, b)


def unit(x):
    return x / np.maximum(np.linalg.norm(x, axis=-1, keepdims=True), 1e-12)


class Geometry:
    def __init__(self):
        self.faces = list(faces())
        polys = [p for _, _, p, _, _, _ in self.faces]
        centers = np.array([p.mean(0) for p in polys])
        self.centers = centers
        self.min = np.array([p.min(0) for p in polys])
        self.max = np.array([p.max(0) for p in polys])
        self.normals = unit(
            np.array(
                [
                    np.cross(p - c, np.roll(p, -1, 0) - c).sum(0)
                    for p, c in zip(polys, centers)
                ]
            )
        )
        self.edges = np.zeros((len(polys), max(map(len, polys)), 4))
        for i, p in enumerate(polys):
            inward = unit(np.cross(self.normals[i], np.roll(p, -1, 0) - p))
            self.edges[i, : len(p), :3] = inward
            self.edges[i, : len(p), 3] = -dot(inward, p)
        self.radii = np.array(
            [np.linalg.norm(p - c, axis=1).max() for p, c in zip(polys, centers)]
        )
        self.disp = np.array([d >= 0 for _, _, _, _, d, _ in self.faces])
        self.names = np.array([short(n) for _, n, *_ in self.faces])

    def match(self, points, normals):
        tree = cKDTree(points)
        best = np.full(len(points), 999.0)
        ids = np.full(len(points), -1)
        for start in range(0, len(self.faces), 400):
            j = slice(start, start + 400)
            neighbors = tree.query_ball_point(self.centers[j], self.radii[j] + 36)
            f = np.repeat(
                np.arange(start, start + len(neighbors)), [len(a) for a in neighbors]
            )
            i = np.concatenate(neighbors).astype(int)
            good = (
                (points[i] >= self.min[f] - 36) & (points[i] <= self.max[f] + 36)
            ).all(1)
            f, i = f[good], i[good]
            distance = abs(dot(points[i] - self.centers[f], self.normals[f]))
            direction = dot(normals[i], self.normals[f])
            good = (
                (abs(direction) > 0.91) | (self.disp[f] & (abs(direction) > 0.25))
            ) & (distance < 36)
            f, i = f[good], i[good]
            plains = self.edges[f]
            side = (
                np.einsum("ijk,ik->ij", plains[:, :, :3], points[i]) + plains[:, :, 3]
            ).min(1)
            score = distance[good] - 1.5 * side + 10 * (1 - abs(direction[good]))
            score += np.where(direction[good] > 0, 2.0, 0.0)
            rank = np.argsort(score)
            ii, pick = np.unique(i[rank], return_index=True)
            take = rank[pick]
            good = score[take] < best[ii]
            ids[ii[good]] = f[take[good]]
            best[ii[good]] = score[take[good]]
        return ids, best


def scan():
    geom = Geometry()
    data = list(draws())
    xyz = np.concatenate([d["xyz"] for d in data])
    raw = np.cross(xyz[:, 1] - xyz[:, 0], xyz[:, 2] - xyz[:, 0])
    areas = np.linalg.norm(raw, axis=1) * 0.5
    normals = unit(raw)
    ids, dist = geom.match(xyz.mean(1), normals)
    print("triangles", len(ids), "area", round(areas.sum()))
    for tol in (0.1, 2.1, 6, 16, 32):
        ok = dist < tol
        print(
            tol,
            ok.sum(),
            round(areas[ok].sum()),
            np.round(dot(geom.normals[ids[ok]], normals[ok]).mean(), 2),
        )
    np.savez(BUILD / "matches.npz", ids=ids, dist=dist, areas=areas)
    stats = defaultdict(Counter)
    at = 0
    with (BUILD / "draws.txt").open("w") as out:
        for j, d in enumerate(data):
            size = len(d["xyz"])
            m = d["name"].split("/")[-1].replace("blahhh_", "@")
            s = Counter()
            for f, delta, area in zip(
                ids[at : at + size], dist[at : at + size], areas[at : at + size]
            ):
                label = geom.names[f].split("/")[-1] if delta < 5 else "?"
                stats[m][label] += area
                s[label] += area
            at += size
            print(
                j,
                m,
                d["idc"],
                size,
                *np.round(d["xyz"].mean((0, 1))).astype(int),
                round(sum(s.values())),
                *(f"{n}:{round(a)}" for n, a in s.most_common(5)),
                file=out,
            )
    with (BUILD / "stats.txt").open("w") as out:
        for m, s in sorted(stats.items(), key=lambda kv: -sum(kv[1].values())):
            print(
                m,
                round(sum(s.values()) / 1000),
                *(
                    f"{n}:{round(a * 100 / sum(s.values()))}"
                    for n, a in s.most_common(7)
                    if a > sum(s.values()) * 0.008
                ),
                file=out,
            )


if __name__ == "__main__":
    scan()
