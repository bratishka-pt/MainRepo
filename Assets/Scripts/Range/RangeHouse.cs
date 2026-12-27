using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace ColonyPrototype.Range
{
    internal sealed class RangeHouse : IDisposable
    {
        private const int MaxImpacts = 16;

        private struct TrickleSource
        {
            public Vector3 worldPos;
            public float remaining, nextEmit;
        }

        private sealed class Surface
        {
            public readonly MeshFilter view;
            public readonly MeshRenderer renderer;
            public readonly MeshCollider collider;
            public Mesh near, far;
            public bool owned;

            public Surface(GameObject obj, Material material, Mesh near, Mesh far, MaterialPropertyBlock properties)
            {
                view = obj.AddComponent<MeshFilter>();
                renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.SetPropertyBlock(properties);
                collider = obj.AddComponent<MeshCollider>();
                this.near = near;
                this.far = far;
                collider.sharedMesh = far;
                view.sharedMesh = near;
            }

            public void SetActive(bool active)
            {
                renderer.enabled = active && view.sharedMesh != null && view.sharedMesh.vertexCount > 0;
                collider.enabled = active && collider.sharedMesh != null && collider.sharedMesh.vertexCount > 0;
            }

            public void ApplyProperties(MaterialPropertyBlock properties) => renderer.SetPropertyBlock(properties);

            public void Release()
            {
                if (!owned) return;
                Object.Destroy(near);
                Object.Destroy(far);
            }
        }

        public readonly Bounds footprint;
        public readonly Transform root;
        public readonly Vector4 weather;
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        public int Lost { get; private set; }
        public int ActiveRenderers => (surfaces == null || recombined) ? (intact.renderer.enabled ? 1 : 0) : CountEnabledSections();

        private readonly RangeModel model;
        private readonly Material material;
        private readonly Surface intact;
        private Surface[] surfaces;
        private Mesh combinedNear, combinedFar;
        private bool recombined;
        private float idleTime;

        private bool[] gone, dirty, wearDirty;
        private byte[] wear;

        // Per-house mutable 2-KB 3D voxel occupancy grid + per-shot barrier cache.
        private ushort[] voxelCounts;
        private uint[] solidBits;
        private static readonly sbyte[] VoxelBarrierCache = new sbyte[RangeModel.VoxelTotal];

        // Shader ring buffer of local 3D impact spheres for procedural cracks, scorch & metal dents.
        private readonly Vector4[] impactSpheres = new Vector4[MaxImpacts];
        private readonly Vector4[] impactMeta = new Vector4[MaxImpacts];
        private int impactCount, impactCursor;

        // Overhanging broken masonry lintels that drip mortar dust for a few seconds after a blast.
        private readonly List<TrickleSource> trickles = new List<TrickleSource>(12);
        private bool distant;

        public RangeHouse(Transform parent, RangeModel model, Material material, Vector3 position, Quaternion rotation)
        {
            this.model = model;
            this.material = material;
            root = new GameObject("HM10").transform;
            root.SetParent(parent, false);
            root.SetPositionAndRotation(position, rotation);
            footprint = Footprint(model, position, rotation);

            int seed = Mathf.RoundToInt(position.x * 2f) * 73856093 ^ Mathf.RoundToInt(position.z * 2f) * 19349663;
            var random = new System.Random(seed ^ 0x5EED);
            weather = seed == 0 ? new Vector4(1f, 0f, 0f, 1f) :
                new Vector4(.84f + .3f * (float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble(), random.Next(2) == 0 ? 1f : -1f);
            properties.SetVector("_Weather", weather);
            properties.SetFloat("_ImpactCount", 0f);
            intact = new Surface(root.gameObject, material, model.near, model.far, properties);
        }

        public Vector4[] ImpactSpheres => impactSpheres;
        public Vector4[] ImpactMeta => impactMeta;
        public int ImpactCount => impactCount;

        private int CountEnabledSections()
        {
            int c = 0;
            for (int i = 0; i < surfaces.Length; i++)
                if (surfaces[i].renderer.enabled) c++;
            return c;
        }

        public static Bounds Footprint(RangeModel model, Vector3 pos, Quaternion rot)
        {
            Vector3 size = rot * model.bounds.size;
            return new Bounds(pos + rot * model.bounds.center,
                new Vector3(Mathf.Abs(size.x), size.y, Mathf.Abs(size.z)) + new Vector3(.3f, 0f, .3f));
        }

        public bool ContainsHorizontalPoint(Vector3 worldPos, float padding = .05f)
        {
            Vector3 local = root.InverseTransformPoint(worldPos);
            Bounds b = model.bounds;
            return local.x >= b.min.x - padding && local.x <= b.max.x + padding &&
                   local.z >= b.min.z - padding && local.z <= b.max.z + padding &&
                   local.y >= b.min.y - .1f && local.y <= b.max.y;
        }

        public bool IsSolidAtWorld(Vector3 worldPos)
        {
            Vector3 local = root.InverseTransformPoint(worldPos);
            Bounds b = model.bounds;
            if (!b.Contains(local)) return false;
            int cell = model.WorldToVoxelCoord(local, out _, out _, out _);
            uint[] bits = solidBits ?? model.templateSolidBits;
            return (bits[cell >> 5] & (1u << (cell & 31))) != 0;
        }

        public void UpdateLOD(Vector3 camera)
        {
            bool far = footprint.SqrDistance(camera) > (distant ? 32f * 32f : 36f * 36f);
            if (far == distant) return;
            distant = far;
            if (surfaces == null)
                intact.view.sharedMesh = distant ? model.far : model.near;
            else if (recombined)
                intact.view.sharedMesh = distant ? combinedFar : combinedNear;
            else
                foreach (var s in surfaces) s.view.sharedMesh = distant ? s.far : s.near;
        }

        public void Step(float dt, Vector3 cameraPos, RangeDebris debris)
        {
            UpdateLOD(cameraPos);

            for (int i = trickles.Count - 1; i >= 0; i--)
            {
                TrickleSource t = trickles[i];
                t.remaining -= dt;
                t.nextEmit -= dt;
                if (t.nextEmit <= 0f && debris != null)
                {
                    debris.EmitTrickle(t.worldPos);
                    t.nextEmit = Random.Range(.09f, .22f);
                }
                if (t.remaining <= 0f)
                {
                    trickles[i] = trickles[trickles.Count - 1];
                    trickles.RemoveAt(trickles.Count - 1);
                }
                else trickles[i] = t;
            }

            if (surfaces != null && !recombined)
            {
                idleTime += dt;
                if (idleTime >= 1.5f) RecombineColdSections();
            }
        }

        private void Split()
        {
            intact.renderer.enabled = false;
            intact.collider.enabled = false;
            surfaces = new Surface[model.sections.Length];
            for (int i = 0; i < surfaces.Length; i++)
            {
                var obj = new GameObject("Section");
                obj.transform.SetParent(root, false);
                var section = model.sections[i];
                surfaces[i] = new Surface(obj, material, section.near, section.far, properties);
                if (distant) surfaces[i].view.sharedMesh = section.far;
            }
            recombined = false;
        }

        private void WakeSplitSections()
        {
            if (!recombined || surfaces == null) return;
            intact.renderer.enabled = false;
            intact.collider.enabled = false;
            for (int i = 0; i < surfaces.Length; i++)
                surfaces[i].SetActive(true);
            recombined = false;
        }

        private void RecombineColdSections()
        {
            int validNear = 0, validFar = 0;
            for (int i = 0; i < surfaces.Length; i++)
            {
                if (surfaces[i].near != null && surfaces[i].near.vertexCount > 0) validNear++;
                if (surfaces[i].far != null && surfaces[i].far.vertexCount > 0) validFar++;
            }

            if (validNear == 0 && validFar == 0)
            {
                for (int i = 0; i < surfaces.Length; i++) surfaces[i].SetActive(false);
                intact.renderer.enabled = false;
                intact.collider.enabled = false;
                recombined = true;
                return;
            }

            var nearInputs = new CombineInstance[validNear];
            var farInputs = new CombineInstance[validFar];
            int ni = 0, fi = 0;
            for (int i = 0; i < surfaces.Length; i++)
            {
                if (surfaces[i].near != null && surfaces[i].near.vertexCount > 0)
                    nearInputs[ni++] = new CombineInstance { mesh = surfaces[i].near };
                if (surfaces[i].far != null && surfaces[i].far.vertexCount > 0)
                    farInputs[fi++] = new CombineInstance { mesh = surfaces[i].far };
                surfaces[i].SetActive(false);
            }

            combinedNear ??= new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, name = "HM10 damaged near" };
            combinedFar ??= new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, name = "HM10 damaged far" };
            combinedNear.Clear();
            combinedFar.Clear();
            if (validNear > 0) combinedNear.CombineMeshes(nearInputs, true, false);
            if (validFar > 0)
            {
                combinedFar.CombineMeshes(farInputs, true, false);
                Physics.BakeMesh(combinedFar.GetEntityId(), false);
            }

            intact.collider.sharedMesh = null;
            intact.view.sharedMesh = distant ? combinedFar : combinedNear;
            intact.ApplyProperties(properties);
            intact.renderer.enabled = validNear > 0;
            if (validFar > 0)
            {
                intact.collider.sharedMesh = combinedFar;
                intact.collider.enabled = true;
            }
            else intact.collider.enabled = false;
            recombined = true;
            Physics.SyncTransforms();
        }

        private void Refresh(bool includeWearOnly)
        {
            if (surfaces == null) Split();
            else if (recombined) WakeSplitSections();

            int toBakeCount = 0;
            for (int i = 0; i < dirty.Length; i++)
                if (dirty[i] || (includeWearOnly && wearDirty != null && wearDirty[i])) toBakeCount++;
            if (toBakeCount == 0) return;

            var bakeIds = new NativeArray<EntityId>(toBakeCount, Allocator.TempJob);
            var rebuiltIndices = new NativeArray<int>(toBakeCount, Allocator.Temp);
            int cursor = 0, bakeCount = 0;

            for (int i = 0; i < dirty.Length; i++)
            {
                bool geometryChanged = dirty[i];
                bool visualWearOnly = !geometryChanged && includeWearOnly && wearDirty != null && wearDirty[i];
                if (!geometryChanged && !visualWearOnly) continue;

                dirty[i] = false;
                if (wearDirty != null) wearDirty[i] = false;
                var s = surfaces[i];
                s.near = model.builder.Build(model, model.sections[i], gone, wear, false, s.owned ? s.near : null);
                if (geometryChanged || !s.owned)
                {
                    s.collider.sharedMesh = null;
                    s.far = model.builder.Build(model, model.sections[i], gone, null, true, s.owned ? s.far : null);
                    if (s.far.vertexCount > 0) bakeIds[bakeCount++] = s.far.GetEntityId();
                }

                s.owned = true;
                s.view.sharedMesh = distant ? s.far : s.near;
                s.renderer.enabled = s.view.sharedMesh.vertexCount > 0;
                rebuiltIndices[cursor] = i;
                cursor++;
            }

            if (bakeCount > 0)
                new BakeColliderJob { meshIds = bakeIds }.Schedule(bakeCount, 1).Complete();
            bakeIds.Dispose();

            for (int k = 0; k < cursor; k++)
            {
                var s = surfaces[rebuiltIndices[k]];
                if (s.far.vertexCount != 0)
                {
                    if (s.collider.sharedMesh != s.far) s.collider.sharedMesh = s.far;
                    s.collider.enabled = true;
                }
                else s.collider.enabled = false;
            }
            rebuiltIndices.Dispose();
            Physics.SyncTransforms();
        }

        private void RecordImpactVisual(Vector3 localPoint, float radius, float power)
        {
            float visualRadius = Mathf.Clamp(radius * .88f + .18f, .22f, 4.2f);
            float scorch = Mathf.Clamp01((power - .95f) * .20f) * Mathf.Clamp01(radius * .75f + .15f);
            float cracks = Mathf.Clamp01(power * .26f);
            float dent = radius >= .45f ? Mathf.Clamp(radius * .032f, .01f, .11f) : 0f;

            impactSpheres[impactCursor] = new Vector4(localPoint.x, localPoint.y, localPoint.z, visualRadius);
            impactMeta[impactCursor] = new Vector4(scorch, cracks, dent, 1f);
            impactCursor = (impactCursor + 1) % MaxImpacts;
            if (impactCount < MaxImpacts) impactCount++;

            properties.SetFloat("_ImpactCount", impactCount);
            properties.SetVectorArray("_Impacts", impactSpheres);
            properties.SetVectorArray("_ImpactMeta", impactMeta);
            intact.ApplyProperties(properties);
            if (surfaces != null)
                for (int i = 0; i < surfaces.Length; i++) surfaces[i].ApplyProperties(properties);
        }

        private void EnsureVoxelGrid()
        {
            if (voxelCounts != null) return;
            voxelCounts = (ushort[])model.templateVoxelCounts.Clone();
            solidBits = (uint[])model.templateSolidBits.Clone();
        }

        private void RemovePartFromVoxel(in RangeModel.Part p)
        {
            if (!p.Structural || p.material == 5 || p.material == 6) return;
            int cell = p.voxel;
            if (voxelCounts[cell] > 0 && --voxelCounts[cell] == 0)
                solidBits[cell >> 5] &= ~(1u << (cell & 31));
        }

        private int GetSurvivingBarriersCached(Vector3 localImpact, int ix, int iy, int iz, ushort targetCell,
            float power, float falloff)
        {
            sbyte cached = VoxelBarrierCache[targetCell];
            if (cached >= 0) return cached;

            int tx = targetCell & 31;
            int tz = (targetCell >> 5) & 31;
            int ty = (targetCell >> 10) & 15;
            int dx = Mathf.Abs(tx - ix), dy = Mathf.Abs(ty - iy), dz = Mathf.Abs(tz - iz);
            int steps = Mathf.Max(dx, Mathf.Max(dy, dz));
            if (steps <= 1)
            {
                VoxelBarrierCache[targetCell] = 0;
                return 0;
            }

            Vector3 invStep = model.voxelInvStep;
            Vector3 stepSize = new Vector3(1f / invStep.x, 1f / invStep.y, 1f / invStep.z);
            int barriers = 0;
            int prevCell = ix + (iz << 5) + (iy << 10);

            for (int s = 1; s < steps; s++)
            {
                float t = s / (float)steps;
                int cx = ix + Mathf.RoundToInt((tx - ix) * t);
                int cy = iy + Mathf.RoundToInt((ty - iy) * t);
                int cz = iz + Mathf.RoundToInt((tz - iz) * t);
                int cell = cx + (cz << 5) + (cy << 10);
                if (cell == prevCell || cell == targetCell) continue;
                prevCell = cell;

                if ((solidBits[cell >> 5] & (1u << (cell & 31))) == 0) continue;

                Vector3 cellCenter = new Vector3(
                    model.voxelMin.x + (cx + .5f) * stepSize.x,
                    model.voxelMin.y + (cy + .5f) * stepSize.y,
                    model.voxelMin.z + (cz + .5f) * stepSize.z);
                float distSq = (cellCenter - localImpact).sqrMagnitude;
                float unoccludedPressure = power - falloff * distSq;
                if (unoccludedPressure < model.templateVoxelResistance[cell] * .92f)
                {
                    barriers++;
                    if (barriers >= 3) break;
                }
            }

            VoxelBarrierCache[targetCell] = (sbyte)barriers;
            return barriers;
        }

        private bool Fracture(int index, float pressure)
        {
            float ratio = pressure / model.parts[index].Resistance;
            if (ratio < .5f) return false;
            float prior = wear == null ? 0f : wear[index] / 255f;
            if (ratio + prior >= 1f) return true;
            wear ??= new byte[model.parts.Length];
            wear[index] = (byte)Mathf.Clamp(Mathf.RoundToInt((prior + ratio * .35f) * 255f), 0, 254);
            return false;
        }

        public int Hit(Vector3 impact, Vector3 direction, float radius, float power, RangeDebris pool, RangeSupport support)
        {
            float falloff = (power - 1f) / (radius * radius);
            float glassRadius = radius >= .45f ? radius * 1.82f : radius;
            float glassFalloff = (power - 1f) / (glassRadius * glassRadius);
            float maxDistanceSq = Mathf.Max(power / falloff, power / glassFalloff);
            if (footprint.SqrDistance(impact) > maxDistanceSq) return 0;

            idleTime = 0f;
            Vector3 point = root.InverseTransformPoint(impact);
            Vector3 localDir = root.InverseTransformDirection(direction).normalized;
            gone ??= new bool[model.parts.Length];
            dirty ??= new bool[model.sections.Length];
            wearDirty ??= new bool[model.sections.Length];

            int ix = 0, iy = 0, iz = 0;
            bool useOcclusion = radius >= .25f && radius < 14f;
            if (useOcclusion)
            {
                EnsureVoxelGrid();
                model.WorldToVoxelCoord(point, out ix, out iy, out iz);
                for (int v = 0; v < VoxelBarrierCache.Length; v++) VoxelBarrierCache[v] = -1;
            }

            var removed = support.removed;
            removed.Clear();
            bool anyStructuralRemoved = false;
            bool anyWearAdded = false;

            for (int s = 0; s < model.sections.Length; s++)
            {
                ref var section = ref model.sections[s];
                if (section.bounds.SqrDistance(point) > maxDistanceSq) continue;
                for (int j = section.first; j < section.end; j++)
                {
                    if (gone[j]) continue;
                    ref var p = ref model.parts[j];
                    bool isGlass = p.material == 5;
                    float partFalloff = isGlass ? glassFalloff : falloff;
                    float distSq = p.box.SqrDistance(point);
                    float pressure = power - partFalloff * distSq;
                    if (pressure <= 0f) continue;

                    if (useOcclusion)
                    {
                        int barriers = GetSurvivingBarriersCached(point, ix, iy, iz, p.voxel, power, falloff);
                        if (barriers > 0)
                        {
                            float transmit = isGlass
                                ? Mathf.Max(.26f, 1f / (1f + barriers * .95f))
                                : 1f / (1f + barriers * 1.45f);
                            pressure *= transmit;
                        }
                        else if (distSq > .0004f)
                        {
                            Vector3 toPart = (p.box.center - point).normalized;
                            float align = Vector3.Dot(toPart, localDir);
                            if (align > .82f)
                                pressure *= 1f + (align - .82f) * .95f;
                        }
                    }

                    byte beforeWear = wear != null ? wear[j] : (byte)0;
                    if (!Fracture(j, pressure))
                    {
                        if (wear != null && wear[j] != beforeWear)
                        {
                            anyWearAdded = true;
                            if (wear[j] >= 65) wearDirty[s] = true;
                        }
                        continue;
                    }

                    removed.Add(j);
                    gone[j] = dirty[s] = true;
                    if (p.Structural) anyStructuralRemoved = true;
                }
            }

            if (removed.Count > 0 || anyWearAdded)
            {
                RecordImpactVisual(point, radius, power);
                pool?.SyncHouseImpacts(this);
            }

            if (removed.Count == 0)
            {
                if (anyWearAdded) Refresh(true);
                return 0;
            }

            if (voxelCounts != null)
                for (int i = 0; i < removed.Count; i++)
                    RemovePartFromVoxel(in model.parts[removed[i]]);

            int direct = removed.Count;
            if (anyStructuralRemoved)
            {
                support.Collapse(model, gone, dirty);
                if (voxelCounts != null)
                    for (int i = direct; i < removed.Count; i++)
                        RemovePartFromVoxel(in model.parts[removed[i]]);
            }

            Lost += removed.Count;
            Refresh(anyWearAdded);
            RegisterTrickleLintels(removed, direct, impact, radius);
            pool.Scatter(this, model, removed, direct, impact, direction, radius);
            return removed.Count;
        }

        private void RegisterTrickleLintels(List<int> removed, int direct, Vector3 impact, float radius)
        {
            if (direct < 6) return;
            int added = 0;
            int stride = Mathf.Max(1, direct / 8);
            for (int i = 0; i < direct && added < 4 && trickles.Count < 12; i += stride)
            {
                ref var p = ref model.parts[removed[i]];
                if (p.axis < 0) continue;
                for (int k = p.firstLink; k < p.firstLink + p.links; k++)
                {
                    int nb = model.contacts[k];
                    if (gone[nb]) continue;
                    ref var above = ref model.parts[nb];
                    if (above.box.min.y < p.box.max.y - .015f) continue;
                    Vector3 world = root.TransformPoint(new Vector3(above.box.center.x, above.box.min.y, above.box.center.z));
                    trickles.Add(new TrickleSource
                    {
                        worldPos = world,
                        remaining = 1.8f + Mathf.Min(2.0f, radius * .4f),
                        nextEmit = .05f + added * .07f
                    });
                    added++;
                    break;
                }
            }

            if (radius >= 1.8f && trickles.Count < 12)
            {
                Vector3 ceilingPos = impact + Vector3.up * Mathf.Min(2.2f, radius * .55f);
                if (ContainsHorizontalPoint(ceilingPos))
                {
                    trickles.Add(new TrickleSource
                    {
                        worldPos = ceilingPos,
                        remaining = 1.1f,
                        nextEmit = .02f
                    });
                }
            }
        }

        public void Dispose()
        {
            root.gameObject.SetActive(false);
            if (surfaces != null)
                foreach (var s in surfaces) s.Release();
            if (combinedNear != null) Object.Destroy(combinedNear);
            if (combinedFar != null) Object.Destroy(combinedFar);
            Object.Destroy(root.gameObject);
        }
    }

    internal sealed class RangeSupport
    {
        private byte[] strength = Array.Empty<byte>();
        private int[] flatQueue = new int[32768];
        private int[] localVisited = new int[1024];
        private bool[] visitMark = Array.Empty<bool>();
        public readonly List<int> removed = new List<int>(8192);

        public void Collapse(RangeModel model, bool[] gone, bool[] dirty)
        {
            var parts = model.parts;
            int n = parts.Length;
            if (visitMark.Length < n) visitMark = new bool[n];

            if (removed.Count <= 96 && AllBorderNeighborsDirectlyGrounded(model, gone))
                return;

            if (strength.Length < n) strength = new byte[n];
            if (flatQueue.Length < n * 2) flatQueue = new int[Mathf.NextPowerOfTwo(n * 2)];
            Array.Clear(strength, 0, n);

            int head = 0, tail = 0;
            for (int i = 0; i < n; i++)
            {
                if (gone[i] || parts[i].box.min.y > .012f) continue;
                strength[i] = 5;
                flatQueue[tail++] = i;
            }

            while (head < tail)
            {
                int i = flatQueue[head++];
                ref var a = ref parts[i];
                byte sA = strength[i];
                bool aStruct = a.Structural;
                for (int k = a.firstLink; k < a.firstLink + a.links; k++)
                {
                    int j = model.contacts[k];
                    if (gone[j] || strength[j] == 5) continue;
                    ref var b = ref parts[j];
                    bool bStruct = b.Structural;
                    if (!aStruct && bStruct) continue;
                    int next = sA - 1;
                    if (!bStruct) next = 5;
                    else if (b.box.min.y >= a.box.max.y - .015f) next = 5;
                    else if (b.box.center.y < a.box.center.y - .08f) continue;
                    else if (b.axis < 0 && a.axis < 0) next--;
                    if (next <= strength[j]) continue;
                    strength[j] = (byte)next;
                    flatQueue[tail++] = j;
                }
            }

            for (int s = 0; s < model.sections.Length; s++)
            {
                ref var section = ref model.sections[s];
                for (int j = section.first; j < section.end; j++)
                {
                    if (gone[j] || strength[j] != 0) continue;
                    removed.Add(j);
                    gone[j] = dirty[s] = true;
                }
            }
        }

        private bool AllBorderNeighborsDirectlyGrounded(RangeModel model, bool[] gone)
        {
            var parts = model.parts;
            var contacts = model.contacts;
            bool allGrounded = true;

            for (int r = 0; r < removed.Count && allGrounded; r++)
            {
                ref var rem = ref parts[removed[r]];
                for (int k = rem.firstLink; k < rem.firstLink + rem.links; k++)
                {
                    int nb = contacts[k];
                    if (gone[nb]) continue;
                    ref var nbPart = ref parts[nb];
                    if (!nbPart.Structural)
                    {
                        bool hasCarrier = false;
                        for (int c = nbPart.firstLink; c < nbPart.firstLink + nbPart.links; c++)
                        {
                            int carrier = contacts[c];
                            if (!gone[carrier]) { hasCarrier = true; break; }
                        }
                        if (!hasCarrier) { allGrounded = false; break; }
                        continue;
                    }
                    if (!HasGuaranteedFullStrength(model, gone, nb))
                    {
                        allGrounded = false;
                        break;
                    }
                }
            }
            return allGrounded;
        }

        private bool HasGuaranteedFullStrength(RangeModel model, bool[] gone, int target)
        {
            var parts = model.parts;
            var contacts = model.contacts;
            ref var tPart = ref parts[target];
            if (tPart.box.min.y <= .012f) return true;
            if (HasVerticalColumnOnly(parts, contacts, gone, target)) return true;

            for (int k = tPart.firstLink; k < tPart.firstLink + tPart.links; k++)
            {
                int below = contacts[k];
                if (gone[below]) continue;
                ref var bPart = ref parts[below];
                if (!bPart.Structural || tPart.box.min.y < bPart.box.max.y - .015f) continue;
                if (ReachesColumnWithinSpan(parts, contacts, gone, below))
                    return true;
            }
            return false;
        }

        private bool ReachesColumnWithinSpan(RangeModel.Part[] parts, ushort[] contacts, bool[] gone, int start)
        {
            if (HasVerticalColumnOnly(parts, contacts, gone, start)) return true;
            int visitedCount = 0;
            localVisited[visitedCount++] = start;
            visitMark[start] = true;
            int levelEnd = 1, hops = 0;
            bool found = false;

            for (int idx = 0; idx < visitedCount && !found; idx++)
            {
                if (idx == levelEnd)
                {
                    hops++;
                    if (hops >= 4) break;
                    levelEnd = visitedCount;
                }
                int cur = localVisited[idx];
                ref var a = ref parts[cur];
                int maxHops = a.axis < 0 ? 2 : 4;
                if (hops >= maxHops) continue;

                for (int k = a.firstLink; k < a.firstLink + a.links; k++)
                {
                    int prev = contacts[k];
                    if (gone[prev] || visitMark[prev]) continue;
                    ref var p = ref parts[prev];
                    if (!p.Structural) continue;
                    if (a.box.center.y < p.box.center.y - .08f) continue;
                    if (HasVerticalColumnOnly(parts, contacts, gone, prev))
                    {
                        found = true;
                        break;
                    }
                    if (visitedCount < localVisited.Length)
                    {
                        visitMark[prev] = true;
                        localVisited[visitedCount++] = prev;
                    }
                }
            }

            for (int i = 0; i < visitedCount; i++) visitMark[localVisited[i]] = false;
            return found;
        }

        private static bool HasVerticalColumnOnly(RangeModel.Part[] parts, ushort[] contacts, bool[] gone, int cur)
        {
            for (int step = 0; step < 64; step++)
            {
                ref var p = ref parts[cur];
                if (p.box.min.y <= .012f) return true;
                int next = -1;
                float lowestY = p.box.center.y;
                for (int k = p.firstLink; k < p.firstLink + p.links; k++)
                {
                    int below = contacts[k];
                    if (gone[below]) continue;
                    ref var b = ref parts[below];
                    if (!b.Structural) continue;
                    if (p.box.min.y >= b.box.max.y - .015f && b.box.center.y < lowestY)
                    {
                        lowestY = b.box.center.y;
                        next = below;
                    }
                }
                if (next < 0) return false;
                cur = next;
            }
            return false;
        }
    }
}
