using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace ColonyPrototype.Range
{
#if UNITY_2021_2_OR_NEWER
    [Unity.Burst.BurstCompile]
#endif
    internal struct BallisticKinematicsJob : IJobParallelFor
    {
        public float dt;
        public Vector3 gravity;
        public int layerMask;
        public NativeArray<Vector3> positions;
        public NativeArray<Vector3> velocities;
        [ReadOnly] public NativeArray<Vector3> spins;
        [ReadOnly] public NativeArray<Vector3> extents;
        public NativeArray<Quaternion> rotations;
        [ReadOnly] public NativeArray<byte> materials;
        [ReadOnly] public NativeArray<float> ages;
        public NativeArray<float> halfHeights;
        public NativeArray<RaycastCommand> commands;

        public void Execute(int i)
        {
            Vector3 vel = velocities[i] + gravity * dt;
            Quaternion rot = rotations[i];
            byte mat = materials[i];

            // Sheet metal and roof panels experience aerodynamic normal drag & flutter torque in flight.
            if (mat == 3 || mat == 4)
            {
                Vector3 plateNormal = rot * Vector3.up;
                float normalVel = Vector3.Dot(vel, plateNormal);
                vel -= plateNormal * (normalVel * Mathf.Min(.85f, dt * 3.4f));
                float flutter = Mathf.Sin(ages[i] * 17f + i * 1.7f) * 1.35f;
                vel += (rot * Vector3.right) * (flutter * dt);
            }

            Vector3 spin = spins[i];
            rot = Quaternion.Euler(spin * (dt * Mathf.Rad2Deg)) * rot;
            rotations[i] = rot;
            velocities[i] = vel;

            Vector3 up = Quaternion.Inverse(rot) * Vector3.up;
            Vector3 ext = extents[i];
            float hh = Mathf.Abs(up.x) * ext.x + Mathf.Abs(up.y) * ext.y + Mathf.Abs(up.z) * ext.z;
            halfHeights[i] = hh;

            Vector3 pos = positions[i];
            Vector3 delta = vel * dt;
            float len = delta.magnitude;
            if (len > .0001f)
            {
                var qp = new QueryParameters(layerMask, false, QueryTriggerInteraction.Ignore, false);
                commands[i] = new RaycastCommand(pos, delta / len, qp, len);
            }
            else
            {
                var qp = new QueryParameters(0, false, QueryTriggerInteraction.Ignore, false);
                commands[i] = new RaycastCommand(pos, Vector3.down, qp, 0f);
            }
        }
    }

    internal sealed class RangeDebris : IDisposable
    {
        public const int Limit = 128;
        private const int MaxGroundMarks = 32;

        // High-resolution 20cm (5 cells/m) 2.5D heightfield for compact, non-pyramidal 3D rubble layering.
        private const float GridStep = .20f;
        private const float InvGridStep = 1f / GridStep;
        private const float GridCellArea = GridStep * GridStep;
        private const int GridHalf = 360; // Covers [-72m .. +72m]
        private const int GridSize = GridHalf * 2;
        private const float RubbleBulking = .64f; // Compact nesting factor accounting for pulverized mortar & inter-brick packing

        private struct FootprintSample
        {
            public int gx, gz;
            public float dy, cellH, reqPosY, weight;
        }

        private struct Flight
        {
            public RubbleBatch batch;
            public int group, count;
            public byte material;
            public Rigidbody body;
            public Vector3 basePosition, position, velocity, spin, extents;
            public Quaternion rotation, restRotation;
            public float age, releaseDelay, quiet, contactTime, support, solidVolume;
            public bool released, landed;
        }

        private struct MicroSlice
        {
            public int group, count;
            public byte material;
            public float solidVolume;
            public Vector3 localOffset, extents;
        }

        private struct MacroFlight
        {
            public RubbleBatch batch;
            public Rigidbody body;
            public Vector3 basePosition, position, velocity, spin, extents, outward;
            public Quaternion rotation;
            public float age, releaseDelay, prevVelY;
            public int sliceStart, sliceCount, totalParts;
            public bool released;
        }

        private struct BuriedCandidate
        {
            public RubbleBatch batch;
            public int group;
            public float topY;
            public bool buried;
        }

        private struct FlashLight
        {
            public Light light;
            public float age, duration, peakIntensity;
        }

        private struct ShockwaveRing
        {
            public Transform transform;
            public MeshRenderer renderer;
            public MaterialPropertyBlock props;
            public float age, duration, maxRadius;
        }

        private readonly Stack<Rigidbody> available = new Stack<Rigidbody>(Limit);
        private readonly List<Flight> flying = new List<Flight>(1024);
        private readonly List<MacroFlight> macroFlying = new List<MacroFlight>(64);
        private readonly List<MicroSlice> macroSlices = new List<MicroSlice>(512);
        private readonly List<Flight> perched = new List<Flight>(512);
        private readonly Dictionary<Transform, RubbleBatch> piles = new Dictionary<Transform, RubbleBatch>();
        private readonly float[] groundHeights = new float[GridSize * GridSize];
        private int minDirtyGx = GridSize, maxDirtyGx = -1, minDirtyGz = GridSize, maxDirtyGz = -1;
        private readonly Dictionary<Vector3Int, float> perchedHeights = new Dictionary<Vector3Int, float>();
        private readonly Dictionary<Vector3Int, List<BuriedCandidate>> cellBurials = new Dictionary<Vector3Int, List<BuriedCandidate>>();
        private readonly FootprintSample[] scratchFootprint = new FootprintSample[1024];
        private readonly float[] scratchTopVals = new float[48];

        private readonly List<int> members = new List<int>(160);
        private readonly List<int> subMembers = new List<int>(32);
        private byte[] pending = Array.Empty<byte>();
        private bool[] inCluster = Array.Empty<bool>();

        private readonly Transform root;
        private readonly float ground;
        private readonly Material rubbleMaterial;
        private readonly Material houseMaterial;
        private readonly Material floorMaterial;
        private readonly ComputeShader cullCompute;
        private readonly List<RangeHouse> activeHouses;

        // 4-Layer VFX: Volumetric Lit Dust, Hot Sparks, Directional Masonry Grit, Flash Lights & Shockwaves.
        private readonly ParticleSystem dust;
        private readonly ParticleSystem sparks;
        private readonly ParticleSystem grit;
        private readonly FlashLight[] flashes = new FlashLight[4];
        private int flashCursor;
        private readonly ShockwaveRing[] rings = new ShockwaveRing[4];
        private int ringCursor;

        // Ground blast scorch craters & dust blanket halos passed to the Range floor shader.
        private readonly Vector4[] groundMarks = new Vector4[MaxGroundMarks];
        private readonly Vector4[] groundMarkMeta = new Vector4[MaxGroundMarks];
        private int groundMarkCount, groundMarkCursor;

        public int Active => Limit - available.Count;
        public int Moving => flying.Count + macroFlying.Count;
        public int Settled { get; private set; }
        public int Parts { get; private set; }
        public int Bricks { get; private set; }
        public int Plates { get; private set; }
        public int DroppedAgain { get; private set; }
        public int SecondaryShatters { get; private set; }

        public float MaxPileHeight
        {
            get
            {
                if (maxDirtyGx < minDirtyGx) return 0f;
                float maxH = 0f;
                for (int gz = minDirtyGz; gz <= maxDirtyGz; gz++)
                {
                    int row = gz * GridSize;
                    for (int gx = minDirtyGx; gx <= maxDirtyGx; gx++)
                        if (groundHeights[row + gx] > maxH) maxH = groundHeights[row + gx];
                }
                return maxH;
            }
        }

        public float HeapVolume
        {
            get
            {
                if (maxDirtyGx < minDirtyGx) return 0f;
                double sum = 0.0;
                for (int gz = minDirtyGz; gz <= maxDirtyGz; gz++)
                {
                    int row = gz * GridSize;
                    for (int gx = minDirtyGx; gx <= maxDirtyGx; gx++)
                        sum += groundHeights[row + gx];
                }
                return (float)(sum * GridCellArea);
            }
        }

        public RangeDebris(Transform root, Material rubbleMat, Material houseMat, Material floorMat,
            Material dustMat, Material sparkMat, Material gritMat, Material shockMat,
            ComputeShader cullCompute = null, List<RangeHouse> houses = null)
        {
            this.root = root;
            ground = root.position.y;
            rubbleMaterial = rubbleMat;
            houseMaterial = houseMat;
            floorMaterial = floorMat;
            this.cullCompute = cullCompute;
            activeHouses = houses;

            // Colliders only. All visible pieces use the persistent indexed GPU batch.
            for (int i = 0; i < Limit; i++)
            {
                var obj = new GameObject("Fragment physics") { layer = 2 };
                obj.transform.SetParent(root, false);
                obj.AddComponent<BoxCollider>();
                var body = obj.AddComponent<Rigidbody>();
                body.maxDepenetrationVelocity = 2.5f;
                body.sleepThreshold = .045f;
                body.angularDamping = .75f;
                body.linearDamping = .16f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                obj.SetActive(false);
                available.Push(body);
            }

            dust = CreateParticleLayer("Masonry dust", dustMat, 1400, .018f,
                new GradientAlphaKey[] { new GradientAlphaKey(.54f, 0f), new GradientAlphaKey(.31f, .38f), new GradientAlphaKey(0f, 1f) },
                AnimationCurve.EaseInOut(0f, .24f, 1f, 1.08f), true);

            sparks = CreateParticleLayer("Impact sparks", sparkMat, 320, .82f,
                new GradientAlphaKey[] { new GradientAlphaKey(.95f, 0f), new GradientAlphaKey(.75f, .5f), new GradientAlphaKey(0f, 1f) },
                AnimationCurve.Linear(0f, 1f, 1f, .18f), false, true);

            grit = CreateParticleLayer("Ballistic grit", gritMat, 650, 1.0f,
                new GradientAlphaKey[] { new GradientAlphaKey(.96f, 0f), new GradientAlphaKey(.88f, .75f), new GradientAlphaKey(0f, 1f) },
                AnimationCurve.Linear(0f, 1f, 1f, .72f), false);

            for (int i = 0; i < flashes.Length; i++)
            {
                var obj = new GameObject("Blast flash");
                obj.transform.SetParent(root, false);
                var l = obj.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, .72f, .36f);
                l.shadows = LightShadows.None;
                l.enabled = false;
                flashes[i].light = l;
            }

            for (int i = 0; i < rings.Length; i++)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = "Blast shockwave";
                Object.Destroy(sphere.GetComponent<Collider>());
                sphere.transform.SetParent(root, false);
                var mr = sphere.GetComponent<MeshRenderer>();
                mr.sharedMaterial = shockMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                sphere.SetActive(false);
                rings[i] = new ShockwaveRing
                {
                    transform = sphere.transform,
                    renderer = mr,
                    props = new MaterialPropertyBlock()
                };
            }
        }

        private ParticleSystem CreateParticleLayer(string name, Material mat, int maxCount, float gravityMod,
            GradientAlphaKey[] alphaKeys, AnimationCurve sizeCurve, bool windDrift, bool stretched = false)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(root, false);
            var ps = obj.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxCount;
            main.gravityModifier = gravityMod;

            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var color = ps.colorOverLifetime;
            color.enabled = true;
            var ramp = new Gradient();
            ramp.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                alphaKeys);
            color.color = ramp;

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

            if (windDrift)
            {
                var vel = ps.velocityOverLifetime;
                vel.enabled = true;
                vel.space = ParticleSystemSimulationSpace.World;
                vel.x = new ParticleSystem.MinMaxCurve(.42f);
                vel.y = new ParticleSystem.MinMaxCurve(.14f);
                vel.z = new ParticleSystem.MinMaxCurve(.21f);
                var rot = ps.rotationOverLifetime;
                rot.enabled = true;
                rot.z = new ParticleSystem.MinMaxCurve(-.45f, .45f);
            }

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (stretched)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = .045f;
                renderer.lengthScale = 1.6f;
            }
            return ps;
        }

        public void SyncHouseImpacts(RangeHouse source)
        {
            if (source == null || !piles.TryGetValue(source.root, out var batch)) return;
            batch.SyncImpacts(source.ImpactSpheres, source.ImpactMeta, source.ImpactCount);
        }

        private RubbleBatch GetOrCreateBatch(RangeHouse source)
        {
            Transform house = source.root;
            if (!piles.TryGetValue(house, out var batch))
            {
                batch = new RubbleBatch(root, rubbleMaterial, houseMaterial, cullCompute,
                    house.position, ground, source.weather);
                batch.SyncImpacts(source.ImpactSpheres, source.ImpactMeta, source.ImpactCount);
                piles.Add(house, batch);
            }
            return batch;
        }

        public void Scatter(RangeHouse source, RangeModel model, List<int> removed, int direct,
            Vector3 point, Vector3 direction, float radius)
        {
            Transform house = source.root;
            CheckSupports(house.position);
            RubbleBatch batch = GetOrCreateBatch(source);
            batch.SyncImpacts(source.ImpactSpheres, source.ImpactMeta, source.ImpactCount);

            int start = batch.Parts, bricks = batch.Bricks, plates = batch.Plates;
            if (pending.Length < model.parts.Length) pending = new byte[model.parts.Length];
            if (inCluster.Length < model.parts.Length) inCluster = new bool[model.parts.Length];

            float breachBottomY = float.MaxValue;
            for (int i = 0; i < removed.Count; i++)
            {
                int id = removed[i];
                pending[id] = (byte)(i < direct ? 1 : 2);
                if (i < direct)
                {
                    float y = model.parts[id].box.min.y;
                    if (y < breachBottomY) breachBottomY = y;
                }
            }
            if (breachBottomY == float.MaxValue) breachBottomY = 0f;

            int collapsedTotal = removed.Count - direct;
            Vector3 houseCenterWorld = house.TransformPoint(model.bounds.center);
            Vector3 localImpact = house.InverseTransformPoint(point);
            float outerRimSq = (radius * .62f) * (radius * .62f);

            // Pass 0: Structural collapses AND outer-rim blast wall sections detach as coherent
            // 1.8–3.4m macro-monoliths that shudder with wave delay, topple outward, and shatter on ground impact!
            if (removed.Count >= 48)
            {
                for (int r = 0; r < removed.Count; r++)
                {
                    int seed = removed[r];
                    byte kind = pending[seed];
                    if (kind == 0) continue;
                    ref var p = ref model.parts[seed];
                    if (p.axis < 0) continue;
                    if (kind == 1 && (p.box.center - localImpact).sqrMagnitude < outerRimSq) continue;

                    Bounds macroBounds = GatherWithKind(model, seed, kind, removed.Count > 1200 ? 84 : 48, 3.2f, 2.25f, members);
                    if (members.Count < 12)
                    {
                        for (int m = 0; m < members.Count; m++) pending[members[m]] = kind;
                        continue;
                    }

                    SpawnMacroWallMonolith(house, model, batch, macroBounds, point, houseCenterWorld, breachBottomY, kind == 1);
                }
            }

            // Give panels and heavy pieces priority in the PhysX pool. Never recycle an active body.
            for (int pass = 0; pass < 3; pass++)
            {
                for (int r = 0; r < removed.Count; r++)
                {
                    int index = removed[r];
                    if (pending[index] == 0) continue;
                    ref var part = ref model.parts[index];
                    int partPass = (part.material == 1 || part.material == 2 || part.material == 3) ? 0 : (part.axis >= 0 ? 1 : 2);
                    if (partPass != pass) continue;

                    bool blast = pending[index] == 1;
                    bool megaBomb = radius >= 15f;
                    // Compact 1..6 brick clumps (instead of stiff 38-brick flat sheets) so masonry stacks
                    // and interlocks naturally in 3D layers without rigid wall-carpets clipping through slabs!
                    int target = removed.Count < 60 ? 1 :
                        removed.Count < 700 ? Random.Range(1, 5) :
                        megaBomb ? Random.Range(2, 9) : Random.Range(1, blast ? 5 : 7);
                    if (blast && !megaBomb && (house.TransformPoint(part.box.center) - point).sqrMagnitude < .64f)
                        target = Random.Range(1, 3);

                    Bounds bounds = Gather(model, index, target, megaBomb ? .85f : .56f, megaBomb ? .65f : .44f);
                    float solidVol = ComputeClusterVolume(model, members);
                    int group = AddClusterToBatch(model, batch, members, bounds);

                    Vector3 center = house.TransformPoint(bounds.center);
                    Vector3 outward = (center - point);
                    float distFromPoint = outward.magnitude;
                    outward = distFromPoint > 1e-4f ? outward / distFromPoint : Vector3.up;

                    byte mat = (byte)part.material;
                    bool heavyPlate = mat == 1 || mat == 2;
                    float speed = blast
                        ? (megaBomb ? Mathf.Min(16.5f, 6.5f + Mathf.Max(0f, 1f - distFromPoint / (radius * 1.15f)) * 11f)
                                    : Mathf.Min(9.5f, 2.5f + radius * 1.65f))
                        : Random.Range(1.15f, 2.25f);
                    if (heavyPlate) speed *= blast ? .38f : .72f; // Multi-ton concrete slabs collapse low & heavy instead of flying together into one cone
                    else if (mat == 3) speed *= .64f;
                    else if (mat == 5) speed *= 1.85f; // Shattered glass bursts outward fast
                    else if (mat == 6) speed *= 1.25f;

                    // Directional spalling jet pushes debris along projectile vector near epicenter.
                    // Blend radial building-outward vector so even side blasts disperse ruins in 360 deg instead of one narrow pile!
                    Vector3 wallOut = center - houseCenterWorld;
                    wallOut.y = 0f;
                    wallOut = wallOut.sqrMagnitude > 1e-4f ? wallOut.normalized : outward;
                    float spallWeight = blast ? Mathf.Lerp(.55f, .2f, Mathf.Clamp01(distFromPoint / Mathf.Max(.4f, radius))) : .08f;
                    Vector3 baseDir = blast
                        ? (outward * .52f + wallOut * .30f + direction * (megaBomb ? .08f : spallWeight) + Random.insideUnitSphere * .54f + Vector3.up * (heavyPlate ? .08f : .22f))
                        : (wallOut * Random.Range(.35f, .82f) + Random.insideUnitSphere * .78f + Vector3.up * .10f);
                    Vector3 velocity = baseDir * speed;
                    float maxUpVel = heavyPlate ? (megaBomb ? 2.1f : 1.45f) : (megaBomb ? 6.4f : ((mat == 5 || mat == 6) ? 6.2f : 3.4f));
                    if (velocity.y > maxUpVel) velocity.y = maxUpVel;

                    float spinScale = mat == 5 ? 16f : (blast ? 8.5f : 3.8f);
                    float delay = 0f;
                    if (!blast)
                    {
                        float hAbove = Mathf.Max(0f, bounds.min.y - breachBottomY);
                        delay = Mathf.Clamp(.03f + hAbove * .038f + Random.Range(0f, .035f), .03f, .25f);
                    }

                    var f = new Flight
                    {
                        batch = batch,
                        group = group,
                        count = members.Count,
                        material = mat,
                        basePosition = center,
                        position = center,
                        rotation = house.rotation,
                        extents = bounds.extents,
                        velocity = velocity,
                        spin = Random.insideUnitSphere * spinScale,
                        releaseDelay = delay,
                        solidVolume = solidVol,
                        released = delay <= 0f
                    };

                    if (f.released && available.Count > 0 && mat != 5 && (pass != 2 || bounds.size.sqrMagnitude > .025f))
                        EnableBody(ref f);

                    batch.SetPose(group, center, house.rotation);
                    flying.Add(f);
                }
            }

            // Record scorch & dust halo on ground below heavy blasts/collapses.
            if (radius >= .55f || removed.Count >= 40)
            {
                Vector3 groundPos = new Vector3(point.x, ground, point.z);
                float heightAboveFloor = point.y - ground;
                float scorch = heightAboveFloor < radius * 1.4f + 1.2f ? Mathf.Clamp01(radius * .28f) : 0f;
                float dustHalo = Mathf.Clamp01(removed.Count / 450f + radius * .15f);
                AddGroundMark(groundPos, Mathf.Clamp(radius * 1.35f + 1.1f, 1.4f, 26f), scorch, dustHalo);
            }

            Parts += batch.Parts - start;
            Bricks += batch.Bricks - bricks;
            Plates += batch.Plates - plates;
            Debug.Assert(batch.Parts - start == removed.Count, "Every detached part must enter the rubble batch.");
        }

        private void SpawnMacroWallMonolith(Transform house, RangeModel model, RubbleBatch batch, Bounds macroBounds,
            Vector3 impactWorld, Vector3 houseCenterWorld, float breachBottomY, bool outerBlastRim = false)
        {
            // Partition the macro wall slab into micro-clusters (4..14 bricks each) inside RubbleBatch
            // so ground-impact shattering requires zero geometry copying!
            int sliceStart = macroSlices.Count;
            int totalParts = members.Count;

            for (int i = 0; i < members.Count; i++)
                pending[members[i]] = 3; // Mark as belonging to this macro slab

            for (int i = 0; i < members.Count; i++)
            {
                int seed = members[i];
                if (pending[seed] != 3) continue;
                int subTarget = Random.Range(1, 6);
                Bounds subBounds = GatherWithKind(model, seed, 3, subTarget, .55f, .42f, subMembers);
                float subVol = ComputeClusterVolume(model, subMembers);
                int subGroup = AddClusterToBatch(model, batch, subMembers, subBounds);
                Vector3 worldSub = house.TransformPoint(subBounds.center);
                batch.SetPose(subGroup, worldSub, house.rotation);

                macroSlices.Add(new MicroSlice
                {
                    group = subGroup,
                    count = subMembers.Count,
                    material = (byte)model.parts[seed].material,
                    solidVolume = subVol,
                    localOffset = subBounds.center - macroBounds.center,
                    extents = subBounds.extents
                });
            }

            Vector3 macroWorld = house.TransformPoint(macroBounds.center);
            Vector3 outward = macroWorld - houseCenterWorld;
            outward.y = 0f;
            if (outward.sqrMagnitude < .01f) outward = macroWorld - impactWorld;
            outward.y = 0f;
            outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector3.forward;

            // Outward toppling hinge torque around the wall's base!
            Vector3 toppleAxis = Vector3.Cross(Vector3.up, outward).normalized;
            float toppleSpeed = Random.Range(1.45f, 2.55f);
            float hAbove = Mathf.Max(0f, macroBounds.min.y - breachBottomY);
            float delay = outerBlastRim
                ? Random.Range(.015f, .075f)
                : Mathf.Clamp(.045f + hAbove * .040f + Random.Range(0f, .035f), .045f, .24f);

            macroFlying.Add(new MacroFlight
            {
                batch = batch,
                basePosition = macroWorld,
                position = macroWorld,
                rotation = house.rotation,
                extents = macroBounds.extents,
                outward = outward,
                velocity = outward * Random.Range(.95f, 2.15f) + Vector3.down * .25f,
                spin = toppleAxis * toppleSpeed + Random.insideUnitSphere * .35f,
                releaseDelay = delay,
                sliceStart = sliceStart,
                sliceCount = macroSlices.Count - sliceStart,
                totalParts = totalParts,
                released = false
            });
        }

        // Adds a cluster of parts to RubbleBatch while stripping hidden interior faces shared inside the cluster!
        private int AddClusterToBatch(RangeModel model, RubbleBatch batch, List<int> cluster, Bounds bounds)
        {
            int group = batch.AddGroup(bounds.center, bounds.extents.magnitude);
            if (cluster.Count == 1)
            {
                int id = cluster[0];
                ref var single = ref model.parts[id];
                batch.AddPart(model, id, group, bounds.center, 63, single.intactFaces, 0);
                return group;
            }

            for (int i = 0; i < cluster.Count; i++) inCluster[cluster[i]] = true;
            for (int i = 0; i < cluster.Count; i++)
            {
                int id = cluster[i];
                ref var a = ref model.parts[id];
                byte anyShared = 0;
                Vector3 aMin = a.box.min, aMax = a.box.max, aSize = a.box.size;
                float cov0 = 0f, cov1 = 0f, cov2 = 0f, cov3 = 0f, cov4 = 0f, cov5 = 0f;
                const float faceEps = .026f;

                for (int k = a.firstLink; k < a.firstLink + a.links; k++)
                {
                    int nb = model.contacts[k];
                    if (!inCluster[nb]) continue;
                    ref var b = ref model.parts[nb];
                    if (b.vertexCount != 0 || b.material != a.material) continue;

                    Vector3 bMin = b.box.min, bMax = b.box.max;
                    anyShared |= RangeModel.ClassifyContactFace(aMin, aMax, bMin, bMax);

                    float ox = Mathf.Max(0f, Mathf.Min(aMax.x, bMax.x) - Mathf.Max(aMin.x, bMin.x));
                    float oy = Mathf.Max(0f, Mathf.Min(aMax.y, bMax.y) - Mathf.Max(aMin.y, bMin.y));
                    float oz = Mathf.Max(0f, Mathf.Min(aMax.z, bMax.z) - Mathf.Max(aMin.z, bMin.z));
                    if (oy > .005f && oz > .005f)
                    {
                        if (Mathf.Abs(bMin.x - aMax.x) < faceEps) cov0 += oy * oz;
                        else if (Mathf.Abs(aMin.x - bMax.x) < faceEps) cov1 += oy * oz;
                    }
                    if (ox > .005f && oz > .005f)
                    {
                        if (Mathf.Abs(bMin.y - aMax.y) < faceEps) cov2 += ox * oz;
                        else if (Mathf.Abs(aMin.y - bMax.y) < faceEps) cov3 += ox * oz;
                    }
                    if (ox > .005f && oy > .005f)
                    {
                        if (Mathf.Abs(bMin.z - aMax.z) < faceEps) cov4 += ox * oy;
                        else if (Mathf.Abs(aMin.z - bMax.z) < faceEps) cov5 += ox * oy;
                    }
                }

                // Only strip a face when >=92% of its area is covered by adjacent bricks in the same cluster
                // (prevents half-staggered running-bond bricks from losing their exposed half-faces!).
                float areaX = aSize.y * aSize.z * .92f;
                float areaY = aSize.x * aSize.z * .92f;
                float areaZ = aSize.x * aSize.y * .92f;
                byte fullyCovered = 0;
                if (areaX > 0f)
                {
                    if (cov0 >= areaX) fullyCovered |= 1 << 0;
                    if (cov1 >= areaX) fullyCovered |= 1 << 1;
                }
                if (areaY > 0f)
                {
                    if (cov2 >= areaY) fullyCovered |= 1 << 2;
                    if (cov3 >= areaY) fullyCovered |= 1 << 3;
                }
                if (areaZ > 0f)
                {
                    if (cov4 >= areaZ) fullyCovered |= 1 << 4;
                    if (cov5 >= areaZ) fullyCovered |= 1 << 5;
                }

                byte visibleFaces = (byte)(63 & ~fullyCovered);
                if (visibleFaces == 0) visibleFaces = 4; // Keep at least 1 cap if completely enclosed
                byte fractureFaces = (byte)(a.intactFaces & ~anyShared);
                batch.AddPart(model, id, group, bounds.center, visibleFaces, fractureFaces, 0);
            }
            for (int i = 0; i < cluster.Count; i++) inCluster[cluster[i]] = false;
            return group;
        }

        private Bounds GatherMacroWall(RangeModel model, int seed, int target) =>
            GatherWithKind(model, seed, 2, target, 3.4f, 2.35f, members);

        private Bounds Gather(RangeModel model, int seed, int target, float maxLen, float maxHeight) =>
            GatherWithKind(model, seed, pending[seed], target, maxLen, maxHeight, members);

        // Grow connected fragments only within a single wall and damage class.
        private Bounds GatherWithKind(RangeModel model, int seed, byte kind, int target,
            float maxLen, float maxHeight, List<int> list)
        {
            int axis = model.parts[seed].axis;
            Bounds bounds = model.parts[seed].box;
            list.Clear();
            list.Add(seed);
            pending[seed] = 0;
            if (axis < 0) return bounds;
            for (int i = 0; i < list.Count && list.Count < target; i++)
            {
                ref var p = ref model.parts[list[i]];
                for (int k = p.firstLink; k < p.firstLink + p.links && list.Count < target; k++)
                {
                    int j = model.contacts[k];
                    if (pending[j] != kind || model.parts[j].axis != axis) continue;
                    Bounds extended = bounds;
                    extended.Encapsulate(model.parts[j].box);
                    if (extended.size[2 - axis] > .18f || extended.size.y > maxHeight || extended.size[axis] > maxLen)
                        continue;
                    pending[j] = 0;
                    list.Add(j);
                    bounds = extended;
                }
            }
            return bounds;
        }

        private void EnableBody(ref Flight f)
        {
            var body = f.body = available.Pop();
            ConfigureRigidbody(body, f.position, f.rotation, f.extents, f.velocity, f.spin, f.material);
        }

        private Rigidbody PopMacroBody(in MacroFlight m)
        {
            if (available.Count == 0) return null;
            var body = available.Pop();
            ConfigureRigidbody(body, m.position, m.rotation, m.extents, m.velocity, m.spin, 0);
            return body;
        }

        private static void ConfigureRigidbody(Rigidbody body, Vector3 pos, Quaternion rot, Vector3 extents,
            Vector3 vel, Vector3 spin, byte material)
        {
            Vector3 size = Vector3.Max(extents * 1.88f, Vector3.one * .028f);
            body.transform.localScale = size;
            body.transform.SetPositionAndRotation(pos, rot);
            body.gameObject.SetActive(true);
            body.position = pos;
            body.rotation = rot;
            float density = material == 1 ? 2300f : material == 6 ? 650f : 1700f;
            body.mass = Mathf.Clamp(size.x * size.y * size.z * density, .35f, 340f);
            body.linearDamping = (material == 3 || material == 4) ? .62f : .16f;
            body.linearVelocity = vel;
            body.angularVelocity = spin;
        }

        private void Release(ref Flight f)
        {
            if (f.body == null) return;
            f.body.gameObject.SetActive(false);
            available.Push(f.body);
            f.body = null;
        }

        private void ReleaseBody(ref Rigidbody body)
        {
            if (body == null) return;
            body.gameObject.SetActive(false);
            available.Push(body);
            body = null;
        }

        public void Puff(Vector3 point, float radius, Vector3 normal = default, Vector3 shotDir = default)
        {
            if (normal.sqrMagnitude < .01f) normal = Vector3.up;
            bool megaBomb = radius >= 15f;
            float scale = megaBomb ? 7.5f : Mathf.Clamp(radius, .22f, 3.8f);

            // 1. Volumetric billowing dust & lingering smoke plume (massive multi-tier plume for 50x Bomb!)
            EmitDust(point, scale, megaBomb ? 140 : Mathf.CeilToInt(6 + scale * 13f), .66f,
                normal * (.35f + scale * (megaBomb ? .55f : .25f)));
            if (megaBomb)
                EmitDust(point + Vector3.up * 2.4f, 11.5f, 65, .58f, Vector3.up * 4.8f);

            // 2. Fast directional ballistic grit & masonry chips cone
            Vector3 ejectDir = (normal * .72f - shotDir * .28f + Vector3.up * .22f).normalized;
            int gritCount = megaBomb ? 160 : Mathf.Clamp(Mathf.CeilToInt(4 + radius * 16f), 4, 48);
            EmitGrit(point, ejectDir, scale, gritCount);

            // 3. Hot ricochet sparks
            int sparkCount = megaBomb ? 110 : (radius < .15f ? 5 : Mathf.Clamp(Mathf.CeilToInt(6 + radius * 9f), 6, 36));
            EmitSparks(point, ejectDir, scale, sparkCount);

            // 4. Transient warm blast point-light flash & expanding shockwave ring (no camera shake)
            if (radius >= .45f)
                TriggerFlash(point + normal * .28f, megaBomb ? 18f : radius);
            if (radius >= 1.5f)
                TriggerShockwaveRing(point, megaBomb ? 24f : radius * 1.15f);
        }

        public void EmitTrickle(Vector3 worldPos)
        {
            var dp = new ParticleSystem.EmitParams
            {
                position = worldPos + Random.insideUnitSphere * .08f,
                velocity = Vector3.down * Random.Range(.35f, .95f) + Random.insideUnitSphere * .12f,
                startSize = Random.Range(.28f, .58f),
                startLifetime = Random.Range(.75f, 1.35f),
                startColor = new Color(.79f, .73f, .64f, .32f),
                rotation = Random.value * 360f
            };
            dust.Emit(dp, 1);

            if (Random.value < .55f)
            {
                var gp = new ParticleSystem.EmitParams
                {
                    position = worldPos + Random.insideUnitSphere * .06f,
                    velocity = Vector3.down * Random.Range(.6f, 1.5f) + Random.insideUnitSphere * .22f,
                    startSize = Random.Range(.025f, .055f),
                    startLifetime = Random.Range(.45f, .85f),
                    startColor = new Color(.74f, .62f, .48f, .9f),
                    rotation = Random.value * 360f
                };
                grit.Emit(gp, 1);
            }
        }

        private void EmitDust(Vector3 point, float scale, int count, float opacity, Vector3 biasVel = default)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 spread = Random.insideUnitSphere;
                spread.y = Mathf.Abs(spread.y) * .62f;
                bool lingering = i % 3 == 0 && scale > 1.0f;
                var p = new ParticleSystem.EmitParams
                {
                    position = point + spread * (scale * .52f),
                    velocity = biasVel + (spread + Vector3.up * (lingering ? .48f : .31f)) * (.55f + scale * .56f),
                    startSize = scale * (lingering ? Random.Range(1.8f, 3.1f) : Random.Range(1.15f, 2.3f)),
                    startLifetime = (lingering ? Random.Range(1.6f, 2.9f) : Random.Range(.6f, 1.25f)) + scale * .38f,
                    startColor = new Color(.79f, .72f, .62f, lingering ? opacity * .72f : opacity),
                    rotation = Random.value * 360f
                };
                dust.Emit(p, 1);
            }
        }

        private void EmitSparks(Vector3 point, Vector3 dir, float scale, int count)
        {
            float speedBase = 4.5f + Mathf.Min(11f, scale * 2.8f);
            for (int i = 0; i < count; i++)
            {
                Vector3 v = (dir * .65f + Random.onUnitSphere * .75f + Vector3.up * .25f).normalized
                    * (speedBase * Random.Range(.55f, 1.35f));
                var p = new ParticleSystem.EmitParams
                {
                    position = point + Random.insideUnitSphere * Mathf.Min(.35f, scale * .18f),
                    velocity = v,
                    startSize = Random.Range(.032f, .072f),
                    startLifetime = Random.Range(.14f, .38f),
                    startColor = new Color(.94f, .68f, .28f, .95f)
                };
                sparks.Emit(p, 1);
            }
        }

        private void EmitGrit(Vector3 point, Vector3 dir, float scale, int count)
        {
            float speedBase = 2.6f + Mathf.Min(8.5f, scale * 1.9f);
            for (int i = 0; i < count; i++)
            {
                Vector3 v = (dir * .58f + Random.insideUnitSphere * .82f + Vector3.up * .34f)
                    * (speedBase * Random.Range(.45f, 1.25f));
                bool warmBrick = (i & 1) == 0;
                var p = new ParticleSystem.EmitParams
                {
                    position = point + Random.insideUnitSphere * Mathf.Min(.45f, scale * .24f),
                    velocity = v,
                    startSize = Random.Range(.035f, .095f) * Mathf.Clamp(scale * .7f, .75f, 1.65f),
                    startLifetime = Random.Range(.35f, .82f),
                    startColor = warmBrick ? new Color(.78f, .61f, .42f, .95f) : new Color(.68f, .69f, .68f, .95f),
                    rotation = Random.value * 360f
                };
                grit.Emit(p, 1);
            }
        }

        private void TriggerFlash(Vector3 pos, float radius)
        {
            ref FlashLight f = ref flashes[flashCursor];
            flashCursor = (flashCursor + 1) % flashes.Length;
            f.age = 0f;
            f.duration = Mathf.Clamp(.08f + radius * .016f, .08f, .16f);
            f.peakIntensity = Mathf.Clamp(1.8f + radius * 1.1f, 1.8f, 6.5f);
            f.light.transform.position = pos;
            f.light.range = Mathf.Clamp(3.5f + radius * 3.1f, 4f, 20f);
            f.light.intensity = f.peakIntensity;
            f.light.enabled = true;
        }

        private void TriggerShockwaveRing(Vector3 pos, float maxRadius)
        {
            ref ShockwaveRing r = ref rings[ringCursor];
            ringCursor = (ringCursor + 1) % rings.Length;
            r.age = 0f;
            r.duration = maxRadius > 10f ? .24f : .095f;
            r.maxRadius = Mathf.Clamp(maxRadius, 1.8f, 26f);
            r.transform.position = pos;
            r.transform.localScale = Vector3.one * .35f;
            r.props.SetColor("_Tint", new Color(.92f, .88f, .80f, .26f));
            r.renderer.SetPropertyBlock(r.props);
            r.transform.gameObject.SetActive(true);
        }

        private void AddGroundMark(Vector3 worldPos, float radius, float scorch, float dustAmount)
        {
            if (floorMaterial == null) return;
            // Merge into an existing nearby mark if close, preventing slot churn during rapid fire.
            for (int i = 0; i < groundMarkCount; i++)
            {
                Vector4 existing = groundMarks[i];
                float dx = existing.x - worldPos.x, dz = existing.z - worldPos.z;
                if (dx * dx + dz * dz < 1.8f * 1.8f)
                {
                    existing.w = Mathf.Max(existing.w, radius);
                    groundMarks[i] = existing;
                    Vector4 meta = groundMarkMeta[i];
                    meta.x = Mathf.Clamp01(Mathf.Max(meta.x, scorch));
                    meta.y = Mathf.Clamp01(meta.y + dustAmount * .45f);
                    groundMarkMeta[i] = meta;
                    SyncGroundMarks();
                    return;
                }
            }

            groundMarks[groundMarkCursor] = new Vector4(worldPos.x, ground, worldPos.z, radius);
            groundMarkMeta[groundMarkCursor] = new Vector4(scorch, dustAmount, 0f, 0f);
            groundMarkCursor = (groundMarkCursor + 1) % MaxGroundMarks;
            if (groundMarkCount < MaxGroundMarks) groundMarkCount++;
            SyncGroundMarks();
        }

        private void SyncGroundMarks()
        {
            if (floorMaterial == null) return;
            floorMaterial.SetFloat("_GroundMarkCount", groundMarkCount);
            if (groundMarkCount > 0)
            {
                floorMaterial.SetVectorArray("_GroundMarks", groundMarks);
                floorMaterial.SetVectorArray("_GroundMarkMeta", groundMarkMeta);
            }
        }

        private static float ComputeClusterVolume(RangeModel model, List<int> cluster)
        {
            float vol = 0f;
            for (int i = 0; i < cluster.Count; i++)
            {
                Vector3 sz = model.parts[cluster[i]].box.size;
                vol += sz.x * sz.y * sz.z;
            }
            return Mathf.Max(.00015f, vol);
        }

        private static float HalfHeight(in Quaternion rotation, in Vector3 extents)
        {
            Vector3 up = Quaternion.Inverse(rotation) * Vector3.up;
            return Mathf.Abs(up.x) * extents.x + Mathf.Abs(up.y) * extents.y + Mathf.Abs(up.z) * extents.z;
        }

        private static int WorldToGrid(float coord) =>
            Mathf.Clamp(Mathf.FloorToInt(coord * InvGridStep) + GridHalf, 0, GridSize - 1);

        private static float GridToWorld(int g) => (g - GridHalf + .5f) * GridStep;

        private int StoryBand(float support) =>
            support <= ground + .85f ? 0 : Mathf.Max(1, Mathf.RoundToInt((support - ground) * .5f));

        private static Vector3Int BurialKey(int gx, int gz, int band) => new Vector3Int(gx, band, gz);

        private float ReadGridWorldY(int gx, int gz, float support, int band)
        {
            if (band == 0)
            {
                float h = groundHeights[gz * GridSize + gx];
                return h > .0005f ? Mathf.Max(support, ground + h) : support;
            }
            var key = new Vector3Int(gx, band, gz);
            return perchedHeights.TryGetValue(key, out float ph) ? Mathf.Max(support, ph) : support;
        }

        private void WriteGridWorldY(int gx, int gz, float worldY, int band)
        {
            if (band == 0)
            {
                float rel = Mathf.Max(0f, worldY - ground);
                int idx = gz * GridSize + gx;
                if (rel <= groundHeights[idx]) return;
                groundHeights[idx] = rel;
                if (gx < minDirtyGx) minDirtyGx = gx;
                if (gx > maxDirtyGx) maxDirtyGx = gx;
                if (gz < minDirtyGz) minDirtyGz = gz;
                if (gz > maxDirtyGz) maxDirtyGz = gz;
            }
            else
            {
                var key = new Vector3Int(gx, band, gz);
                if (!perchedHeights.TryGetValue(key, out float prev) || worldY > prev)
                    perchedHeights[key] = worldY;
            }
        }

        private float Floor(Vector3 p, float support) =>
            ReadGridWorldY(WorldToGrid(p.x), WorldToGrid(p.z), support, StoryBand(support));

        // Fast 5-point center-of-mass floor query for in-flight collision against growing rubble heaps
        // (uses median/center support so large slabs never snag on 1 isolated corner cell in mid-air).
        private float SampleQuickFootprintFloor(Vector3 pos, in Quaternion rot, in Vector3 extents, float support)
        {
            int band = StoryBand(support);
            float centerF = ReadGridWorldY(WorldToGrid(pos.x), WorldToGrid(pos.z), support, band);
            float maxExt = Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z));
            if (maxExt < .18f) return centerF;

            Vector3 r = rot * new Vector3(extents.x * .65f, 0f, 0f);
            Vector3 f = rot * new Vector3(0f, 0f, extents.z * .65f);
            if (extents.y > extents.x || extents.y > extents.z)
            {
                Vector3 u = rot * new Vector3(0f, extents.y * .65f, 0f);
                if (Mathf.Abs(r.x) + Mathf.Abs(r.z) < Mathf.Abs(u.x) + Mathf.Abs(u.z)) r = u;
                else if (Mathf.Abs(f.x) + Mathf.Abs(f.z) < Mathf.Abs(u.x) + Mathf.Abs(u.z)) f = u;
            }

            float h1 = ReadGridWorldY(WorldToGrid(pos.x + r.x), WorldToGrid(pos.z + r.z), support, band);
            float h2 = ReadGridWorldY(WorldToGrid(pos.x - r.x), WorldToGrid(pos.z - r.z), support, band);
            float h3 = ReadGridWorldY(WorldToGrid(pos.x + f.x), WorldToGrid(pos.z + f.z), support, band);
            float h4 = ReadGridWorldY(WorldToGrid(pos.x - f.x), WorldToGrid(pos.z - f.z), support, band);
            float mean = (centerF * 2f + h1 + h2 + h3 + h4) * (1f / 6f);
            return Mathf.Min(Mathf.Max(centerF, mean), centerF + .09f);
        }

        private float Surface(Vector3 p)
        {
            Vector3 start = p + Vector3.up * .01f;
            return Physics.Raycast(start, Vector3.down, out var hit, Mathf.Max(.02f, start.y - ground + .02f),
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? Mathf.Max(ground, hit.point.y) : ground;
        }

        private bool IsBlockedByStandingWall(Vector3 worldPos)
        {
            if (activeHouses == null) return false;
            for (int i = 0; i < activeHouses.Count; i++)
            {
                var h = activeHouses[i];
                if (!h.footprint.Contains(worldPos)) continue;
                if (h.IsSolidAtWorld(worldPos + Vector3.up * .22f)) return true;
            }
            return false;
        }

        // Estimates the 3D surface normal of the underlying rubble heap beneath a settling fragment
        // so concrete slabs and bricks visibly lean, bridge, and layer over underlying mounds!
        private Vector3 SampleHeapNormal(Vector3 pos, Vector3 extents, byte mat, float support)
        {
            int band = StoryBand(support);
            float span = Mathf.Clamp(Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z)) * .85f, .22f, 1.25f);
            float hL = ReadGridWorldY(WorldToGrid(pos.x - span), WorldToGrid(pos.z), support, band);
            float hR = ReadGridWorldY(WorldToGrid(pos.x + span), WorldToGrid(pos.z), support, band);
            float hB = ReadGridWorldY(WorldToGrid(pos.x), WorldToGrid(pos.z - span), support, band);
            float hF = ReadGridWorldY(WorldToGrid(pos.x), WorldToGrid(pos.z + span), support, band);

            bool isPlate = mat == 1 || mat == 2 || mat == 3;
            if (isPlate && band == 0)
            {
                // Include intact structural steps/plinth heights under large concrete slabs so slabs lean smoothly on porch/plinth edges!
                hL = Mathf.Max(hL, Surface(new Vector3(pos.x - span, pos.y + .4f, pos.z)));
                hR = Mathf.Max(hR, Surface(new Vector3(pos.x + span, pos.y + .4f, pos.z)));
                hB = Mathf.Max(hB, Surface(new Vector3(pos.x, pos.y + .4f, pos.z - span)));
                hF = Mathf.Max(hF, Surface(new Vector3(pos.x, pos.y + .4f, pos.z + span)));
            }

            float inv2Span = .5f / span;
            float dhdx = (hR - hL) * inv2Span;
            float dhdz = (hF - hB) * inv2Span;
            // Gentle, grounded rest tilts (~10 deg max for heavy concrete slabs, ~15.5 deg for masonry)
            // so slabs stack like shingled pancake layers instead of steep ski-ramps!
            float maxGrad = (mat == 1 || mat == 2) ? .175f : (mat == 3 ? .22f : .28f);
            float grad = Mathf.Sqrt(dhdx * dhdx + dhdz * dhdz);
            if (grad > maxGrad)
            {
                float s = maxGrad / grad;
                dhdx *= s;
                dhdz *= s;
            }

            Vector3 n = new Vector3(-dhdx, 1f, -dhdz).normalized;
            if (!isPlate && Mathf.Max(extents.x, extents.z) < .38f)
            {
                uint h = (uint)(Mathf.RoundToInt(pos.x * 137f) * 73856093 ^ Mathf.RoundToInt(pos.z * 149f) * 19349663);
                float jx = (((h & 255u) / 255f) - .5f) * .11f;
                float jz = ((((h >> 8) & 255u) / 255f) - .5f) * .11f;
                n = new Vector3(n.x + jx, n.y, n.z + jz).normalized;
            }
            return n;
        }

        private static Vector3 PrimaryThinAxis(Vector3 e, Quaternion currentRot, byte mat, Vector3 targetNormal)
        {
            bool isPlate = mat == 1 || mat == 2 || mat == 3 || (Mathf.Max(e.x, Mathf.Max(e.y, e.z)) / Mathf.Max(.005f, Mathf.Min(e.x, Mathf.Min(e.y, e.z))) > 3.1f);
            Vector3 thin = e.y <= e.x && e.y <= e.z ? Vector3.up : (e.x <= e.z ? Vector3.right : Vector3.forward);
            if (!isPlate && mat == 0)
            {
                // Allow bricks that landed squarely on their 12cm stretcher side to rest on their side instead of always flattening to 6.5cm!
                Vector3 midAxis = e.y <= e.x && e.y <= e.z ? (e.x <= e.z ? Vector3.right : Vector3.forward) : Vector3.up;
                float midExt = Mathf.Abs(Vector3.Dot(midAxis, e));
                if (midExt <= .075f && Mathf.Abs(Vector3.Dot(currentRot * midAxis, targetNormal)) > .80f)
                    return midAxis;
            }
            return thin;
        }

        private Quaternion ComputeHeapRestRotation(Quaternion currentRot, Vector3 extents, byte mat, Vector3 heapNormal)
        {
            Vector3 localThin = PrimaryThinAxis(extents, currentRot, mat, heapNormal);
            Vector3 worldThin = currentRot * localThin;
            if (Vector3.Dot(worldThin, heapNormal) < 0f) worldThin = -worldThin;
            Quaternion q = Quaternion.FromToRotation(worldThin, heapNormal) * currentRot;
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
        }

        private static void GetOrientedAxes(in Quaternion rot, in Vector3 extents,
            out Vector3 uAxis, out float uExt, out Vector3 vAxis, out float vExt, out Vector3 nAxis, out float nExt)
        {
            Vector3 a0 = rot * Vector3.right;
            Vector3 a1 = rot * Vector3.up;
            Vector3 a2 = rot * Vector3.forward;
            float y0 = Mathf.Abs(a0.y), y1 = Mathf.Abs(a1.y), y2 = Mathf.Abs(a2.y);

            if (y1 >= y0 && y1 >= y2)
            {
                nAxis = a1.y >= 0f ? a1 : -a1; nExt = extents.y;
                uAxis = a0; uExt = extents.x;
                vAxis = a2; vExt = extents.z;
            }
            else if (y0 >= y1 && y0 >= y2)
            {
                nAxis = a0.y >= 0f ? a0 : -a0; nExt = extents.x;
                uAxis = a1; uExt = extents.y;
                vAxis = a2; vExt = extents.z;
            }
            else
            {
                nAxis = a2.y >= 0f ? a2 : -a2; nExt = extents.z;
                uAxis = a0; uExt = extents.x;
                vAxis = a1; vExt = extents.y;
            }
        }

        private int GatherOrientedFootprint(Vector3 pos, in Quaternion rot, in Vector3 extents, float support,
            out float vertHalf, out float settledCenterY)
        {
            GetOrientedAxes(in rot, in extents, out Vector3 uAxis, out float uExt, out Vector3 vAxis, out float vExt,
                out Vector3 nAxis, out float nExt);

            float ny = Mathf.Max(.48f, nAxis.y);
            vertHalf = nExt / ny;

            float rx = Mathf.Abs(uAxis.x) * uExt + Mathf.Abs(vAxis.x) * vExt + Mathf.Abs(nAxis.x) * nExt;
            float rz = Mathf.Abs(uAxis.z) * uExt + Mathf.Abs(vAxis.z) * vExt + Mathf.Abs(nAxis.z) * nExt;

            int cGx = WorldToGrid(pos.x), cGz = WorldToGrid(pos.z);
            int gx0 = WorldToGrid(pos.x - rx), gx1 = WorldToGrid(pos.x + rx);
            int gz0 = WorldToGrid(pos.z - rz), gz1 = WorldToGrid(pos.z + rz);
            int band = StoryBand(support);

            float uLimit = Mathf.Max(.04f, uExt - .025f);
            float vLimit = Mathf.Max(.04f, vExt - .025f);
            int count = 0;
            float maxReq = support + vertHalf;

            for (int gz = gz0; gz <= gz1 && count < scratchFootprint.Length; gz++)
            {
                float cz = GridToWorld(gz);
                float dz = cz - pos.z;
                for (int gx = gx0; gx <= gx1 && count < scratchFootprint.Length; gx++)
                {
                    bool isCenter = gx == cGx && gz == cGz;
                    float cx = GridToWorld(gx);
                    float dx = cx - pos.x;
                    float dy = -(nAxis.x * dx + nAxis.z * dz) / ny;
                    float lu = Mathf.Abs(dx * uAxis.x + dy * uAxis.y + dz * uAxis.z);
                    float lv = Mathf.Abs(dx * vAxis.x + dy * vAxis.y + dz * vAxis.z);
                    if (!isCenter && (lu > uLimit || lv > vLimit)) continue;

                    float cellH = ReadGridWorldY(gx, gz, support, band);
                    float reqY = cellH - dy + vertHalf;
                    if (reqY > maxReq) maxReq = reqY;

                    float wu = 1f - Mathf.Clamp01(lu / Mathf.Max(.05f, uExt + .04f));
                    float wv = 1f - Mathf.Clamp01(lv / Mathf.Max(.05f, vExt + .04f));
                    scratchFootprint[count++] = new FootprintSample
                    {
                        gx = gx,
                        gz = gz,
                        dy = dy,
                        cellH = cellH,
                        reqPosY = reqY,
                        weight = Mathf.Max(.15f, wu * wv)
                    };
                }
            }

            if (count == 0)
            {
                float ch = ReadGridWorldY(cGx, cGz, support, band);
                settledCenterY = ch + vertHalf;
                scratchFootprint[0] = new FootprintSample
                {
                    gx = cGx, gz = cGz, dy = 0f, cellH = ch, reqPosY = settledCenterY, weight = 1f
                };
                return 1;
            }

            float centerCellH = ReadGridWorldY(cGx, cGz, support, band);
            float weightedReqSum = 0f, totalW = 0f;
            for (int s = 0; s < count; s++)
            {
                weightedReqSum += scratchFootprint[s].reqPosY * scratchFootprint[s].weight;
                totalW += scratchFootprint[s].weight;
            }
            float weightedMeanReq = totalW > 1e-5f ? weightedReqSum / totalW : centerCellH + vertHalf;

            if (count <= 3)
            {
                // Bricks stack cleanly on flat beds while dropping onto their center of mass at step edges (never cantilevering!).
                settledCenterY = Mathf.Min(maxReq - .005f, Mathf.Max(weightedMeanReq + .010f, centerCellH + vertHalf + .026f));
                return count;
            }

            // Center-of-mass equilibrium for slabs & multi-cell blocks: require ~62% of the footprint (never 1 stray corner!)
            // to support the slab, eliminating hovering / cantilevered slabs in mid-air forever!
            int topK = Mathf.Clamp((count * 38) / 100, 2, scratchTopVals.Length);
            float[] topVals = scratchTopVals;
            for (int t = 0; t < topK; t++) topVals[t] = float.NegativeInfinity;
            for (int s = 0; s < count; s++)
            {
                float v = scratchFootprint[s].reqPosY;
                if (v <= topVals[topK - 1]) continue;
                int ins = topK - 1;
                while (ins > 0 && v > topVals[ins - 1])
                {
                    topVals[ins] = topVals[ins - 1];
                    ins--;
                }
                topVals[ins] = v;
            }

            float p62Req = topVals[topK - 1];
            settledCenterY = Mathf.Min(p62Req, weightedMeanReq + .032f);
            settledCenterY = Mathf.Max(support + vertHalf, Mathf.Min(settledCenterY, centerCellH + vertHalf + .075f));
            return count;
        }

        private static float PatchNoise01(int gx, int gz)
        {
            uint x = (uint)((gx >> 2) * 73856093 ^ (gz >> 2) * 19349663);
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            return (x & 1023u) * (1f / 1023f);
        }

        // Anti-pyramid rollout & slab shingling:
        // - Heavy concrete slabs skid downhill off narrow peaks so they shingle in low overlapping pancake layers.
        // - Loose masonry rolls out up to 4.0m with progressive plateau flattening above ~0.35m, creating wide,
        //   irregular, multi-humped ruins instead of a sharp central pyramid!
        private void SlumpDownTalus(ref Flight f)
        {
            int band = StoryBand(f.support);
            bool isPlate = (f.material == 1 || f.material == 2 || f.material == 3) && Mathf.Max(f.extents.x, f.extents.z) >= .36f;

            if (isPlate)
            {
                float probeR = Mathf.Clamp(Mathf.Max(f.extents.x, f.extents.z) * .85f, .45f, 1.35f);
                int probeSteps = Mathf.Max(2, Mathf.RoundToInt(probeR * InvGridStep));
                for (int iter = 0; iter < 9; iter++)
                {
                    int cgx = WorldToGrid(f.position.x), cgz = WorldToGrid(f.position.z);
                    float curH = ReadGridWorldY(cgx, cgz, f.support, band);
                    float relH = Mathf.Max(0f, curH - f.support);
                    if (relH < .09f) break;

                    float slabStep = .082f / (1f + Mathf.Max(0f, relH - .28f) * 4.0f);
                    float bestH = curH;
                    int bestDx = 0, bestDz = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int nx = cgx + dx * probeSteps, nz = cgz + dz * probeSteps;
                            if ((uint)nx >= GridSize || (uint)nz >= GridSize) continue;
                            float midH = ReadGridWorldY(cgx + dx * (probeSteps >> 1), cgz + dz * (probeSteps >> 1), f.support, band);
                            float farH = ReadGridWorldY(nx, nz, f.support, band);
                            float nbH = (midH + farH) * .5f;
                            float thresh = (dx != 0 && dz != 0) ? slabStep * 1.35f : slabStep;
                            if (curH - nbH <= thresh || nbH >= bestH) continue;

                            Vector3 candWorld = new Vector3(GridToWorld(nx), nbH, GridToWorld(nz));
                            if (IsBlockedByStandingWall(candWorld)) continue;
                            bestH = nbH;
                            bestDx = dx;
                            bestDz = dz;
                        }
                    }

                    if (bestDx == 0 && bestDz == 0) break;
                    Vector3 skidDir = new Vector3(bestDx, 0f, bestDz).normalized;
                    f.position += skidDir * .34f;
                    if (band == 0) f.support = Surface(new Vector3(f.position.x, f.position.y + .30f, f.position.z));
                }
                return;
            }

            const float baseRepose = .062f; // ~17 deg natural spread over 0.20m cell
            for (int iter = 0; iter < 20; iter++)
            {
                int curGx = WorldToGrid(f.position.x);
                int curGz = WorldToGrid(f.position.z);
                float curH = ReadGridWorldY(curGx, curGz, f.support, band);
                float relH = curH - f.support;
                if (relH <= baseRepose * .85f) break;

                // Coherent patch variation breaks cone symmetry; plateau curve flattens peaks above 0.34m!
                float patchVar = .76f + .48f * PatchNoise01(curGx, curGz);
                float plateauFlatten = 1f / (1f + Mathf.Max(0f, relH - .34f) * 4.4f);
                float reposeStep = baseRepose * patchVar * plateauFlatten;

                float bestH = curH;
                int bestDx = 0, bestDz = 0;
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = curGx + dx, nz = curGz + dz;
                        if ((uint)nx >= GridSize || (uint)nz >= GridSize) continue;
                        float threshold = (dx != 0 && dz != 0) ? reposeStep * 1.414f : reposeStep;
                        float nbH = ReadGridWorldY(nx, nz, f.support, band);
                        if (curH - nbH <= threshold || nbH >= bestH) continue;

                        Vector3 candidateWorld = new Vector3(GridToWorld(nx), nbH, GridToWorld(nz));
                        if (IsBlockedByStandingWall(candidateWorld)) continue;
                        bestH = nbH;
                        bestDx = dx;
                        bestDz = dz;
                    }
                }

                if (bestDx == 0 && bestDz == 0) break;
                Vector3 slideDir = new Vector3(bestDx, 0f, bestDz).normalized;
                f.position += slideDir * (GridStep * .95f);
                if (band == 0) f.support = Surface(new Vector3(f.position.x, f.position.y + .25f, f.position.z));
                Vector3 slopeAxis = Vector3.Cross(Vector3.up, slideDir);
                f.rotation = Quaternion.AngleAxis(6f, slopeAxis) * f.rotation;
            }
        }

        // Subsequent hits may remove the roof, floor, or plinth holding a settled pile.
        private void CheckSupports(Vector3 house)
        {
            for (int i = perched.Count - 1; i >= 0; i--)
            {
                var f = perched[i];
                if ((f.position - house).sqrMagnitude > 16f * 16f) continue;
                float newSurface = Surface(f.position);
                if (newSurface >= f.support - .06f) continue;

                int band = StoryBand(f.support);
                float clearRad = Mathf.Max(.25f, Mathf.Max(f.extents.x, f.extents.z));
                int gx0 = WorldToGrid(f.position.x - clearRad), gx1 = WorldToGrid(f.position.x + clearRad);
                int gz0 = WorldToGrid(f.position.z - clearRad), gz1 = WorldToGrid(f.position.z + clearRad);
                for (int gz = gz0; gz <= gz1; gz++)
                {
                    for (int gx = gx0; gx <= gx1; gx++)
                    {
                        if (band == 0) groundHeights[gz * GridSize + gx] = 0f;
                        else perchedHeights.Remove(new Vector3Int(gx, band, gz));

                        var bKey = BurialKey(gx, gz, band);
                        if (cellBurials.TryGetValue(bKey, out var buriedList))
                        {
                            for (int b = 0; b < buriedList.Count; b++)
                                if (buriedList[b].buried) buriedList[b].batch.SetBuried(buriedList[b].group, false);
                            buriedList.Clear();
                        }
                    }
                }

                f.age = f.quiet = f.contactTime = 0f;
                f.releaseDelay = 0f;
                f.released = true;
                f.landed = false;
                f.velocity = Vector3.zero;
                f.spin = Random.insideUnitSphere * 2.2f;
                f.batch.SetBuried(f.group, false);
                f.batch.SetPose(f.group, f.position, f.rotation, false, 90);
                flying.Add(f);
                DroppedAgain += f.count;
                Settled -= f.count;
                perched[i] = perched[perched.Count - 1];
                perched.RemoveAt(perched.Count - 1);
            }
        }

        private void Land(ref Flight f, float support)
        {
            f.support = support;
            Vector3 heapNormal = SampleHeapNormal(f.position, f.extents, f.material, support);
            f.restRotation = ComputeHeapRestRotation(f.rotation, f.extents, f.material, heapNormal);
            f.contactTime = .001f;
            float pileY = SampleQuickFootprintFloor(f.position, in f.rotation, in f.extents, support);
            f.position.y = Mathf.Max(f.position.y, pileY + HalfHeight(in f.rotation, in f.extents));
        }

        private bool Settle(ref Flight f)
        {
            Release(ref f);
            f.support = Surface(new Vector3(f.position.x, f.position.y + .15f, f.position.z));
            SlumpDownTalus(ref f);

            // Align resting rotation to the underlying 3D rubble slope normal (eliminating upright tombstone slabs!).
            Vector3 heapNormal = SampleHeapNormal(f.position, f.extents, f.material, f.support);
            f.rotation = ComputeHeapRestRotation(f.rotation, f.extents, f.material, heapNormal);

            int sampleCount = GatherOrientedFootprint(f.position, in f.rotation, in f.extents, f.support,
                out float vertHalf, out float settledCenterY);

            if (f.position.y > settledCenterY + .22f && f.age < 5.0f)
            {
                f.contactTime = 0f;
                f.velocity = Vector3.zero;
                return false;
            }

            f.position.y = settledCenterY;
            int band = StoryBand(f.support);

            // Deposit compact, grounded volume into the 20cm heightfield without inflating phantom air under overhanging edges!
            bool isSolidPlate = (f.material == 1 || f.material == 2 || f.material == 3) && sampleCount >= 3;
            float rawVol = f.solidVolume > 0f ? f.solidVolume : (8f * f.extents.x * f.extents.y * f.extents.z);
            float targetBulkedVol = rawVol * (f.material == 5 ? .16f : RubbleBulking);

            if (isSolidPlate || sampleCount >= 4)
            {
                for (int s = 0; s < sampleCount; s++)
                {
                    var smp = scratchFootprint[s];
                    float slabTopY = settledCenterY + smp.dy + vertHalf * .86f;
                    // Never write tall columns of empty air into the heightfield under overhanging slab corners!
                    float maxCellRise = smp.cellH + vertHalf * 1.78f + .025f;
                    float newTop = Mathf.Min(slabTopY, maxCellRise);
                    if (newTop > smp.cellH)
                        WriteGridWorldY(smp.gx, smp.gz, newTop, band);
                }
            }
            else
            {
                float weightSum = 0f;
                for (int s = 0; s < sampleCount; s++) weightSum += scratchFootprint[s].weight;
                float invWeightSum = weightSum > 1e-5f ? 1f / weightSum : 1f / sampleCount;

                for (int s = 0; s < sampleCount; s++)
                {
                    var smp = scratchFootprint[s];
                    float cellDeltaH = (targetBulkedVol * (smp.weight * invWeightSum)) / GridCellArea;
                    float maxTop = settledCenterY + smp.dy + vertHalf * .90f;
                    float newTop = Mathf.Min(maxTop, smp.cellH + cellDeltaH);
                    if (newTop > smp.cellH)
                        WriteGridWorldY(smp.gx, smp.gz, newTop, band);
                }
            }

            byte settledDust = (byte)Mathf.Clamp(Mathf.RoundToInt(42f + (1f - Mathf.Clamp01((f.position.y - ground) * .45f)) * 48f), 24, 105);
            f.batch.SetPose(f.group, f.position, f.rotation, true, settledDust);

            // Conservative deep-interior burial tracking (only loose dense masonry, never hollow bridging slabs!).
            if (band == 0)
            {
                int cGx = WorldToGrid(f.position.x), cGz = WorldToGrid(f.position.z);
                float centerTop = ReadGridWorldY(cGx, cGz, f.support, 0);

                float maxExt = Mathf.Max(f.extents.x, Mathf.Max(f.extents.y, f.extents.z));
                var bKey = BurialKey(cGx, cGz, 0);
                if (!isSolidPlate && cellBurials.TryGetValue(bKey, out var existingList) && existingList.Count > 0)
                {
                    float minNb = centerTop;
                    if (cGx > 0 && cGx < GridSize - 1 && cGz > 0 && cGz < GridSize - 1)
                    {
                        minNb = Mathf.Min(minNb, ReadGridWorldY(cGx - 1, cGz, ground, 0));
                        minNb = Mathf.Min(minNb, ReadGridWorldY(cGx + 1, cGz, ground, 0));
                        minNb = Mathf.Min(minNb, ReadGridWorldY(cGx, cGz - 1, ground, 0));
                        minNb = Mathf.Min(minNb, ReadGridWorldY(cGx, cGz + 1, ground, 0));
                    }
                    for (int b = 0; b < existingList.Count; b++)
                    {
                        var cand = existingList[b];
                        if (!cand.buried && centerTop - cand.topY > .48f && minNb - cand.topY > .36f)
                        {
                            cand.buried = true;
                            cand.batch.SetBuried(cand.group, true);
                            existingList[b] = cand;
                        }
                    }
                }
                if (maxExt < .18f)
                {
                    if (!cellBurials.TryGetValue(bKey, out var list))
                    {
                        list = new List<BuriedCandidate>(6);
                        cellBurials[bKey] = list;
                    }
                    if (list.Count < 10)
                        list.Add(new BuriedCandidate { batch = f.batch, group = f.group, topY = f.position.y + vertHalf, buried = false });
                }
            }

            if (f.support > ground + .03f) perched.Add(f);
            Settled += f.count;
            return true;
        }

        private void StepMacroMonoliths(float dt)
        {
            for (int i = macroFlying.Count - 1; i >= 0; i--)
            {
                MacroFlight m = macroFlying[i];
                m.age += dt;

                if (!m.released)
                {
                    if (m.age < m.releaseDelay)
                    {
                        // Pre-collapse structural groan: slight downward sag + micro-tremor along the fracture seam.
                        float t = m.age / Mathf.Max(.01f, m.releaseDelay);
                        float sag = t * t * .024f;
                        Vector3 tremor = Random.insideUnitSphere * (.0045f * t);
                        m.position = m.basePosition + Vector3.down * sag + tremor;
                        UpdateMacroSlicePoses(in m);
                        macroFlying[i] = m;
                        continue;
                    }
                    m.released = true;
                    m.position = m.basePosition + Vector3.down * .024f;
                    m.body = PopMacroBody(in m);
                    EmitTrickle(m.position - Vector3.up * (m.extents.y * .85f));
                }

                bool shatterNow = false;
                if (m.body != null)
                {
                    m.position = m.body.transform.position;
                    m.rotation = m.body.transform.rotation;
                    Vector3 vel = m.body.linearVelocity;
                    m.spin = m.body.angularVelocity;
                    float hh = HalfHeight(in m.rotation, in m.extents);
                    float floorY = SampleQuickFootprintFloor(m.position, in m.rotation, in m.extents, ground);
                    // Detect hard impact against ground, lower slab, or growing rubble pile
                    bool hitFloor = m.position.y - hh <= floorY + .16f && m.age > m.releaseDelay + .10f;
                    bool sharpDecel = m.prevVelY < -2.1f && vel.y > m.prevVelY * .52f;
                    m.prevVelY = vel.y;
                    m.velocity = vel;
                    shatterNow = hitFloor || sharpDecel || m.body.IsSleeping() || m.age > 3.2f;
                }
                else
                {
                    m.velocity += Physics.gravity * dt;
                    m.rotation = Quaternion.Euler(m.spin * (dt * Mathf.Rad2Deg)) * m.rotation;
                    Vector3 delta = m.velocity * dt;
                    float len = delta.magnitude;
                    float hh = HalfHeight(in m.rotation, in m.extents);
                    if (len > .0001f && Physics.Raycast(m.position, delta / len, out var hit, len,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    {
                        m.position = hit.point + hit.normal * .08f;
                        shatterNow = true;
                    }
                    else
                    {
                        m.position += delta;
                        float floorY = SampleQuickFootprintFloor(m.position, in m.rotation, in m.extents, ground);
                        if (m.position.y - hh <= floorY + .08f || m.age > 3.2f)
                            shatterNow = true;
                    }
                }

                if (shatterNow)
                {
                    ShatterMacroMonolith(ref m);
                    macroFlying[i] = macroFlying[macroFlying.Count - 1];
                    macroFlying.RemoveAt(macroFlying.Count - 1);
                }
                else
                {
                    UpdateMacroSlicePoses(in m);
                    macroFlying[i] = m;
                }
            }
        }

        private void UpdateMacroSlicePoses(in MacroFlight m)
        {
            int end = m.sliceStart + m.sliceCount;
            for (int s = m.sliceStart; s < end; s++)
            {
                MicroSlice slice = macroSlices[s];
                m.batch.SetPose(slice.group, m.position + m.rotation * slice.localOffset, m.rotation);
            }
        }

        private void ShatterMacroMonolith(ref MacroFlight m)
        {
            ReleaseBody(ref m.body);
            SecondaryShatters++;

            float impactSpeed = Mathf.Clamp(Mathf.Abs(m.velocity.y) + m.velocity.magnitude * .4f, 1.2f, 8.5f);
            EmitDust(m.position, Mathf.Clamp(m.extents.magnitude * 1.15f, .9f, 2.8f),
                Mathf.Clamp(m.sliceCount * 2, 8, 28), .52f, Vector3.up * .4f);
            EmitGrit(m.position, Vector3.up, Mathf.Clamp(m.extents.magnitude, .7f, 2.0f), Mathf.Clamp(m.sliceCount * 2, 6, 24));
            AddGroundMark(new Vector3(m.position.x, ground, m.position.z), Mathf.Clamp(m.extents.magnitude * 1.4f, 1.5f, 5.5f), 0f, .42f);

            int end = m.sliceStart + m.sliceCount;
            int physBudget = Mathf.Min(2, available.Count > 24 ? 2 : 0);
            for (int s = m.sliceStart; s < end; s++)
            {
                MicroSlice slice = macroSlices[s];
                Vector3 worldPos = m.position + m.rotation * slice.localOffset;
                float slicePile = Floor(worldPos, ground);
                worldPos.y = Mathf.Max(worldPos.y, slicePile + slice.extents.y + .03f);
                Vector3 radial = worldPos - m.position;
                radial.y = Mathf.Abs(radial.y) * .25f + .18f;
                radial = radial.sqrMagnitude > 1e-4f ? radial.normalized : Random.onUnitSphere;

                Vector3 subVel = new Vector3(m.velocity.x * .45f, Mathf.Abs(m.velocity.y) * .16f, m.velocity.z * .45f)
                    + (radial + m.outward * .35f + Random.insideUnitSphere * .35f) * (impactSpeed * Random.Range(.28f, .62f));

                var sub = new Flight
                {
                    batch = m.batch,
                    group = slice.group,
                    count = slice.count,
                    material = slice.material,
                    basePosition = worldPos,
                    position = worldPos,
                    rotation = m.rotation,
                    extents = slice.extents,
                    velocity = subVel,
                    spin = m.spin * .5f + Random.insideUnitSphere * (2.5f + impactSpeed * .65f),
                    releaseDelay = 0f,
                    solidVolume = slice.solidVolume,
                    released = true
                };

                if (physBudget > 0 && slice.count >= 6 && available.Count > 16)
                {
                    EnableBody(ref sub);
                    physBudget--;
                }
                sub.batch.SetPose(sub.group, sub.position, sub.rotation);
                flying.Add(sub);
            }
        }

        private readonly List<int> ballisticIndices = new List<int>(1024);

        public void Step(float dt, Camera cam = null, Vector3 sunDir = default)
        {
            if (sunDir.sqrMagnitude < .01f) sunDir = new Vector3(-.4f, -.78f, -.47f);

            // Update transient flash lights and expanding shockwave shells.
            for (int i = 0; i < flashes.Length; i++)
            {
                if (!flashes[i].light.enabled) continue;
                flashes[i].age += dt;
                float t = flashes[i].age / flashes[i].duration;
                if (t >= 1f) flashes[i].light.enabled = false;
                else flashes[i].light.intensity = flashes[i].peakIntensity * (1f - t) * (1f - t);
            }
            for (int i = 0; i < rings.Length; i++)
            {
                if (!rings[i].transform.gameObject.activeSelf) continue;
                rings[i].age += dt;
                float t = rings[i].age / rings[i].duration;
                if (t >= 1f)
                {
                    rings[i].transform.gameObject.SetActive(false);
                }
                else
                {
                    float ease = 1f - (1f - t) * (1f - t);
                    rings[i].transform.localScale = Vector3.one * (Mathf.Lerp(.5f, rings[i].maxRadius * 2f, ease));
                    rings[i].props.SetColor("_Tint", new Color(.86f, .83f, .77f, .32f * (1f - t) * (1f - t)));
                    rings[i].renderer.SetPropertyBlock(rings[i].props);
                }
            }

            // 1. Step cascading & toppling macro wall monoliths (releasing & shattering into micro-flights).
            StepMacroMonoliths(dt);
            if (macroFlying.Count == 0 && macroSlices.Count > 0)
                macroSlices.Clear();

            // 2. Gather ballistic fragments for parallel Burst/Job kinematics + batched RaycastCommand.
            ballisticIndices.Clear();
            for (int i = 0; i < flying.Count; i++)
            {
                Flight f = flying[i];
                f.age += dt;

                if (!f.released)
                {
                    if (f.age < f.releaseDelay)
                    {
                        float t = f.age / Mathf.Max(.01f, f.releaseDelay);
                        f.position = f.basePosition + Vector3.down * (t * t * .018f) + Random.insideUnitSphere * (.003f * t);
                        f.batch.SetPose(f.group, f.position, f.rotation);
                        flying[i] = f;
                        continue;
                    }
                    f.released = true;
                    f.position = f.basePosition + Vector3.down * .018f;
                    if (available.Count > 0 && f.material != 5 && f.extents.sqrMagnitude > .018f)
                        EnableBody(ref f);
                }

                flying[i] = f;
                if (f.body == null && f.contactTime <= 0f)
                    ballisticIndices.Add(i);
            }

            if (ballisticIndices.Count > 0)
                RunBatchedBallistics(dt);

            // 3. Finalize PhysX bodies, landing Slerp, settling, and landing dust puffs.
            for (int i = flying.Count - 1; i >= 0; i--)
            {
                Flight f = flying[i];
                if (!f.released) continue;

                bool done = false;
                float hh;
                if (f.body != null)
                {
                    f.position = f.body.transform.position;
                    f.rotation = f.body.transform.rotation;
                    f.velocity = f.body.linearVelocity;
                    f.spin = f.body.angularVelocity;
                    hh = HalfHeight(in f.rotation, in f.extents);

                    // Collide active PhysX bodies against the live settled rubble heap so slabs & bricks
                    // never sink through existing rubble piles down to y = ground while still simulating!
                    float liveSupport = f.position.y - ground < 1.1f ? Surface(new Vector3(f.position.x, f.position.y + .2f, f.position.z)) : ground;
                    if (liveSupport <= ground + .85f)
                    {
                        float pileTop = SampleQuickFootprintFloor(f.position, in f.rotation, in f.extents, liveSupport);
                        if (pileTop > liveSupport + .025f && f.position.y - hh < pileTop)
                        {
                            f.position.y = pileTop + hh;
                            if (f.velocity.y < -1.4f && f.age < 2.2f)
                            {
                                f.velocity.y = -f.velocity.y * .15f;
                                f.velocity.x *= .55f;
                                f.velocity.z *= .55f;
                                f.spin *= .58f;
                                f.body.transform.position = f.position;
                                f.body.position = f.position;
                                f.body.linearVelocity = f.velocity;
                                f.body.angularVelocity = f.spin;
                            }
                            else
                            {
                                Release(ref f);
                                Land(ref f, liveSupport);
                            }
                        }
                    }

                    if (f.body != null)
                    {
                        bool quiet = f.body.IsSleeping() || (f.velocity.sqrMagnitude < .022f && f.spin.sqrMagnitude < .07f);
                        f.quiet = quiet ? f.quiet + dt : 0f;
                        if (f.quiet > .50f)
                        {
                            // Smoothly topple any edge-balanced slabs onto the local heap normal before freezing.
                            float sup = Surface(new Vector3(f.position.x, f.position.y + .15f, f.position.z));
                            Vector3 thin = PrimaryThinAxis(f.extents, f.rotation, f.material, Vector3.up);
                            if (Mathf.Abs((f.rotation * thin).y) < .84f)
                            {
                                Release(ref f);
                                Land(ref f, sup);
                            }
                            else done = true;
                        }
                        else if (f.position.y < ground - .1f || f.age > 4.4f)
                        {
                            Release(ref f);
                            Land(ref f, Surface(new Vector3(f.position.x, Mathf.Max(ground + .2f, f.position.y + .2f), f.position.z)));
                        }
                    }
                }
                else
                {
                    hh = HalfHeight(in f.rotation, in f.extents);
                    if (f.contactTime > 0f)
                    {
                        f.contactTime += dt;
                        f.rotation = Quaternion.Slerp(f.rotation, f.restRotation, Mathf.Min(1f, dt * 14f));
                        float pileFloor = SampleQuickFootprintFloor(f.position, in f.rotation, in f.extents, f.support);
                        f.position.y = pileFloor + HalfHeight(in f.rotation, in f.extents);
                        done = f.contactTime > .26f;
                    }
                    else if (f.age > 5.2f)
                    {
                        Land(ref f, Surface(f.position));
                        done = true;
                    }
                }

                float bottom = f.position.y - hh;
                if (!f.landed && (done || f.contactTime > 0f || (bottom < ground + .055f && f.age > .16f)))
                {
                    f.landed = true;
                    if (f.count > 1 || f.extents.sqrMagnitude > .05f)
                        EmitDust(f.position, Mathf.Clamp(f.extents.magnitude * 1.9f, .34f, 1.45f), 2, .29f);
                }

                if (done) done = Settle(ref f);
                if (!done) f.batch.SetPose(f.group, f.position, f.rotation);

                if (done)
                {
                    int last = flying.Count - 1;
                    flying[i] = flying[last];
                    flying.RemoveAt(last);
                }
                else flying[i] = f;
            }

            foreach (var pile in piles.Values) pile.Draw(cam, sunDir);
        }

        private void RunBatchedBallistics(float dt)
        {
            int count = ballisticIndices.Count;
            var positions = new NativeArray<Vector3>(count, Allocator.TempJob);
            var velocities = new NativeArray<Vector3>(count, Allocator.TempJob);
            var spins = new NativeArray<Vector3>(count, Allocator.TempJob);
            var extents = new NativeArray<Vector3>(count, Allocator.TempJob);
            var rotations = new NativeArray<Quaternion>(count, Allocator.TempJob);
            var materials = new NativeArray<byte>(count, Allocator.TempJob);
            var ages = new NativeArray<float>(count, Allocator.TempJob);
            var halfHeights = new NativeArray<float>(count, Allocator.TempJob);
            var commands = new NativeArray<RaycastCommand>(count, Allocator.TempJob);
            var hits = new NativeArray<RaycastHit>(count, Allocator.TempJob);

            for (int k = 0; k < count; k++)
            {
                Flight f = flying[ballisticIndices[k]];
                positions[k] = f.position;
                velocities[k] = f.velocity;
                spins[k] = f.spin;
                extents[k] = f.extents;
                rotations[k] = f.rotation;
                materials[k] = f.material;
                ages[k] = f.age;
            }

            var kinJob = new BallisticKinematicsJob
            {
                dt = dt,
                gravity = Physics.gravity,
                layerMask = Physics.DefaultRaycastLayers,
                positions = positions,
                velocities = velocities,
                spins = spins,
                extents = extents,
                rotations = rotations,
                materials = materials,
                ages = ages,
                halfHeights = halfHeights,
                commands = commands
            };

            JobHandle kinHandle = kinJob.Schedule(count, 32);
            RaycastCommand.ScheduleBatch(commands, hits, 32, kinHandle).Complete();

            for (int k = 0; k < count; k++)
            {
                int idx = ballisticIndices[k];
                Flight f = flying[idx];
                f.velocity = velocities[k];
                f.rotation = rotations[k];
                float bottom = halfHeights[k];
                RaycastHit hit = hits[k];

                if (hit.collider != null)
                {
                    f.position = hit.point + hit.normal * (hit.normal.y > .65f ? bottom : .025f);
                    if (hit.normal.y > .65f && f.velocity.y <= 0f)
                    {
                        Land(ref f, hit.point.y);
                        flying[idx] = f;
                        continue;
                    }
                    float bounce = f.material == 6 ? .44f : (f.material == 5 ? .22f : .32f);
                    f.velocity = Vector3.Reflect(f.velocity, hit.normal) * bounce;
                }
                else
                {
                    Vector3 nextPos = f.position + f.velocity * dt;
                    // Prevent ballistic bricks from flying horizontally straight inside a tall settled rubble mound.
                    float nextPile = SampleQuickFootprintFloor(nextPos, in f.rotation, in f.extents, ground);
                    if (nextPile > f.position.y - bottom + .22f && f.position.y - ground < nextPile - ground + .35f)
                    {
                        f.velocity.x *= -.25f;
                        f.velocity.z *= -.25f;
                        nextPos.x = f.position.x;
                        nextPos.z = f.position.z;
                    }
                    f.position = nextPos;
                }

                float groundPile = SampleQuickFootprintFloor(f.position, in f.rotation, in f.extents, ground);
                if (f.velocity.y <= 0f && f.position.y <= groundPile + bottom)
                    Land(ref f, Surface(new Vector3(f.position.x, f.position.y + .15f, f.position.z)));

                flying[idx] = f;
            }

            positions.Dispose();
            velocities.Dispose();
            spins.Dispose();
            extents.Dispose();
            rotations.Dispose();
            materials.Dispose();
            ages.Dispose();
            halfHeights.Dispose();
            commands.Dispose();
            hits.Dispose();
        }

        public void Clear()
        {
            for (int i = 0; i < flying.Count; i++)
            {
                var f = flying[i];
                Release(ref f);
            }
            for (int i = 0; i < macroFlying.Count; i++)
            {
                var m = macroFlying[i];
                ReleaseBody(ref m.body);
            }
            flying.Clear();
            macroFlying.Clear();
            macroSlices.Clear();
            perched.Clear();
            if (maxDirtyGx >= minDirtyGx)
            {
                int width = maxDirtyGx - minDirtyGx + 1;
                for (int gz = minDirtyGz; gz <= maxDirtyGz; gz++)
                    Array.Clear(groundHeights, gz * GridSize + minDirtyGx, width);
            }
            minDirtyGx = minDirtyGz = GridSize;
            maxDirtyGx = maxDirtyGz = -1;
            perchedHeights.Clear();
            cellBurials.Clear();
            foreach (var pile in piles.Values) pile.Dispose();
            piles.Clear();

            Parts = Bricks = Plates = Settled = DroppedAgain = SecondaryShatters = 0;
            dust.Clear();
            sparks.Clear();
            grit.Clear();

            for (int i = 0; i < flashes.Length; i++)
                if (flashes[i].light != null) flashes[i].light.enabled = false;
            for (int i = 0; i < rings.Length; i++)
                if (rings[i].transform != null) rings[i].transform.gameObject.SetActive(false);

            groundMarkCount = groundMarkCursor = 0;
            if (floorMaterial != null) floorMaterial.SetFloat("_GroundMarkCount", 0f);
        }

        public void Dispose() => Clear();
    }
}
