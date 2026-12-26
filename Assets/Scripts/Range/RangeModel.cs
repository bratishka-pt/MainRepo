using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
    // One immutable template per Blender export, shared by every placement.
    internal sealed class RangeModel : IDisposable
    {
        internal enum Role : byte { Regular, InteriorSupport, Annex, Foundation }

        internal struct Part
        {
            public Bounds box;
            public Color32 tint;
            public Role role;
            public int material, axis, brickId, firstVertex, vertexCount, firstLink, links;
            public bool Structural => axis >= 0 || material is 1 or 2 or 3;

            // Relative to one outer brick. Strength governs fracture, while
            // the contact graph independently decides what can stay aloft.
            public float Resistance => role switch
            {
                Role.InteriorSupport => 2.4f,
                Role.Foundation => 3.9f,
                Role.Annex when material == 0 => .78f,
                _ => material switch
                {
                    1 => 3.2f, // concrete panels
                    2 => 2.8f, // stone
                    3 => .75f, // roof covering
                    4 => 1.55f, // steel
                    5 => .25f, // glass
                    6 => .55f, // timber and light fittings
                    _ => 1f
                }
            };
        }

        internal struct Section
        {
            public int first, end;
            public Bounds bounds;
            public Mesh near, far;
        }

        public readonly Part[] parts;
        public readonly Section[] sections;
        public readonly ushort[] contacts;
        public readonly Vector3[] points;
        public readonly Vector2[] uv;
        public readonly Mesh near, far;
        public readonly Bounds bounds;
        public readonly int bricks;
        public readonly RangeMesh builder;

        public RangeModel(string name, RangeMesh builder)
        {
            this.builder = builder;
            var data = Resources.Load<TextAsset>("Range/" + name);
            using var reader = new BinaryReader(new MemoryStream(data.bytes));
            if (reader.ReadUInt32() != 0x31314D48) throw new InvalidDataException(name);
            parts = new Part[reader.ReadUInt16()];
            sections = new Section[reader.ReadUInt16()];
            int first = 0;
            for (int i = 0; i < sections.Length; i++)
            {
                sections[i].first = first;
                first += reader.ReadUInt16();
                sections[i].end = first;
            }
            var links = new List<ushort>(160000);
            var vertices = new List<Vector3>();
            var texture = new List<Vector2>();
            for (int i = 0; i < parts.Length; i++)
            {
                ref Part p = ref parts[i];
                p.box.SetMinMax(ReadVector(reader), ReadVector(reader));
                p.material = reader.ReadByte();
                p.axis = reader.ReadByte() - 1;
                // The opaque material uses the spare color byte for its Weather projection.
                p.tint = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                p.role = (Role)reader.ReadByte();
                p.brickId = reader.ReadUInt16();
                if (p.brickId != 0) bricks++;
                p.firstVertex = vertices.Count;
                p.vertexCount = 3 * reader.ReadUInt16();
                p.firstLink = links.Count;
                p.links = reader.ReadUInt16();
                for (int j = 0; j < p.vertexCount; j++)
                {
                    vertices.Add(ReadVector(reader));
                    texture.Add(new Vector2(reader.ReadSingle(), reader.ReadSingle()));
                }
                for (int j = 0; j < p.links; j++) links.Add(reader.ReadUInt16());
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length || first != parts.Length)
                throw new InvalidDataException(name);
            contacts = links.ToArray();
            points = vertices.ToArray();
            uv = texture.ToArray();
            var total = new Bounds();
            for (int i = 0; i < sections.Length; i++)
            {
                ref Section section = ref sections[i];
                section.bounds = parts[section.first].box;
                for (int j = section.first + 1; j < section.end; j++)
                    section.bounds.Encapsulate(parts[j].box);
                total.Encapsulate(section.bounds);
                section.near = builder.Build(this, section, null, false);
                section.far = builder.Build(this, section, null, true);
            }
            bounds = total;
            near = Combine(false);
            far = Combine(true);
        }

        private static Vector3 ReadVector(BinaryReader reader) =>
            new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private Mesh Combine(bool distant)
        {
            var inputs = new CombineInstance[sections.Length];
            for (int i = 0; i < sections.Length; i++)
                inputs[i].mesh = distant ? sections[i].far : sections[i].near;
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32, name = "HM10" };
            mesh.CombineMeshes(inputs, true, false);
            return mesh;
        }

        public void Dispose()
        {
            Object.Destroy(near);
            Object.Destroy(far);
            foreach (var section in sections)
            {
                Object.Destroy(section.near);
                Object.Destroy(section.far);
            }
        }
    }

    // Reuse construction buffers. A distant wall is a set of solid rectangles
    // around its openings. The same geometry serves as the static collider.
    internal sealed class RangeMesh
    {
        private readonly List<Vector3> pos = new(25000);
        private readonly List<Vector3> normals = new(25000);
        private readonly List<Vector3> tex = new(25000);
        private readonly List<Color32> tints = new(25000);
        private readonly List<int> indices = new(36000);
        private readonly List<Bounds> spans = new();

        public Mesh Build(RangeModel model, RangeModel.Section section, bool[] gone, bool far, Mesh mesh = null)
        {
            pos.Clear();
            normals.Clear();
            tex.Clear();
            tints.Clear();
            indices.Clear();
            spans.Clear();
            int axis = model.parts[section.first].axis;
            for (int i = section.first; i < section.end; i++)
            {
                if (gone != null && gone[i]) continue;
                ref var p = ref model.parts[i];
                if (axis >= 0) AddSpan(p.box, axis);
                if (axis >= 0 && far) continue;
                if (p.vertexCount > 0)
                {
                    for (int j = p.firstVertex; j < p.firstVertex + p.vertexCount; j += 3)
                    {
                        Vector3 normal = Vector3.Cross(model.points[j + 1] - model.points[j],
                            model.points[j + 2] - model.points[j]).normalized;
                        for (int k = j; k < j + 3; k++)
                        {
                            indices.Add(pos.Count);
                            Vertex(model.points[k], normal, model.uv[k], p.material == 0 ? 7 : p.material, p.tint);
                        }
                    }
                }
                else if (axis >= 0)
                    Box(p.box, 0, p.tint, 1 << (2 - axis));
                else
                    Box(p.box, p.material, p.tint, 7);
            }

            // Close reveals, parapets, and the exposed edges around new holes.
            // No hidden end faces between adjacent bricks.
            for (int i = 0; i < spans.Count; i++)
            {
                var span = spans[i];
                if (span.size.y <= 0) continue;
                float tolerance = far ? .122f : .012f;
                for (int j = i + 1; j < spans.Count; j++)
                {
                    var above = spans[j];
                    if (above.size.y <= 0) continue;
                    if (above.min.y > span.max.y + .002f) break;
                    if (Mathf.Abs(above.min.y - span.max.y) > .002f ||
                        Mathf.Abs(above.min[axis] - span.min[axis]) > tolerance ||
                        Mathf.Abs(above.max[axis] - span.max[axis]) > tolerance) continue;
                    span.Encapsulate(above);
                    spans[j] = default;
                }
                Box(span, 8, new Color32(163, 173, 180, model.parts[section.first].tint.a),
                    far ? 7 : 7 ^ (1 << (2 - axis)));
            }
            mesh ??= new Mesh { name = "HM10 section" };
            mesh.Clear();
            mesh.indexFormat = pos.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(pos);
            mesh.SetNormals(normals);
            mesh.SetColors(tints);
            mesh.SetUVs(0, tex);
            mesh.SetTriangles(indices, 0, false);
            mesh.bounds = section.bounds;
            return mesh;
        }

        private void AddSpan(Bounds box, int axis)
        {
            if (spans.Count != 0)
            {
                int i = spans.Count - 1;
                Bounds last = spans[i];
                if (Mathf.Abs(last.center.y - box.center.y) < .002f && box.min[axis] < last.max[axis] + .016f)
                {
                    last.Encapsulate(box);
                    spans[i] = last;
                    return;
                }
            }
            spans.Add(box);
        }

        private void Vertex(Vector3 v, Vector3 normal, Vector2 uv, int material, Color32 tint)
        {
            pos.Add(v);
            normals.Add(normal);
            tex.Add(new Vector3(uv.x, uv.y, material));
            tints.Add(tint);
        }

        private void Box(Bounds b, int material, Color32 tint, int faces)
        {
            Vector3 x = Vector3.right * b.extents.x;
            Vector3 y = Vector3.up * b.extents.y;
            Vector3 z = Vector3.forward * b.extents.z;
            if ((faces & 1) != 0) Pair(b.center, -z, y, x, material, tint);
            if ((faces & 2) != 0) Pair(b.center, x, -z, y, material, tint);
            if ((faces & 4) != 0) Pair(b.center, x, y, z, material, tint);
        }

        private void Pair(Vector3 center, Vector3 u, Vector3 v, Vector3 n, int mat, Color32 tint)
        {
            Vector2 size = mat == 0 ? Vector2.one : new Vector2(u.magnitude * 2, v.magnitude * 2);
            if (mat == 8) size = Vector2.Scale(size, new Vector2(4, 1f / .065f));
            Face(center + n, u, v, n.normalized, size, mat, tint);
            Face(center - n, -u, v, -n.normalized, size, mat, tint);
        }

        private void Face(Vector3 c, Vector3 u, Vector3 v, Vector3 n, Vector2 size, int mat, Color32 tint)
        {
            int i = pos.Count;
            Vertex(c - u - v, n, Vector2.zero, mat, tint);
            Vertex(c + u - v, n, new Vector2(size.x, 0), mat, tint);
            Vertex(c + u + v, n, size, mat, tint);
            Vertex(c - u + v, n, new Vector2(0, size.y), mat, tint);
            indices.Add(i); indices.Add(i + 1); indices.Add(i + 2);
            indices.Add(i); indices.Add(i + 2); indices.Add(i + 3);
        }
    }
}
