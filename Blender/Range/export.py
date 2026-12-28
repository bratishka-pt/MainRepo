"""Run in Blender background mode with either HM10 blend file, from repo root."""
import bpy
import math
import struct
import sys
from itertools import product
from collections import defaultdict
from pathlib import Path
import numpy as np

out = Path("Assets/Resources/Range")
objects = bpy.data.collections["HM10 | Жилой блок"].all_objects
images = bpy.data.images
worn = "HM10_Grime.png" in images
textures = ["кирпич 2", "HM10_Slabs", "HM10_Concrete", "HM10_Roof", "HM10_Metal", "HM10_Glass"]
keep_slab_layout = "--keep-slab-layout" in sys.argv
for i, name in enumerate(textures + ["HM10_Door"]):
    (out / ("Brick.png" if i == 0 else name + ".png")).write_bytes(images[name + ".png"].packed_file.data)
if worn:
    mask = images["HM10_Grime.png"]
    width, height = mask.size
    grime = np.empty(width * height * 4, "f")
    mask.pixels.foreach_get(grime)
    # Keep Blender's linear red channel and bottom-up row order for Texture2D.
    # One R8 image serves every house, including its detached parts.
    red = grime.reshape(height, width, 4)[:, :, 0]
    with (out / "Grime.bytes").open("wb") as stream:
        stream.write(struct.pack("<HH", width, height))
        stream.write(np.rint(red.clip(0, 1) * 255).astype("uint8").tobytes())

# Piece records carry original brick IDs. All points below use Unity's Y-up frame.
sections = defaultdict(list)
pieces = []
brick_ids = set()


def array(items, prop, n, dtype="f"):
    buf = np.empty(len(items) * n, dtype)
    items.foreach_get(prop, buf)
    return buf.reshape(len(items), n)


def pack_color(rgb):
    return bytes(np.clip(np.round(rgb * 255), 0, 255).astype("uint8"))


def weather_projection(obj):
    # IDs match WeatherUV in RangeGeometry.hlsl. The house's Weather UVs
    # are piecewise planar, so simplified walls can use the same mapping.
    name = obj.name
    if "Weather" not in obj.data.uv_layers or name.startswith(("Перегородка", "Плита", "Потолок", "Перекрытие")):
        return 0
    if "North" in name:
        return 2
    if "East" in name:
        return 3
    if "West" in name:
        return 4
    if name.startswith(("Сарай", "Кирпичи на кровле")):
        return 5
    if name.startswith(("Кровля", "Парапет")):
        return 6
    if "Выступ" in name:
        return 7
    if name.startswith("Цоколь"):
        return 8
    return 1


def add(section, lo, hi, mat, rgb, bid=0, axis=0, tris=b""):
    # axis is 1 for courses along X and 3 along Z, zero for non-wall pieces.
    sections[section].append((lo, hi, mat, pack_color(rgb), bid, axis, tris, projection, role))


def components(mesh):
    # Split accessories into connected parts, so a hit takes out a pane or a
    # hinge instead of removing the window frames across the entire facade.
    graph = defaultdict(list)
    for edge in mesh.edges:
        a, b = edge.vertices
        graph[a].append(b)
        graph[b].append(a)
    seen = set()
    for v in range(len(mesh.vertices)):
        if v in seen:
            continue
        queue = [v]
        seen.add(v)
        for a in queue:
            for b in graph[a]:
                if b not in seen:
                    queue.append(b)
                    seen.add(b)
        yield queue


def material(mat):
    for node in mat.node_tree.nodes:
        if node.type == 'TEX_IMAGE' and node.image.name == "HM10_Door.png":
            # 6 is untextured, 7–9 are reserved for generated surfaces.
            return 10, np.ones(3)
        if node.type == 'TEX_IMAGE' and node.image.name[:-4] in textures:
            return textures.index(node.image.name[:-4]), np.ones(3)
    return 6, np.array(mat.diffuse_color[:3])


def triangles(indices, m, xyz, uv):
    data = bytearray()
    for t in indices:
        # Swapping Blender Y/Z also changes winding.
        for l in reversed(t.loops[:]):
            data.extend(struct.pack("<5f", *xyz[m.loops[l].vertex_index], *uv[l]))
    return data


for obj in objects:
    if obj.type != "MESH":
        continue
    m = obj.data
    projection = weather_projection(obj)
    # RangeModel.Role describes construction, independently of appearance.
    role = 0
    if obj.name.startswith("Перегородка"):
        role = 1
    elif obj.name.startswith(("Сарай", "Кирпичи на кровле")):
        role = 2
    elif obj.name.startswith(("Цоколь", "Пол ")):
        role = 3
    xyz = array(m.vertices, "co", 3)
    matrix = np.array(obj.matrix_world)
    xyz = (xyz @ matrix[:3, :3].T + matrix[:3, 3])[:, [0, 2, 1]]
    if m.uv_layers.active and len(m.uv_layers.active.data) == len(m.loops):
        uv = array(m.uv_layers.active.data, "uv", 2)
    else:
        loop_verts = array(m.loops, "vertex_index", 1, "i")[:, 0]
        uv = xyz[loop_verts][:, [0, 2]] * 1.5
    if "brick_count" in obj:
        count = obj["brick_count"]
        ids = array(m.attributes["brick_id"].data, "value", 1, "i").reshape(count, -1)[:, 0]
        colors = array(m.color_attributes["Firing"].data, "color", 4).reshape(count, -1, 4)
        tones = colors[:, :, :3].max(axis=1)
        verts = xyz.reshape(count, -1, 3)
        axis = 1 if np.ptp(xyz[:, 0]) > np.ptp(xyz[:, 2]) else 3
        by_brick = defaultdict(list)
        if obj.get("chips", 0) or count == 3:
            for t in m.loop_triangles:
                by_brick[t.vertices[0] // len(verts[0])].append(t)
        for i, points in enumerate(verts):
            bid = int(ids[i])
            assert bid and bid not in brick_ids
            brick_ids.add(bid)
            lo, hi = points.min(axis=0), points.max(axis=0)
            special = count == 3 or (len(points) == 24 and
                      np.max(np.minimum(points-lo, hi-points)) > .007)
            detail = triangles(by_brick[i], m, xyz, uv) if special else b""
            add(obj.name, lo, hi, 0, tones[i], bid, axis if count > 3 else 0, detail)
        continue

    faces = defaultdict(list)
    for t in m.loop_triangles:
        faces[t.vertices[0]].append(t)
    for group in components(m):
        tris = [t for v in group for t in faces[v]]
        if not tris:
            continue
        mat, tint = material(m.materials[tris[0].material_index])
        lo, hi = xyz[group].min(axis=0), xyz[group].max(axis=0)
        # Tile large slabs, long copings and fascia into staggered irregular spans
        # so collapsed concrete plates break along varied fracture lines rather than uniform squares.
        if len(group) == 8 and mat in (1, 2, 3):
            if keep_slab_layout:
                # The checked-in HM11 models predate staggered cuts. Keep their part IDs stable.
                cuts = np.ceil((hi-lo) / [1.50, 2, 1.50]).astype(int).clip(1)
                step = (hi-lo) / cuts
                for index in product(*(range(n) for n in cuts)):
                    start = lo + step * index
                    add("slabs", start, start + step, mat, tint)
                continue
            cuts = np.ceil((hi-lo) / [1.35, 2.0, 1.35]).astype(int).clip(1)
            xs = np.linspace(lo[0], hi[0], cuts[0] + 1)
            ys = np.linspace(lo[1], hi[1], cuts[1] + 1)
            zs = np.linspace(lo[2], hi[2], cuts[2] + 1)
            for iy in range(cuts[1]):
                for iz in range(cuts[2]):
                    z0, z1 = zs[iz], zs[iz + 1]
                    stagger = 0.22 * (hi[0] - lo[0]) / max(1, cuts[0]) if (iz & 1) and cuts[0] > 1 else 0.0
                    row_xs = xs.copy()
                    if stagger > 0.0:
                        for ix in range(1, cuts[0]):
                            jitter = ((ix * 73 + iz * 37) % 11 - 5) * 0.025
                            row_xs[ix] = np.clip(xs[ix] + stagger * (1 if ix % 2 else -0.6) + jitter, xs[0] + 0.25, xs[-1] - 0.25)
                        row_xs.sort()
                    for ix in range(cuts[0]):
                        start = np.array([row_xs[ix], ys[iy], z0], dtype="f")
                        end = np.array([row_xs[ix + 1], ys[iy + 1], z1], dtype="f")
                        add("slabs", start, end, mat, tint)
        else:
            add("fixtures", lo, hi, mat, tint, tris=triangles(tris, m, xyz, uv))

# Bake a sparse contact graph once. Decorative pieces can be carried by a
# structural piece but can't hold up a wall. Check each contact only once.
for group in sections.values():
    group.sort(key=lambda p: (round(p[0][1], 3), p[0][p[5]-1]))
    pieces.extend(group)
n = len(pieces)
lo = np.array([p[0] for p in pieces])
hi = np.array([p[1] for p in pieces])
structural = np.array([p[5] != 0 or p[2] in (1, 2, 3) for p in pieces])
adj = [[] for _ in pieces]
cells = defaultdict(list)
for i in range(n):
    pad = .012 if structural[i] else .06
    near = set()
    for key in product(*(range(math.floor(a*3), math.floor(b*3)+1) for a,b in zip(lo[i]-pad,hi[i]+pad))):
        near.update(cells[key])
        cells[key].append(i)
    if not near:
        continue
    js = np.array(sorted(near))
    gap = (np.maximum(lo[js]-hi[i],lo[i]-hi[js])).max(axis=1)
    for j in js[gap <= np.where(structural[js], pad, .06)]:
        adj[i].append(int(j))
        adj[j].append(i)

path = out / ("Worn.bytes" if worn else "Standard.bytes")
with path.open("wb") as f:
    f.write(struct.pack("<4sHH", b"HM11", n, len(sections)))
    for group in sections.values():
        f.write(struct.pack("<H", len(group)))
    for i, (a, b, mat, color, bid, axis, triangles_data, projection, role) in enumerate(pieces):
        f.write(struct.pack("<6fBB3sBBHHH", *a, *b, mat, axis, color, projection, role, bid,
                            len(triangles_data)//60, len(adj[i])))
        f.write(triangles_data)
        f.write(struct.pack("<%dH" % len(adj[i]), *adj[i]))
print(path, "pieces", n, "bricks", len(brick_ids), "details", sum(bool(p[6]) for p in pieces), "contacts", sum(map(len,adj))//2)
