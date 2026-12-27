using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
    // One persistent indexed GPU draw per damaged house, plus a low-poly talus mound
    // for deep rubble heaps. Geometry is append-only (24 bytes/part vs 64 bytes),
    // interior chunk faces are stripped from the index stream, and only active poses upload.
    internal sealed class RubbleBatch : IDisposable
    {
        public const uint PoseFlagBuried = 1u << 16;
        public const uint PoseFlagSmall = 1u << 17;
        public const uint PoseFlagSettled = 1u << 18;

        // 24-byte packed box record shared with RangeGeometry.hlsl.
        [StructLayout(LayoutKind.Sequential)]
        private struct PackedBox
        {
            public uint offsetXY;
            public uint offsetZ_sizeX;
            public uint sizeYZ;
            public uint color;
            public uint group;
            public uint meta; // 0..5: visibleFaces, 6..9: mat, 10..15: fractureFaces, 16..23: wear
        }

        // 24-byte packed detail vertex record shared with RangeGeometry.hlsl.
        [StructLayout(LayoutKind.Sequential)]
        private struct PackedDetail
        {
            public uint offsetXY;
            public uint offsetZ_normX;
            public uint normYZ;
            public uint uvXY;
            public uint color;
            public uint groupAndMeta; // 0..21: group, 22..25: mat, 26..31: wear6
        }

        // 32-byte packed pose record shared with RangeGeometry.hlsl & RangeRubbleCull.compute.
        [StructLayout(LayoutKind.Sequential)]
        internal struct PackedPose
        {
            public Vector3 position;
            public uint rotXY;
            public uint rotZW;
            public uint pivotXY;
            public uint pivotZ_radius;
            public uint flagsAndGround;
        }

        private sealed class AppendStream<T> : IDisposable where T : struct
        {
            public readonly List<T> items = new List<T>(256);
            public GraphicsBuffer Buffer { get; private set; }
            private int uploaded;

            public bool Upload(MaterialPropertyBlock properties, string name)
            {
                if (items.Count == 0) return false;
                bool reallocated = false;
                if (Buffer == null || Buffer.count < items.Count)
                {
                    Buffer?.Dispose();
                    Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        Mathf.NextPowerOfTwo(Mathf.Max(32, items.Count)), Marshal.SizeOf<T>());
                    properties.SetBuffer(name, Buffer);
                    uploaded = 0;
                    reallocated = true;
                }
                if (items.Count > uploaded)
                {
                    Buffer.SetData(items, uploaded, uploaded, items.Count - uploaded);
                    uploaded = items.Count;
                }
                return reallocated;
            }

            public void Dispose()
            {
                Buffer?.Dispose();
                Buffer = null;
            }
        }

        private readonly AppendStream<PackedBox> boxes = new AppendStream<PackedBox>();
        private readonly AppendStream<uint> visibleFaces = new AppendStream<uint>();
        private readonly AppendStream<PackedDetail> details = new AppendStream<PackedDetail>();
        private readonly List<PackedPose> poses = new List<PackedPose>(256);
        private readonly List<float> poseRadii = new List<float>(256);
        private readonly List<uint> poseFlags = new List<uint>(256);

        private GraphicsBuffer poseBuffer;
        private GraphicsBuffer poseVisBuffer;
        private int totalVertexCount;
        private bool geometryDirty;
        private bool posesDirty;
        private int minDirtyPose = int.MaxValue;
        private int maxDirtyPose = -1;

        private readonly ComputeShader cullShader;
        private readonly int clearKernel;
        private readonly int cullKernel;
        private readonly bool canGpuCull;
        private readonly Plane[] frustumPlanes = new Plane[6];
        private readonly Vector4[] cullPlanes = new Vector4[6];

        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private RenderParams render;
        private Bounds bounds;
        private readonly float groundY;

        // Low-poly procedural talus mound filling the core of deep settled rubble heaps.
        private readonly GameObject moundObj;
        private readonly MeshFilter moundFilter;
        private readonly MeshRenderer moundRenderer;
        private Mesh moundMesh;
        private readonly Dictionary<Vector2Int, float> moundHeights = new Dictionary<Vector2Int, float>();
        private bool moundDirty;

        public int Parts { get; private set; }
        public int Bricks { get; private set; }
        public int Plates { get; private set; }
        public int CulledFaces { get; private set; }
        public int BuriedGroups { get; private set; }

        public RubbleBatch(Transform root, Material rubbleMat, Material houseMat, ComputeShader cullCompute,
            Vector3 origin, float groundY, Vector4 weather)
        {
            this.groundY = groundY;
            bounds = new Bounds(origin, Vector3.one * 6f);
            properties.SetVector("_Weather", weather);
            properties.SetFloat("_GroundY", groundY);
            properties.SetFloat("_ImpactCount", 0f);
            properties.SetFloat("_UseGpuCull", 0f);
            render = new RenderParams(rubbleMat)
            {
                matProps = properties,
                shadowCastingMode = ShadowCastingMode.On,
                receiveShadows = true
            };

            cullShader = cullCompute;
            canGpuCull = cullShader != null && SystemInfo.supportsComputeShaders;
            if (canGpuCull)
            {
                clearKernel = cullShader.FindKernel("ClearVisBits");
                cullKernel = cullShader.FindKernel("CullPoses");
            }

            moundObj = new GameObject("Rubble talus mound");
            moundObj.transform.SetParent(root, false);
            moundFilter = moundObj.AddComponent<MeshFilter>();
            moundRenderer = moundObj.AddComponent<MeshRenderer>();
            moundRenderer.sharedMaterial = houseMat;
            var moundProps = new MaterialPropertyBlock();
            moundProps.SetVector("_Weather", weather);
            moundRenderer.SetPropertyBlock(moundProps);
            moundRenderer.enabled = false;
        }

        public void SyncImpacts(Vector4[] spheres, Vector4[] meta, int count)
        {
            properties.SetFloat("_ImpactCount", count);
            if (count > 0)
            {
                properties.SetVectorArray("_Impacts", spheres);
                properties.SetVectorArray("_ImpactMeta", meta);
            }
        }

        public int AddGroup(Vector3 pivot, float boundingRadius)
        {
            int idx = poses.Count;
            uint flags = boundingRadius < .175f ? PoseFlagSmall : 0u;
            poses.Add(new PackedPose
            {
                position = pivot,
                rotXY = PackSnorm16x2(0f, 0f),
                rotZW = PackSnorm16x2(0f, 1f),
                pivotXY = PackHalf2(pivot.x, pivot.y),
                pivotZ_radius = PackHalf2(pivot.z, boundingRadius),
                flagsAndGround = PackHalf(1f) | flags
            });
            poseRadii.Add(boundingRadius);
            poseFlags.Add(flags);
            MarkPoseDirty(idx);
            return idx;
        }

        public void SetPose(int group, Vector3 position, Quaternion rotation, bool settled = false, byte dust = 0)
        {
            Quaternion q = NormalizeSafe(rotation);
            PackedPose pose = poses[group];
            pose.position = position;
            pose.rotXY = PackSnorm16x2(q.x, q.y);
            pose.rotZW = PackSnorm16x2(q.z, q.w);

            uint flags = poseFlags[group];
            if (settled) flags |= PoseFlagSettled;
            else flags &= ~(PoseFlagSettled | PoseFlagBuried);
            poseFlags[group] = flags;

            float hAboveGround = Mathf.Max(0f, position.y - groundY);
            pose.flagsAndGround = PackHalf(hAboveGround) | (flags & 0x00FF0000u) | ((uint)dust << 24);
            poses[group] = pose;
            bounds.Encapsulate(position);
            MarkPoseDirty(group);
        }

        public void SetBuried(int group, bool buried)
        {
            uint flags = poseFlags[group];
            bool wasBuried = (flags & PoseFlagBuried) != 0;
            if (wasBuried == buried) return;
            if (buried) { flags |= PoseFlagBuried; BuriedGroups++; }
            else { flags &= ~PoseFlagBuried; BuriedGroups = Mathf.Max(0, BuriedGroups - 1); }
            poseFlags[group] = flags;

            PackedPose pose = poses[group];
            pose.flagsAndGround = (pose.flagsAndGround & 0xFF00FFFFu) | (flags & 0x00FF0000u);
            poses[group] = pose;
            MarkPoseDirty(group);
        }

        public void RecordMoundDeposit(Vector3 worldPos, float pileTopY, float radius)
        {
            float depth = pileTopY - groundY;
            if (depth < .26f) return;
            int cx = Mathf.RoundToInt(worldPos.x * 1.5f);
            int cz = Mathf.RoundToInt(worldPos.z * 1.5f);
            var key = new Vector2Int(cx, cz);
            float moundH = Mathf.Min(depth * .62f, 1.35f);
            if (!moundHeights.TryGetValue(key, out float prev) || moundH > prev + .04f)
            {
                moundHeights[key] = moundH;
                if (moundHeights.Count >= 6) moundDirty = true;
            }
        }

        private void MarkPoseDirty(int group)
        {
            if (group < minDirtyPose) minDirtyPose = group;
            if (group > maxDirtyPose) maxDirtyPose = group;
            posesDirty = true;
        }

        public void AddPart(RangeModel model, int index, int group, Vector3 pivot, byte visibleFaceMask = 63,
            byte fractureFaceMask = 0, byte wearByte = 0)
        {
            ref var part = ref model.parts[index];
            uint packedColor = PackColor(part.tint);

            if (part.material == 5)
            {
                // Shatter glass panes into sharp glittering triangular shards instead of intact boxes!
                EmitGlassShards(part.box, pivot, group, packedColor, index);
            }
            else if (part.material == 6 && part.vertexCount == 0)
            {
                // Split timber/fittings into jagged elongated wood splinters!
                EmitWoodSplinters(part.box, pivot, group, packedColor, index);
            }
            else if (part.vertexCount == 0)
            {
                EmitBox(part.box.center - pivot, part.box.size, group, packedColor,
                    part.material, visibleFaceMask == 0 ? (byte)63 : visibleFaceMask, fractureFaceMask, wearByte);

                // Protrude bent steel rebar stubs from detached concrete slabs!
                if (part.material == 1)
                    EmitDetachedSlabRebar(part.box, pivot, group, fractureFaceMask, index);
            }
            else
            {
                int mat = part.material == 0 ? 7 : part.material;
                for (int j = part.firstVertex; j < part.firstVertex + part.vertexCount; j += 3)
                {
                    Vector3 normal = Vector3.Cross(model.points[j + 1] - model.points[j],
                        model.points[j + 2] - model.points[j]).normalized;
                    for (int k = j; k < j + 3; k++)
                        EmitDetailVertex(model.points[k] - pivot, normal, model.uv[k], group, packedColor, mat, wearByte);
                }
            }

            Parts++;
            if (part.brickId != 0) Bricks++;
            if (part.material == 1 || part.material == 2 || part.material == 3) Plates++;
            geometryDirty = true;
        }

        private void EmitBox(Vector3 offset, Vector3 size, int group, uint packedColor, int material,
            byte visibleFacesMask, byte fractureFaces, byte wearByte)
        {
            int boxIdx = boxes.items.Count;
            uint meta = (uint)(visibleFacesMask & 63)
                | ((uint)(material & 15) << 6)
                | ((uint)(fractureFaces & 63) << 10)
                | ((uint)wearByte << 16);

            boxes.items.Add(new PackedBox
            {
                offsetXY = PackHalf2(offset.x, offset.y),
                offsetZ_sizeX = PackHalf2(offset.z, size.x),
                sizeYZ = PackHalf2(size.y, size.z),
                color = packedColor,
                group = (uint)group,
                meta = meta
            });

            // Append only visible exterior faces (4 bytes per face — 6x smaller than uint32[6] index buffers,
            // and 0 vertex shader threads wasted on hidden interior brick faces!).
            for (int f = 0; f < 6; f++)
            {
                if ((visibleFacesMask & (1 << f)) == 0)
                {
                    CulledFaces++;
                    continue;
                }
                visibleFaces.items.Add(((uint)boxIdx << 3) | (uint)f);
            }
        }

        private void EmitDetailVertex(Vector3 offset, Vector3 normal, Vector2 uv, int group, uint packedColor,
            int material, byte wearByte)
        {
            uint wear6 = (uint)(wearByte >> 2) & 63u;
            uint groupAndMeta = ((uint)group & 0x3FFFFFu) | ((uint)(material & 15) << 22) | (wear6 << 26);
            details.items.Add(new PackedDetail
            {
                offsetXY = PackHalf2(offset.x, offset.y),
                offsetZ_normX = PackHalf2(offset.z, normal.x),
                normYZ = PackHalf2(normal.y, normal.z),
                uvXY = PackHalf2(uv.x, uv.y),
                color = packedColor,
                groupAndMeta = groupAndMeta
            });
        }

        private void EmitDetailTri(Vector3 a, Vector3 b, Vector3 c, Vector2 uvA, Vector2 uvB, Vector2 uvC,
            int group, uint packedColor, int mat, bool doubleSided = false)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.magnitude;
            n = len > 1e-6f ? n / len : Vector3.up;
            EmitDetailVertex(a, n, uvA, group, packedColor, mat, 0);
            EmitDetailVertex(b, n, uvB, group, packedColor, mat, 0);
            EmitDetailVertex(c, n, uvC, group, packedColor, mat, 0);
            if (doubleSided)
            {
                EmitDetailVertex(a, -n, uvA, group, packedColor, mat, 0);
                EmitDetailVertex(c, -n, uvC, group, packedColor, mat, 0);
                EmitDetailVertex(b, -n, uvB, group, packedColor, mat, 0);
            }
        }

        private void EmitGlassShards(Bounds box, Vector3 pivot, int group, uint packedColor, int seed)
        {
            Vector3 center = box.center - pivot;
            Vector3 ext = box.extents;
            // Determine the thin normal axis of the window pane.
            Vector3 u, v;
            if (ext.x <= ext.y && ext.x <= ext.z) { u = Vector3.forward * ext.z; v = Vector3.up * ext.y; }
            else if (ext.z <= ext.x && ext.z <= ext.y) { u = Vector3.right * ext.x; v = Vector3.up * ext.y; }
            else { u = Vector3.right * ext.x; v = Vector3.forward * ext.z; }

            uint h = Hash((uint)(seed * 313 + 17));
            Vector3 hub = center + u * (((h & 255) / 255f - .5f) * .55f) + v * ((((h >> 8) & 255) / 255f - .5f) * .55f);
            Vector2 hubUv = new Vector2(.5f, .5f);

            // Radial fan of 6 irregular sharp triangular shards with slight out-of-plane twist
            Vector3 p0 = center - u - v, p1 = center + v * -.2f - u, p2 = center - u + v;
            Vector3 p3 = center + u * .15f + v, p4 = center + u + v, p5 = center + u - v;
            Vector3 n = Vector3.Cross(u, v).normalized * .006f;

            EmitDetailTri(hub, p0, p1 + n, hubUv, new Vector2(0f, 0f), new Vector2(0f, .4f), group, packedColor, 5, true);
            EmitDetailTri(hub - n, p1, p2, hubUv, new Vector2(0f, .4f), new Vector2(0f, 1f), group, packedColor, 5, true);
            EmitDetailTri(hub, p2 + n, p3, hubUv, new Vector2(0f, 1f), new Vector2(.58f, 1f), group, packedColor, 5, true);
            EmitDetailTri(hub + n, p3, p4 - n, hubUv, new Vector2(.58f, 1f), new Vector2(1f, 1f), group, packedColor, 5, true);
            EmitDetailTri(hub, p4, p5 + n, hubUv, new Vector2(1f, 1f), new Vector2(1f, 0f), group, packedColor, 5, true);
            EmitDetailTri(hub - n, p5, p0, hubUv, new Vector2(1f, 0f), new Vector2(0f, 0f), group, packedColor, 5, true);
        }

        private void EmitWoodSplinters(Bounds box, Vector3 pivot, int group, uint packedColor, int seed)
        {
            Vector3 center = box.center - pivot;
            Vector3 size = box.size;
            int longAxis = size.x >= size.y && size.x >= size.z ? 0 : (size.y >= size.z ? 1 : 2);
            int splitAxis = longAxis == 0 ? (size.y >= size.z ? 1 : 2) : 0;
            int count = 3;
            for (int i = 0; i < count; i++)
            {
                uint h = Hash((uint)(seed * 97 + i * 53));
                Vector3 subSize = size;
                subSize[splitAxis] = size[splitAxis] * (.28f + ((h & 63) / 63f) * .16f);
                subSize[longAxis] = size[longAxis] * (.72f + (((h >> 6) & 63) / 63f) * .34f);
                Vector3 subOff = center;
                subOff[splitAxis] += ((i - 1f) * .33f) * size[splitAxis];
                subOff[longAxis] += ((((h >> 12) & 63) / 63f) - .5f) * size[longAxis] * .22f;
                EmitBox(subOff, subSize, group, packedColor, 6, 63, 0, 140);
            }
        }

        private void EmitDetachedSlabRebar(Bounds box, Vector3 pivot, int group, byte fractureMask, int seed)
        {
            byte horizMask = (byte)(fractureMask & ((1 << 0) | (1 << 1) | (1 << 4) | (1 << 5)));
            if (horizMask == 0) horizMask = (byte)((1 << (seed & 1)) | (1 << (4 + ((seed >> 1) & 1))));
            uint steelColor = PackColor(new Color32(94, 73, 60, 0));
            Vector3 center = box.center - pivot;
            Vector3 ext = box.extents;

            for (int face = 0; face < 6; face++)
            {
                if (face == 2 || face == 3 || (horizMask & (1 << face)) == 0) continue;
                Vector3 dir = face == 0 ? Vector3.right : face == 1 ? Vector3.left : face == 4 ? Vector3.forward : Vector3.back;
                Vector3 tangent = Mathf.Abs(dir.x) > .5f ? Vector3.forward : Vector3.right;
                float faceSpan = Mathf.Abs(dir.x) > .5f ? ext.z : ext.x;
                float faceDist = Mathf.Abs(dir.x) > .5f ? ext.x : ext.z;
                if (faceSpan < .12f) continue;

                for (int b = 0; b < 2; b++)
                {
                    uint h = Hash((uint)(seed * 151 + face * 37 + b * 19));
                    float lateral = ((b == 0 ? -.48f : .48f) + (((h & 63) / 63f) - .5f) * .25f) * faceSpan;
                    float rodLen = .11f + (((h >> 8) & 127) / 127f) * .16f;
                    Vector3 rodPos = center + dir * (faceDist + rodLen * .46f) + tangent * lateral;
                    Vector3 rodSize = new Vector3(
                        Mathf.Abs(dir.x) > .5f ? rodLen : .016f,
                        .016f,
                        Mathf.Abs(dir.z) > .5f ? rodLen : .016f);
                    EmitBox(rodPos, rodSize, group, steelColor, 4, 63, 0, 120);
                }
            }
        }

        public void Draw(Camera cam, Vector3 sunDir)
        {
            if (geometryDirty)
            {
                EnsureNonEmptyBuffer(boxes, "_Boxes", Marshal.SizeOf<PackedBox>(), ref dummyBoxes);
                EnsureNonEmptyBuffer(visibleFaces, "_VisibleFaces", sizeof(uint), ref dummyFaces);
                EnsureNonEmptyBuffer(details, "_Details", Marshal.SizeOf<PackedDetail>(), ref dummyDetails);
                int faceVerts = visibleFaces.items.Count * 6;
                totalVertexCount = faceVerts + details.items.Count;
                properties.SetFloat("_FaceVertices", faceVerts);
                geometryDirty = false;
            }

            UploadPoses();
            if (moundDirty) UpdateTalusMoundMesh();
            if (totalVertexCount == 0 || poses.Count == 0) return;

            DispatchGpuPoseCulling(cam, sunDir);
            Graphics.RenderPrimitives(render, MeshTopology.Triangles, totalVertexCount);
        }

        private void UploadPoses()
        {
            if (poses.Count == 0) return;
            if (poseBuffer == null || poseBuffer.count < poses.Count)
            {
                poseBuffer?.Dispose();
                poseVisBuffer?.Dispose();
                int cap = Mathf.NextPowerOfTwo(Mathf.Max(64, poses.Count));
                poseBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, Marshal.SizeOf<PackedPose>());
                int visWords = Mathf.Max(2, (cap + 31) >> 5);
                poseVisBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, visWords, sizeof(uint));
                properties.SetBuffer("_Poses", poseBuffer);
                properties.SetBuffer("_PoseVisBits", poseVisBuffer);
                poseBuffer.SetData(poses, 0, 0, poses.Count);
                posesDirty = false;
                minDirtyPose = int.MaxValue;
                maxDirtyPose = -1;
            }
            else if (posesDirty && minDirtyPose <= maxDirtyPose)
            {
                int start = Mathf.Clamp(minDirtyPose, 0, poses.Count - 1);
                int end = Mathf.Clamp(maxDirtyPose, start, poses.Count - 1);
                poseBuffer.SetData(poses, start, start, end - start + 1);
                posesDirty = false;
                minDirtyPose = int.MaxValue;
                maxDirtyPose = -1;
            }

            Bounds expanded = bounds;
            expanded.Expand(6f);
            render.worldBounds = expanded;
        }

        private void DispatchGpuPoseCulling(Camera cam, Vector3 sunDir)
        {
            if (!canGpuCull || cam == null || poses.Count == 0 || poseBuffer == null || poseVisBuffer == null)
            {
                properties.SetFloat("_UseGpuCull", 0f);
                return;
            }

            GeometryUtility.CalculateFrustumPlanes(cam, frustumPlanes);
            Vector3 toLight = sunDir.sqrMagnitude > 1e-4f ? -sunDir.normalized : new Vector3(.4f, .78f, .47f).normalized;
            for (int i = 0; i < 6; i++)
            {
                Vector3 n = frustumPlanes[i].normal;
                float d = frustumPlanes[i].distance;
                float lightProj = Vector3.Dot(n, toLight);
                // Extrude frustum planes toward the sun so off-screen shadow-casting rubble remains visible.
                if (lightProj < 0f) d -= lightProj * 18f;
                d += 2.5f;
                cullPlanes[i] = new Vector4(n.x, n.y, n.z, d);
            }

            int visWords = poseVisBuffer.count;
            cullShader.SetInt("_PoseCount", poses.Count);
            cullShader.SetInt("_VisWordCount", visWords);
            cullShader.SetVectorArray("_FrustumPlanes", cullPlanes);
            cullShader.SetBuffer(clearKernel, "_PoseVisBitsRW", poseVisBuffer);
            cullShader.Dispatch(clearKernel, Mathf.CeilToInt(visWords / 64f), 1, 1);

            cullShader.SetBuffer(cullKernel, "_PosesRO", poseBuffer);
            cullShader.SetBuffer(cullKernel, "_PoseVisBitsRW", poseVisBuffer);
            cullShader.Dispatch(cullKernel, Mathf.CeilToInt(poses.Count / 64f), 1, 1);

            properties.SetBuffer("_PoseVisBits", poseVisBuffer);
            properties.SetFloat("_UseGpuCull", 1f);
        }

        private void UpdateTalusMoundMesh()
        {
            moundDirty = false;
            // Strictly keep the core mesh recessed >= 0.28m inside deep interior heaps (never poking out on slopes),
            // so the visible rubble surface consists 100% of individually textured bricks and concrete slabs.
            if (moundHeights.Count < 16)
            {
                moundRenderer.enabled = false;
                return;
            }

            const float cellStep = 1f / 1.5f;
            var verts = new List<Vector3>(128);
            var norms = new List<Vector3>(128);
            var uvs = new List<Vector4>(128);
            var cols = new List<Color32>(128);
            var tris = new List<int>(192);
            var tint = new Color32(204, 204, 204, 0);

            foreach (var kv in moundHeights)
            {
                Vector2Int k = kv.Key;
                float h00 = RecessedCoreHeight(k.x, k.y);
                float h10 = RecessedCoreHeight(k.x + 1, k.y);
                float h11 = RecessedCoreHeight(k.x + 1, k.y + 1);
                float h01 = RecessedCoreHeight(k.x, k.y + 1);
                if (h00 <= .02f && h10 <= .02f && h11 <= .02f && h01 <= .02f) continue;

                float x0 = k.x * cellStep, x1 = (k.x + 1) * cellStep;
                float z0 = k.y * cellStep, z1 = (k.y + 1) * cellStep;
                Vector3 p00 = new Vector3(x0, h00, z0);
                Vector3 p10 = new Vector3(x1, h10, z0);
                Vector3 p11 = new Vector3(x1, h11, z1);
                Vector3 p01 = new Vector3(x0, h01, z1);
                Vector3 n = Vector3.Cross(p01 - p00, p10 - p00).normalized;
                if (n.y < .1f) n = Vector3.up;

                int baseIdx = verts.Count;
                verts.Add(p00); verts.Add(p01); verts.Add(p11); verts.Add(p10);
                norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
                uvs.Add(new Vector4(x0 * 3.2f, z0 * 3.2f, 9f, 0f));
                uvs.Add(new Vector4(x0 * 3.2f, z1 * 3.2f, 9f, 0f));
                uvs.Add(new Vector4(x1 * 3.2f, z1 * 3.2f, 9f, 0f));
                uvs.Add(new Vector4(x1 * 3.2f, z0 * 3.2f, 9f, 0f));
                cols.Add(tint); cols.Add(tint); cols.Add(tint); cols.Add(tint);
                tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }

            if (tris.Count == 0)
            {
                moundRenderer.enabled = false;
                return;
            }

            moundObj.transform.SetPositionAndRotation(new Vector3(0f, groundY, 0f), Quaternion.identity);
            moundMesh ??= new Mesh { name = "Rubble core mound" };
            moundMesh.Clear();
            moundMesh.SetVertices(verts);
            moundMesh.SetNormals(norms);
            moundMesh.SetColors(cols);
            moundMesh.SetUVs(0, uvs);
            moundMesh.SetTriangles(tris, 0);
            moundMesh.RecalculateBounds();
            moundFilter.sharedMesh = moundMesh;
            moundRenderer.enabled = true;
        }

        private float RecessedCoreHeight(int gx, int gz)
        {
            if (!moundHeights.TryGetValue(new Vector2Int(gx - 1, gz - 1), out float a) ||
                !moundHeights.TryGetValue(new Vector2Int(gx, gz - 1), out float b) ||
                !moundHeights.TryGetValue(new Vector2Int(gx - 1, gz), out float c) ||
                !moundHeights.TryGetValue(new Vector2Int(gx, gz), out float d))
                return 0f;
            float minH = Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d));
            return Mathf.Max(0f, minH - .28f);
        }

        private GraphicsBuffer dummyBoxes, dummyFaces, dummyDetails;
        private void EnsureNonEmptyBuffer<T>(AppendStream<T> stream, string propName, int stride, ref GraphicsBuffer dummy) where T : struct
        {
            if (stream.items.Count > 0)
            {
                stream.Upload(properties, propName);
                return;
            }
            if (dummy == null)
            {
                dummy = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, stride);
                properties.SetBuffer(propName, dummy);
            }
        }

        private static Quaternion NormalizeSafe(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
        }

        private static uint PackHalf(float v) => Mathf.FloatToHalf(v);
        private static uint PackHalf2(float x, float y) => (uint)Mathf.FloatToHalf(x) | ((uint)Mathf.FloatToHalf(y) << 16);

        private static uint PackSnorm16x2(float x, float y)
        {
            int ix = Mathf.Clamp(Mathf.RoundToInt(x * 32767f), -32767, 32767);
            int iy = Mathf.Clamp(Mathf.RoundToInt(y * 32767f), -32767, 32767);
            return ((uint)(ushort)(short)ix) | ((uint)(ushort)(short)iy << 16);
        }

        private static uint PackColor(Color32 c) =>
            c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24);

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        public void Dispose()
        {
            boxes.Dispose();
            visibleFaces.Dispose();
            details.Dispose();
            dummyBoxes?.Dispose();
            dummyFaces?.Dispose();
            dummyDetails?.Dispose();
            poseBuffer?.Dispose();
            poseVisBuffer?.Dispose();
            if (moundMesh != null) Object.Destroy(moundMesh);
            if (moundObj != null) Object.Destroy(moundObj);
        }
    }
}
