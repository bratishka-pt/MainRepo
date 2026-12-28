using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
#if UNITY_2021_2_OR_NEWER
    [Unity.Burst.BurstCompile]
#endif
    internal struct BakeColliderJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityId> meshIds;
        public void Execute(int index) => Physics.BakeMesh(meshIds[index], false);
    }

    // Unity's MeshData single-stream interleaved layout strictly orders attributes
    // by VertexAttribute enum value: Position (0), Normal (1), Color (3), TexCoord0 (4).
    [StructLayout(LayoutKind.Sequential)]
    internal struct RangeVertex
    {
        public Vector3 pos;
        public Vector3 normal;
        public Color32 tint;
        public Vector4 uv; // xy: uv, z: material id, w: accumulated wear (0..1)
    }

    // One immutable template per Blender export, shared by every placement.
    internal sealed class RangeModel : IDisposable
    {
        public const int VoxX = 32, VoxY = 16, VoxZ = 32;
        public const int VoxelTotal = VoxX * VoxY * VoxZ;
        public const int VoxelWords = VoxelTotal >> 5;

        internal enum Role : byte { Regular, InteriorSupport, Annex, Foundation }

        internal struct Part
        {
            public Bounds box;
            public Color32 tint;
            public Role role;
            public byte intactFaces; // 6-bit mask (+X,-X,+Y,-Y,+Z,-Z) of faces touching intact structural neighbors
            public ushort voxel;     // Packed 14-bit cell in 32x16x32 house grid
            public int material, axis, brickId, firstVertex, vertexCount, firstLink, links;
            public byte detailMaterial; // Shader ID for exported triangles, including detached pieces.
            public bool Structural => axis >= 0 || material == 1 || material == 2 || material == 3;

            public float Resistance
            {
                get
                {
                    if (role == Role.InteriorSupport) return 2.4f;
                    if (role == Role.Foundation) return 3.9f;
                    if (role == Role.Annex && material == 0) return .78f;
                    switch (material)
                    {
                        case 1: return 3.2f; // concrete panels
                        case 2: return 2.8f; // stone
                        case 3: return .75f; // roof covering
                        case 4: return 1.55f; // steel
                        case 5: return .25f; // glass
                        case 6: return .55f; // timber and light fittings
                        default: return 1f;
                    }
                }
            }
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

        // Compact 3D occupancy template for microsecond L1-cache DDA blast occlusion.
        public readonly Vector3 voxelMin, voxelInvStep;
        public readonly ushort[] templateVoxelCounts = new ushort[VoxelTotal];
        public readonly float[] templateVoxelResistance = new float[VoxelTotal];
        public readonly uint[] templateSolidBits = new uint[VoxelWords];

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
                byte surface = reader.ReadByte();
                p.material = surface == 10 ? 4 : surface; // Painted doors retain steel physics.
                p.detailMaterial = surface == 0 ? (byte)7 : surface;
                p.axis = reader.ReadByte() - 1;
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

            var total = parts.Length > 0 ? parts[0].box : new Bounds();
            for (int i = 0; i < sections.Length; i++)
            {
                ref Section section = ref sections[i];
                section.bounds = parts[section.first].box;
                for (int j = section.first + 1; j < section.end; j++)
                    section.bounds.Encapsulate(parts[j].box);
                if (i == 0) total = section.bounds;
                else total.Encapsulate(section.bounds);
            }
            bounds = total;

            Vector3 padMin = bounds.min - Vector3.one * .08f;
            Vector3 padSize = Vector3.Max(bounds.size + Vector3.one * .16f, Vector3.one * .5f);
            voxelMin = padMin;
            voxelInvStep = new Vector3(VoxX / padSize.x, VoxY / padSize.y, VoxZ / padSize.z);
            BakeTopologyAndVoxels();

            var bakeIds = new NativeArray<EntityId>(sections.Length + 1, Allocator.TempJob);
            int bakeCount = 0;
            for (int i = 0; i < sections.Length; i++)
            {
                ref Section section = ref sections[i];
                section.near = builder.Build(this, section, null, null, false);
                section.far = builder.Build(this, section, null, null, true);
                if (section.far.vertexCount > 0) bakeIds[bakeCount++] = section.far.GetEntityId();
            }
            near = Combine(false);
            far = Combine(true);
            if (far.vertexCount > 0) bakeIds[bakeCount++] = far.GetEntityId();
            // Pre-bake all intact section and house PhysX BVHs in parallel across worker threads.
            if (bakeCount > 0)
                new BakeColliderJob { meshIds = bakeIds }.Schedule(bakeCount, 1).Complete();
            bakeIds.Dispose();
        }

        public int WorldToVoxelCoord(Vector3 localPos, out int vx, out int vy, out int vz)
        {
            vx = Mathf.Clamp((int)((localPos.x - voxelMin.x) * voxelInvStep.x), 0, VoxX - 1);
            vy = Mathf.Clamp((int)((localPos.y - voxelMin.y) * voxelInvStep.y), 0, VoxY - 1);
            vz = Mathf.Clamp((int)((localPos.z - voxelMin.z) * voxelInvStep.z), 0, VoxZ - 1);
            return vx + (vz << 5) + (vy << 10);
        }

        private void BakeTopologyAndVoxels()
        {
            for (int i = 0; i < parts.Length; i++)
            {
                ref Part a = ref parts[i];
                int cell = WorldToVoxelCoord(a.box.center, out _, out _, out _);
                a.voxel = (ushort)cell;
                if (a.Structural && a.material != 5 && a.material != 6)
                {
                    templateVoxelCounts[cell]++;
                    templateSolidBits[cell >> 5] |= 1u << (cell & 31);
                    float res = a.Resistance;
                    if (res > templateVoxelResistance[cell]) templateVoxelResistance[cell] = res;
                }

                byte mask = 0;
                Vector3 aMin = a.box.min, aMax = a.box.max;
                for (int k = a.firstLink; k < a.firstLink + a.links; k++)
                {
                    ref Part b = ref parts[contacts[k]];
                    if (!b.Structural) continue;
                    mask |= ClassifyContactFace(aMin, aMax, b.box.min, b.box.max);
                }
                a.intactFaces = mask;
            }
        }

        // Bit layout: 0:+X, 1:-X, 2:+Y, 3:-Y, 4:+Z, 5:-Z
        internal static byte ClassifyContactFace(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax)
        {
            float ox = Mathf.Min(aMax.x, bMax.x) - Mathf.Max(aMin.x, bMin.x);
            float oy = Mathf.Min(aMax.y, bMax.y) - Mathf.Max(aMin.y, bMin.y);
            float oz = Mathf.Min(aMax.z, bMax.z) - Mathf.Max(aMin.z, bMin.z);
            byte mask = 0;
            const float faceEps = .026f, overlapMin = .012f;
            if (oy > overlapMin && oz > overlapMin)
            {
                if (Mathf.Abs(bMin.x - aMax.x) < faceEps) mask |= 1 << 0;
                else if (Mathf.Abs(aMin.x - bMax.x) < faceEps) mask |= 1 << 1;
            }
            if (ox > overlapMin && oz > overlapMin)
            {
                if (Mathf.Abs(bMin.y - aMax.y) < faceEps) mask |= 1 << 2;
                else if (Mathf.Abs(aMin.y - bMax.y) < faceEps) mask |= 1 << 3;
            }
            if (ox > overlapMin && oy > overlapMin)
            {
                if (Mathf.Abs(bMin.z - aMax.z) < faceEps) mask |= 1 << 4;
                else if (Mathf.Abs(aMin.z - bMax.z) < faceEps) mask |= 1 << 5;
            }
            return mask;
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

    // Zero-copy MeshDataArray builder with linear span merging, jagged brick
    // teeth, rough cement mortar fracture surfaces (mat 9), and bent steel rebar.
    internal sealed class RangeMesh
    {
        private struct SpanRecord
        {
            public Bounds box;
            public float wear;
            public bool fracturedMin, fracturedMax, fracturedTop, fracturedBottom;
            public bool valid;
        }

        // Order strictly matches VertexAttribute enum: Position (0), Normal (1), Color (3), TexCoord0 (4).
        private static readonly VertexAttributeDescriptor[] Layout =
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4)
        };

        private RangeVertex[] vBuf = new RangeVertex[32768];
        private int[] iBuf = new int[49152];
        private int vCount, iCount;
        private readonly List<SpanRecord> spans = new List<SpanRecord>(1024);

        public Mesh Build(RangeModel model, RangeModel.Section section, bool[] gone, byte[] wear, bool far, Mesh mesh = null)
        {
            vCount = 0;
            iCount = 0;
            spans.Clear();
            int axis = model.parts[section.first].axis;
            byte sectionChart = model.parts[section.first].tint.a;

            for (int i = section.first; i < section.end; i++)
            {
                if (gone != null && gone[i]) continue;
                ref var p = ref model.parts[i];
                float partWear = wear != null ? wear[i] * (1f / 255f) : 0f;

                byte exposedFractures = 0;
                if (gone != null && !far && p.Structural)
                    exposedFractures = FindExposedFractureFaces(model, ref p, gone);

                if (axis >= 0)
                    AddSpan(p.box, axis, partWear, exposedFractures);
                if (axis >= 0 && far) continue;

                if (p.vertexCount > 0)
                {
                    int matId = p.detailMaterial;
                    EnsureCapacity(p.vertexCount, p.vertexCount);
                    for (int j = p.firstVertex; j < p.firstVertex + p.vertexCount; j += 3)
                    {
                        Vector3 normal = Vector3.Cross(model.points[j + 1] - model.points[j],
                            model.points[j + 2] - model.points[j]).normalized;
                        for (int k = j; k < j + 3; k++)
                        {
                            iBuf[iCount++] = vCount;
                            PushVertex(model.points[k], normal, model.uv[k], matId, partWear, p.tint);
                        }
                    }
                }
                else if (axis >= 0)
                {
                    Box(p.box, 0, partWear, p.tint, 1 << (2 - axis));
                }
                else if (p.material == 1 && !far && (exposedFractures & 0x33) != 0)
                {
                    // Horizontal side fractures (bits 0,1,4,5) on concrete slabs expose broken mortar & bent rebar.
                    EmitBrokenConcreteSlab(p.box, partWear, p.tint, (byte)(exposedFractures & 0x33), i);
                }
                else
                {
                    Box(p.box, p.material, partWear, p.tint, 7);
                }
            }

            EmitMergedSpans(axis, sectionChart, far, gone != null);

            mesh ??= new Mesh { name = "HM10 section" };
            UploadMeshData(mesh, section.bounds);
            return mesh;
        }

        private static byte FindExposedFractureFaces(RangeModel model, ref RangeModel.Part p, bool[] gone)
        {
            byte broken = 0;
            Vector3 aMin = p.box.min, aMax = p.box.max;
            for (int k = p.firstLink; k < p.firstLink + p.links; k++)
            {
                int nb = model.contacts[k];
                if (!gone[nb]) continue;
                ref var b = ref model.parts[nb];
                if (!b.Structural) continue;
                broken |= RangeModel.ClassifyContactFace(aMin, aMax, b.box.min, b.box.max);
            }
            return (byte)(broken & p.intactFaces);
        }

        private void AddSpan(Bounds box, int axis, float partWear, byte exposedFractures)
        {
            bool fracMin = (exposedFractures & (axis == 0 ? (1 << 1) : (1 << 5))) != 0;
            bool fracMax = (exposedFractures & (axis == 0 ? (1 << 0) : (1 << 4))) != 0;
            bool fracTop = (exposedFractures & (1 << 2)) != 0;
            bool fracBot = (exposedFractures & (1 << 3)) != 0;

            if (spans.Count != 0)
            {
                int lastIdx = spans.Count - 1;
                SpanRecord last = spans[lastIdx];
                if (Mathf.Abs(last.box.center.y - box.center.y) < .002f && box.min[axis] < last.box.max[axis] + .016f)
                {
                    last.box.Encapsulate(box);
                    if (partWear > last.wear) last.wear = partWear;
                    last.fracturedMax = fracMax;
                    last.fracturedTop |= fracTop;
                    last.fracturedBottom |= fracBot;
                    spans[lastIdx] = last;
                    return;
                }
            }
            spans.Add(new SpanRecord
            {
                box = box,
                wear = partWear,
                fracturedMin = fracMin,
                fracturedMax = fracMax,
                fracturedTop = fracTop,
                fracturedBottom = fracBot,
                valid = true
            });
        }

        private void EmitMergedSpans(int axis, byte weatherChart, bool far, bool damaged)
        {
            int count = spans.Count;
            if (count == 0) return;

            // Keep tight 2.4cm span alignment on damaged sections so the `far` MeshCollider
            // faithfully follows jagged brick hole edges instead of bridging across diagonal steps!
            float tolerance = far ? (damaged ? .024f : .122f) : .012f;
            Color32 revealTint = new Color32(163, 173, 180, weatherChart);
            Color32 mortarTint = new Color32(186, 184, 177, weatherChart);

            for (int i = 0; i < count; i++)
            {
                SpanRecord span = spans[i];
                if (!span.valid || span.box.size.y <= 0f) continue;

                bool hasJaggedFracture = !far && (span.fracturedMin || span.fracturedMax);
                if (!hasJaggedFracture)
                {
                    for (int j = i + 1; j < count; j++)
                    {
                        SpanRecord above = spans[j];
                        if (!above.valid || above.box.size.y <= 0f) continue;
                        if (above.box.min.y > span.box.max.y + .004f) break;
                        if (!far && (above.fracturedMin || above.fracturedMax)) continue;
                        if (Mathf.Abs(above.box.min.y - span.box.max.y) > .003f ||
                            Mathf.Abs(above.box.min[axis] - span.box.min[axis]) > tolerance ||
                            Mathf.Abs(above.box.max[axis] - span.box.max[axis]) > tolerance) continue;

                        span.box.Encapsulate(above.box);
                        if (above.wear > span.wear) span.wear = above.wear;
                        span.fracturedTop = above.fracturedTop;
                        above.valid = false;
                        spans[j] = above;
                    }
                }

                if (far)
                {
                    Box(span.box, 8, span.wear, revealTint, 7);
                    continue;
                }

                EmitSpanCaps(ref span, axis, revealTint, mortarTint);
            }
        }

        private void EmitSpanCaps(ref SpanRecord s, int axis, Color32 revealTint, Color32 mortarTint)
        {
            Bounds b = s.box;
            Vector3 x = Vector3.right * b.extents.x;
            Vector3 y = Vector3.up * b.extents.y;
            Vector3 z = Vector3.forward * b.extents.z;

            EmitCapFace(b.center + y, x, -z, Vector3.up, s.fracturedTop ? 9 : 8,
                s.fracturedTop ? Mathf.Max(s.wear, .55f) : s.wear, s.fracturedTop ? mortarTint : revealTint);
            EmitCapFace(b.center - y, -x, -z, Vector3.down, s.fracturedBottom ? 9 : 8,
                s.fracturedBottom ? Mathf.Max(s.wear, .55f) : s.wear, s.fracturedBottom ? mortarTint : revealTint);

            if (axis == 0)
            {
                EmitCapFace(b.center + x, -z, y, Vector3.right, s.fracturedMax ? 9 : 8,
                    s.fracturedMax ? Mathf.Max(s.wear, .65f) : s.wear, s.fracturedMax ? mortarTint : revealTint);
                EmitCapFace(b.center - x, z, y, Vector3.left, s.fracturedMin ? 9 : 8,
                    s.fracturedMin ? Mathf.Max(s.wear, .65f) : s.wear, s.fracturedMin ? mortarTint : revealTint);
            }
            else
            {
                EmitCapFace(b.center + z, x, y, Vector3.forward, s.fracturedMax ? 9 : 8,
                    s.fracturedMax ? Mathf.Max(s.wear, .65f) : s.wear, s.fracturedMax ? mortarTint : revealTint);
                EmitCapFace(b.center - z, -x, y, Vector3.back, s.fracturedMin ? 9 : 8,
                    s.fracturedMin ? Mathf.Max(s.wear, .65f) : s.wear, s.fracturedMin ? mortarTint : revealTint);
            }
        }

        private void EmitCapFace(Vector3 center, Vector3 u, Vector3 v, Vector3 normal, int mat, float wear, Color32 tint)
        {
            Vector2 size = new Vector2(u.magnitude * 2f, v.magnitude * 2f);
            if (mat == 8) size = Vector2.Scale(size, new Vector2(4f, 1f / .065f));
            else if (mat == 9) size = Vector2.Scale(size, new Vector2(3.2f, 3.2f));
            Face(center, u, v, normal, size, mat, wear, tint);
        }

        private void EmitBrokenConcreteSlab(Bounds b, float wear, Color32 tint, byte fracturedFaces, int seed)
        {
            Vector3 c = b.center;
            Vector3 x = Vector3.right * b.extents.x;
            Vector3 y = Vector3.up * b.extents.y;
            Vector3 z = Vector3.forward * b.extents.z;
            Color32 brokenConcrete = new Color32(172, 174, 175, tint.a);
            Color32 rebarTint = new Color32(96, 74, 62, 0);

            EmitSlabFace(c + x, -z, y, Vector3.right, (fracturedFaces & (1 << 0)) != 0, wear, tint, brokenConcrete, rebarTint, seed * 31 + 1);
            EmitSlabFace(c - x, z, y, Vector3.left, (fracturedFaces & (1 << 1)) != 0, wear, tint, brokenConcrete, rebarTint, seed * 31 + 2);
            Face(c + y, x, -z, Vector3.up, new Vector2(x.magnitude * 2f, z.magnitude * 2f), 1, wear, tint);
            Face(c - y, -x, -z, Vector3.down, new Vector2(x.magnitude * 2f, z.magnitude * 2f), 1, wear, tint);
            EmitSlabFace(c + z, x, y, Vector3.forward, (fracturedFaces & (1 << 4)) != 0, wear, tint, brokenConcrete, rebarTint, seed * 31 + 5);
            EmitSlabFace(c - z, -x, y, Vector3.back, (fracturedFaces & (1 << 5)) != 0, wear, tint, brokenConcrete, rebarTint, seed * 31 + 6);
        }

        private void EmitSlabFace(Vector3 faceCenter, Vector3 u, Vector3 v, Vector3 normal, bool fractured,
            float wear, Color32 intactTint, Color32 brokenTint, Color32 rebarTint, int hashSeed)
        {
            float width = u.magnitude * 2f;
            float height = v.magnitude * 2f;
            if (!fractured)
            {
                Face(faceCenter, u, v, normal, new Vector2(width, height), 1, wear, intactTint);
                return;
            }

            float brokenWear = Mathf.Max(wear, .72f);
            Face(faceCenter, u, v, normal, new Vector2(width * 2.4f, height * 2.4f), 9, brokenWear, brokenTint);

            if (width < .18f) return;
            int bars = Mathf.Clamp(Mathf.RoundToInt(width * 2.2f), 2, 4);
            Vector3 uDir = u.normalized;
            Vector3 vDir = v.normalized;
            for (int b = 0; b < bars; b++)
            {
                uint h = Hash((uint)(hashSeed * 197 + b * 73));
                float t = ((b + .3f + (h & 255) / 640f) / bars) * 2f - 1f;
                float vOff = (((h >> 8) & 255) / 255f - .5f) * Mathf.Min(height * .42f, .06f);
                float len = .13f + (((h >> 16) & 255) / 255f) * .19f;
                float droop = .03f + (((h >> 24) & 127) / 127f) * .065f;
                float yaw = ((((h >> 12) & 255) / 255f) - .5f) * .07f;

                Vector3 root = faceCenter + u * t + vDir * vOff;
                Vector3 mid = root + normal * (len * .48f) + uDir * (yaw * .4f) + Vector3.down * (droop * .32f);
                Vector3 tip = root + normal * len + uDir * yaw + Vector3.down * droop;
                EmitRodSegment(root, mid, .0085f, rebarTint);
                EmitRodSegment(mid, tip, .0075f, rebarTint);

                if ((b & 1) == 0)
                {
                    Bounds tooth = new Bounds(root + normal * .022f,
                        new Vector3(Mathf.Abs(normal.x) > .5f ? .055f : .11f, Mathf.Min(height * .72f, .09f), Mathf.Abs(normal.z) > .5f ? .055f : .11f));
                    Box(tooth, 9, brokenWear, brokenTint, 7);
                }
            }
        }

        private void EmitRodSegment(Vector3 a, Vector3 b, float radius, Color32 tint)
        {
            Vector3 dir = b - a;
            float len = dir.magnitude;
            if (len < .005f) return;
            Vector3 axis = dir / len;
            Vector3 side = Mathf.Abs(axis.y) < .9f ? Vector3.Cross(axis, Vector3.up).normalized : Vector3.Cross(axis, Vector3.right).normalized;
            Vector3 up = Vector3.Cross(side, axis).normalized;
            Vector3 halfAxis = axis * (len * .5f);
            Vector3 mid = (a + b) * .5f;
            Vector2 uvSize = new Vector2(len * 4f, radius * 16f);

            Face(mid + up * radius, halfAxis, side * radius, up, uvSize, 4, .4f, tint);
            Face(mid - up * radius, halfAxis, -side * radius, -up, uvSize, 4, .4f, tint);
            Face(mid + side * radius, -halfAxis, up * radius, side, uvSize, 4, .4f, tint);
            Face(mid - side * radius, halfAxis, up * radius, -side, uvSize, 4, .4f, tint);
        }

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        private void EnsureCapacity(int addVerts, int addIndices)
        {
            if (vCount + addVerts > vBuf.Length)
                Array.Resize(ref vBuf, Mathf.NextPowerOfTwo(vCount + addVerts));
            if (iCount + addIndices > iBuf.Length)
                Array.Resize(ref iBuf, Mathf.NextPowerOfTwo(iCount + addIndices));
        }

        private void PushVertex(Vector3 p, Vector3 normal, Vector2 uv, int material, float wear, Color32 tint)
        {
            vBuf[vCount++] = new RangeVertex
            {
                pos = p,
                normal = normal,
                tint = tint,
                uv = new Vector4(uv.x, uv.y, material, wear)
            };
        }

        private void Box(Bounds b, int material, float wear, Color32 tint, int faces)
        {
            Vector3 x = Vector3.right * b.extents.x;
            Vector3 y = Vector3.up * b.extents.y;
            Vector3 z = Vector3.forward * b.extents.z;
            if ((faces & 1) != 0) Pair(b.center, -z, y, x, material, wear, tint);
            if ((faces & 2) != 0) Pair(b.center, x, -z, y, material, wear, tint);
            if ((faces & 4) != 0) Pair(b.center, x, y, z, material, wear, tint);
        }

        private void Pair(Vector3 center, Vector3 u, Vector3 v, Vector3 n, int mat, float wear, Color32 tint)
        {
            Vector2 size = mat == 0 ? Vector2.one : new Vector2(u.magnitude * 2f, v.magnitude * 2f);
            if (mat == 8) size = Vector2.Scale(size, new Vector2(4f, 1f / .065f));
            else if (mat == 9) size = Vector2.Scale(size, new Vector2(3.2f, 3.2f));
            Vector3 normal = n.normalized;
            Face(center + n, u, v, normal, size, mat, wear, tint);
            Face(center - n, -u, v, -normal, size, mat, wear, tint);
        }

        private void Face(Vector3 c, Vector3 u, Vector3 v, Vector3 n, Vector2 size, int mat, float wear, Color32 tint)
        {
            EnsureCapacity(4, 6);
            int i = vCount;
            PushVertex(c - u - v, n, Vector2.zero, mat, wear, tint);
            PushVertex(c + u - v, n, new Vector2(size.x, 0f), mat, wear, tint);
            PushVertex(c + u + v, n, size, mat, wear, tint);
            PushVertex(c - u + v, n, new Vector2(0f, size.y), mat, wear, tint);
            iBuf[iCount++] = i;
            iBuf[iCount++] = i + 1;
            iBuf[iCount++] = i + 2;
            iBuf[iCount++] = i;
            iBuf[iCount++] = i + 2;
            iBuf[iCount++] = i + 3;
        }

        private void UploadMeshData(Mesh mesh, Bounds bounds)
        {
            mesh.Clear();
            if (vCount == 0)
            {
                mesh.bounds = bounds;
                return;
            }
            var dataArray = Mesh.AllocateWritableMeshData(1);
            var data = dataArray[0];
            data.SetVertexBufferParams(vCount, Layout);
            var dstVerts = data.GetVertexData<RangeVertex>();
            NativeArray<RangeVertex>.Copy(vBuf, 0, dstVerts, 0, vCount);

            bool use32 = vCount > 65535;
            data.SetIndexBufferParams(iCount, use32 ? IndexFormat.UInt32 : IndexFormat.UInt16);
            if (use32)
            {
                var dstIdx = data.GetIndexData<int>();
                NativeArray<int>.Copy(iBuf, 0, dstIdx, 0, iCount);
            }
            else
            {
                var dstIdx = data.GetIndexData<ushort>();
                for (int i = 0; i < iCount; i++) dstIdx[i] = (ushort)iBuf[i];
            }

            data.subMeshCount = 1;
            var sub = new SubMeshDescriptor(0, iCount, MeshTopology.Triangles)
            {
                bounds = bounds,
                vertexCount = vCount
            };
            data.SetSubMesh(0, sub, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            Mesh.ApplyAndDisposeWritableMeshData(dataArray, mesh,
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            mesh.bounds = bounds;
        }
    }
}
