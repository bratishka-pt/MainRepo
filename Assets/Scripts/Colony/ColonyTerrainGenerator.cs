using System;
using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    [Flags]
    public enum TerrainFeatureFlags : byte
    {
        None = 0,
        BorderMountain = 1 << 0,
        Water = 1 << 1,
        Rock = 1 << 2,
        RockClearance = 1 << 3,
        Riverbed = 1 << 4,
        MoistGround = 1 << 5,
        CanyonWall = 1 << 6,
        CanyonFloor = 1 << 7
    }

    public readonly struct RockPlacement
    {
        public readonly Vector3 Position;
        public readonly Vector3 Scale;
        public readonly Quaternion Rotation;
        public readonly int MeshVariant;
        public readonly Color Tint;
        public readonly float Radius;
        public readonly float TopY;

        public RockPlacement(Vector3 position, Vector3 scale, Quaternion rotation, int meshVariant, Color tint, float radius, float topY)
        {
            Position = position;
            Scale = scale;
            Rotation = rotation;
            MeshVariant = meshVariant;
            Tint = tint;
            Radius = radius;
            TopY = topY;
        }
    }

    public readonly struct PondPlacement
    {
        public readonly float CenterX;
        public readonly float CenterZ;
        public readonly float RadiusX;
        public readonly float RadiusZ;
        public readonly float WaterY;

        public PondPlacement(float centerX, float centerZ, float radiusX, float radiusZ, float waterY)
        {
            CenterX = centerX;
            CenterZ = centerZ;
            RadiusX = radiusX;
            RadiusZ = radiusZ;
            WaterY = waterY;
        }
    }

    // A spring-fed channel with a shallow grade and a closed basin at either end.
    // The layout is saved separately so old colonies keep their base seed and terrain edits.
    internal sealed class ColonyRiver
    {
        private readonly float halfLength;
        private const float OuterBank = 14f;
        internal const float BoundsRadius = 68f;
        internal readonly int Layout;
        internal readonly Vector2 Center;
        private readonly Vector2 along, across;
        private readonly float level, grade, phase;

        private ColonyRiver(GeneratedTerrainData data, int layout, float flatRadius)
        {
            Layout = layout;
            int index = layout - 1;
            float angle = (index % 16) * (Mathf.PI / 8f) + (data.Seed & 255) * 0.02454f;
            across = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            along = new Vector2(across.y, -across.x);
            // Try a shorter spring in the same valley before moving farther from the colony.
            halfLength = (index / 16) % 2 == 0 ? 47f : 24f;
            Center = data.StartWorldPos + across * (flatRadius + 23f + 18f * (index / 32));
            phase = (data.Seed & 1023) * 0.00614f + index;
            float step = data.MapSize / (data.Resolution - 1);
            float Height(Vector2 p) => ColonyTerrainGenerator.SampleHeightBilinear(data.BaseMeters,
                data.Resolution, data.TerrainOrigin, step, p.x, p.y);
            float start = Height(Center - along * halfLength);
            float end = Height(Center + along * halfLength);
            level = (start + end + 2f * Height(Center)) * 0.25f - 0.55f;
            grade = Mathf.Clamp((end - start) / (2f * halfLength), -0.035f, 0.035f);
        }

        private float Bend(float t) => 4f * Mathf.Sin(0.083f * t + phase) + 1.6f * Mathf.Sin(0.151f * t - phase);
        private float Width(float t) => 3.6f + 0.55f * Mathf.Cos(0.16f * t + phase)
            + 1.4f * Mathf.SmoothStep(0f, 1f, (Mathf.Abs(t) - halfLength + 11f) / 11f);

        private float Distance(Vector2 p, out float t)
        {
            Vector2 v = p - Center;
            float longitudinal = Vector2.Dot(v, along);
            t = Mathf.Clamp(longitudinal, -halfLength, halfLength);
            float lateral = Vector2.Dot(v, across) - Bend(t);
            float end = longitudinal - t;
            return Mathf.Sqrt(lateral * lateral + end * end);
        }

        internal bool NearChannel(Vector2 p) => Distance(p, out _) < 9f;

        internal bool TryLevel(Vector2 p, out float waterY)
        {
            waterY = 0f;
            if ((p - Center).sqrMagnitude > BoundsRadius * BoundsRadius || Distance(p, out float t) > 7f)
                return false;
            waterY = level + grade * t;
            return true;
        }

        // Skip all previously occupied terrain, including the interpolation fringe.
        private bool Fits(GeneratedTerrainData data, ColonyState colony, IReadOnlyList<TerrainDeltaEntry> deltas,
            Vector2 origin, float cellSize, float step)
        {
            bool Near(float x, float z, float extra = 0f) =>
                Distance(origin + new Vector2(x, z) * cellSize, out _) < OuterBank + 2f * step + extra;
            if (colony != null)
            {
                foreach (ColonyBuilding site in colony.buildings)
                {
                    ColonyFootprint lot = site.Footprint;
                    if (Near(lot.X, lot.Z, (lot.Width + lot.Depth) * cellSize * 0.5f) ||
                        Near(lot.EntranceX, lot.EntranceZ)) return false;
                }
                foreach (ColonyTrail trail in colony.logistics.trails)
                    if (Near(trail.x, trail.z)) return false;
                foreach (ColonyPerson person in colony.logistics.people)
                    if (Near(person.x, person.z)) return false;
                if (colony.soil != null)
                    foreach (long cell in colony.soil.brokenCells)
                        if (Near((int)cell, (int)(cell >> 32))) return false;
            }
            if (deltas != null)
                foreach (TerrainDeltaEntry edit in deltas)
                    if (Distance(new Vector2(data.TerrainOrigin.x + edit.x * step,
                        data.TerrainOrigin.z + edit.z * step), out _) < OuterBank + step * 2f) return false;
            foreach (RockPlacement rock in data.Rocks)
            {
                Vector2 pos = new Vector2(rock.Position.x, rock.Position.z);
                if ((pos - Center).sqrMagnitude < 80f * 80f &&
                    Distance(pos, out _) < OuterBank + rock.Radius) return false;
            }
            foreach (PondPlacement pond in data.Ponds)
                if (Distance(new Vector2(pond.CenterX, pond.CenterZ), out _) <
                    OuterBank + Mathf.Max(pond.RadiusX, pond.RadiusZ)) return false;
            return true;
        }

        internal static ColonyRiver Create(GeneratedTerrainData data, float flatRadius, int savedLayout,
            ColonyState colony, IReadOnlyList<TerrainDeltaEntry> deltas, Vector2 origin, float cellSize)
        {
            if (savedLayout < 0) return null;
            float step = data.MapSize / (data.Resolution - 1);
            ColonyRiver best = null;
            if (savedLayout > 0)
                best = new ColonyRiver(data, savedLayout, flatRadius);
            else
            {
                // Pick the gentlest free valley in the nearest available ring.
                float score = float.MaxValue;
                for (int id = 1; id <= 640; id++)
                {
                    if (best != null && (id - 1) % 16 == 0) break;
                    var candidate = new ColonyRiver(data, id, flatRadius);
                    if (!candidate.Fits(data, colony, deltas, origin, cellSize, step)) continue;
                    float cost = candidate.Shape(data, step, false);
                    if (cost >= score) continue;
                    best = candidate;
                    score = cost;
                }
            }
            best?.Shape(data, step, true);
            return best;
        }

        private float Shape(GeneratedTerrainData data, float step, bool apply)
        {
            int res = data.Resolution;
            int cx = Mathf.RoundToInt((Center.x - data.TerrainOrigin.x) / step);
            int cz = Mathf.RoundToInt((Center.y - data.TerrainOrigin.z) / step);
            int radius = Mathf.CeilToInt(BoundsRadius / step);
            float cost = 0f;
            for (int z = Mathf.Max(0, cz - radius); z <= Mathf.Min(res - 1, cz + radius); z++)
            {
                for (int x = Mathf.Max(0, cx - radius); x <= Mathf.Min(res - 1, cx + radius); x++)
                {
                    var p = new Vector2(data.TerrainOrigin.x + x * step, data.TerrainOrigin.z + z * step);
                    float d = Distance(p, out float t);
                    if (d >= OuterBank) continue;
                    int i = z * res + x;
                    if (!apply && (data.FeatureMask[i] & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.Water |
                        TerrainFeatureFlags.CanyonWall | TerrainFeatureFlags.CanyonFloor)) != 0) return float.MaxValue;
                    float shore = d - Width(t);
                    float bed = level + grade * t + Mathf.Clamp(shore * 0.32f, -1.15f, 0.65f);
                    float blend = Mathf.SmoothStep(0f, 1f, (OuterBank - d) / (OuterBank - 8f));
                    float h = Mathf.Lerp(data.BaseMeters[i], bed, blend);
                    cost += Mathf.Abs(h - data.BaseMeters[i]);
                    if (!apply) continue;
                    data.BaseMeters[i] = h;
                    data.NormalizedHeights[z, x] = h / data.MaxHeight;
                    data.MoistureField[i] = Mathf.Max(blend, data.MoistureField[i]);
                    if (shore <= 0f) data.FeatureMask[i] |= TerrainFeatureFlags.Water | TerrainFeatureFlags.Riverbed;
                    else if (shore < 3f) data.FeatureMask[i] |= TerrainFeatureFlags.MoistGround;
                }
            }
            return cost;
        }

        internal Mesh WaterMesh()
        {
            const int segments = 112;
            var vertices = new Vector3[(segments + 1) * 2];
            var triangles = new int[segments * 6];
            for (int k = 0; k <= segments; k++)
            {
                float t = Mathf.Lerp(-halfLength - 7f, halfLength + 7f, k / (float)segments);
                float clamped = Mathf.Clamp(t, -halfLength, halfLength);
                Vector2 mid = along * t + across * Bend(clamped);
                Vector2 edge = across * (Width(clamped) + 2f);
                int i = k * 2;
                float y = level + clamped * grade;
                vertices[i] = new Vector3(mid.x - edge.x, y, mid.y - edge.y);
                vertices[i + 1] = new Vector3(mid.x + edge.x, y, mid.y + edge.y);
                if (k == segments) continue;
                int j = k * 6;
                triangles[j] = i; triangles[j + 1] = i + 1; triangles[j + 2] = i + 2;
                triangles[j + 3] = i + 1; triangles[j + 4] = i + 3; triangles[j + 5] = i + 2;
            }
            return new Mesh { name = "Argyrea river", vertices = vertices, triangles = triangles };
        }
    }

    public sealed class GeneratedTerrainData
    {
        public int Seed;
        public int GeneratorVersion;
        public int Resolution;
        public float MapSize;
        public float MaxHeight;
        public Vector3 TerrainOrigin;
        public Vector2 StartWorldPos;
        public float StartElevation;
        public float[,] NormalizedHeights; // [z, x] for Unity TerrainData.SetHeights
        public float[] BaseMeters;         // [z * res + x] in world meters
        public TerrainFeatureFlags[] FeatureMask; // [z * res + x]
        public float[] BiomeMacroField;    // [z * res + x] deterministic smooth 0..1 noise for biome patches
        public float[] MoistureField;      // [z * res + x] smooth proximity to water / dry riverbeds (0..1)
        public List<PondPlacement> Ponds = new List<PondPlacement>();
        public List<RockPlacement> Rocks = new List<RockPlacement>();
        public ulong BaseHeightChecksum;
    }

    /// <summary>
    /// Fully deterministic pure-C# procedural terrain & biome generator.
    /// Compact feature scale tailored so 1x1m buildings read clearly next to canyons, hills, and rocks.
    /// </summary>
    public static class ColonyTerrainGenerator
    {
        private struct DeterministicRng
        {
            private ulong state;

            public DeterministicRng(int seed)
            {
                state = (ulong)(uint)seed ^ 0x9E3779B97F4A7C15UL;
                if (state == 0)
                    state = 0xD1B54A32D192ED03UL;
            }

            public ulong NextU64()
            {
                ulong z = (state += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }

            public float NextFloat() => (NextU64() >> 40) * (1f / 16777216f);
            public float Range(float min, float max) => min + NextFloat() * (max - min);

            public int RangeInt(int minInclusive, int maxExclusive)
            {
                if (maxExclusive <= minInclusive) return minInclusive;
                return minInclusive + (int)(NextU64() % (ulong)(maxExclusive - minInclusive));
            }
        }

        private sealed class DeterministicPerlin
        {
            private readonly byte[] perm = new byte[512];
            private readonly float offsetX;
            private readonly float offsetZ;

            public DeterministicPerlin(ref DeterministicRng rng)
            {
                byte[] p = new byte[256];
                for (int i = 0; i < 256; i++) p[i] = (byte)i;
                for (int i = 255; i > 0; i--)
                {
                    int j = rng.RangeInt(0, i + 1);
                    byte tmp = p[i];
                    p[i] = p[j];
                    p[j] = tmp;
                }
                for (int i = 0; i < 512; i++) perm[i] = p[i & 255];
                offsetX = rng.Range(-1000f, 1000f);
                offsetZ = rng.Range(-1000f, 1000f);
            }

            public float Sample(float x, float z)
            {
                x += offsetX;
                z += offsetZ;
                int xi = FastFloor(x);
                int zi = FastFloor(z);
                float xf = x - xi;
                float zf = z - zi;
                int X = xi & 255;
                int Z = zi & 255;

                float u = Fade(xf);
                float v = Fade(zf);

                int aa = perm[perm[X] + Z];
                int ab = perm[perm[X] + Z + 1];
                int ba = perm[perm[X + 1] + Z];
                int bb = perm[perm[X + 1] + Z + 1];

                float x1 = Lerp(Grad(aa, xf, zf), Grad(ba, xf - 1f, zf), u);
                float x2 = Lerp(Grad(ab, xf, zf - 1f), Grad(bb, xf - 1f, zf - 1f), u);
                return Lerp(x1, x2, v) * 0.5f + 0.5f;
            }

            public float Fbm(float x, float z, int octaves, float lacunarity = 2.03f, float persistence = 0.5f)
            {
                float sum = 0f;
                float amp = 1f;
                float freq = 1f;
                float norm = 0f;
                for (int i = 0; i < octaves; i++)
                {
                    sum += Sample(x * freq, z * freq) * amp;
                    norm += amp;
                    amp *= persistence;
                    freq *= lacunarity;
                }
                return sum / norm;
            }

            public float Ridged(float x, float z, int octaves)
            {
                float sum = 0f;
                float amp = 1f;
                float freq = 1f;
                float norm = 0f;
                for (int i = 0; i < octaves; i++)
                {
                    float n = Sample(x * freq, z * freq);
                    float r = 1f - Math.Abs(n * 2f - 1f);
                    sum += r * r * amp;
                    norm += amp;
                    amp *= 0.5f;
                    freq *= 2.1f;
                }
                return sum / norm;
            }

            private static int FastFloor(float v) => v >= 0f ? (int)v : (int)v - 1;
            private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
            private static float Lerp(float a, float b, float t) => a + (b - a) * t;

            private static float Grad(int hash, float x, float z)
            {
                switch (hash & 7)
                {
                    case 0: return x + z;
                    case 1: return -x + z;
                    case 2: return x - z;
                    case 3: return -x - z;
                    case 4: return x * 1.41421356f;
                    case 5: return -x * 1.41421356f;
                    case 6: return z * 1.41421356f;
                    default: return -z * 1.41421356f;
                }
            }
        }

        public static GeneratedTerrainData Generate(ColonyWorldSettings settings, int seed, Vector2 startWorldPos)
        {
            int res = settings.SanitizedHeightmapResolution();
            float mapSize = Mathf.Max(500f, settings.mapSize);
            float maxHeight = Mathf.Max(150f, settings.maxTerrainHeight);
            Vector3 origin = new Vector3(startWorldPos.x - mapSize * 0.5f, 0f, startWorldPos.y - mapSize * 0.5f);
            float step = mapSize / (res - 1);

            var rng = new DeterministicRng(seed);
            var largeNoise = new DeterministicPerlin(ref rng);
            var mediumNoise = new DeterministicPerlin(ref rng);
            var fineNoise = new DeterministicPerlin(ref rng);
            var escarpNoise = new DeterministicPerlin(ref rng);
            var warpNoise = new DeterministicPerlin(ref rng);
            var ridgeNoise = new DeterministicPerlin(ref rng);
            var biomeNoise = new DeterministicPerlin(ref rng);

            int total = res * res;
            float[] heights = new float[total];
            byte[] cliffMask = new byte[total];
            var features = new TerrainFeatureFlags[total];
            float[] biomeMacro = new float[total];
            float[] moisture = new float[total];

            float invLarge = 1f / Mathf.Max(40f, settings.largeNoiseScale);
            float invMed = 1f / Mathf.Max(20f, settings.mediumNoiseScale);
            float invFine = 1f / Mathf.Max(8f, settings.fineNoiseScale);
            float invEscarp = 1f / Mathf.Max(60f, settings.largeNoiseScale * 0.72f);
            float invBiome = 1f / Mathf.Max(60f, settings.biomeNoiseScale);
            float warpAmp = Mathf.Max(20f, settings.largeNoiseScale * 0.22f);

            float minInterior = float.MaxValue;
            float maxInterior = float.MinValue;
            float borderW = Mathf.Clamp(settings.borderMountainWidth, 80f, mapSize * 0.25f);

            for (int iz = 0; iz < res; iz++)
            {
                float lz = iz * step;
                float wz = origin.z + lz;
                int row = iz * res;
                for (int ix = 0; ix < res; ix++)
                {
                    float lx = ix * step;
                    float wx = origin.x + lx;

                    float warpX = (warpNoise.Sample(wx * invLarge * 0.85f, wz * invLarge * 0.85f) - 0.5f) * warpAmp;
                    float warpZ = (warpNoise.Sample(wx * invLarge * 0.85f + 37.3f, wz * invLarge * 0.85f - 19.7f) - 0.5f) * warpAmp;
                    float sx = wx + warpX;
                    float sz = wz + warpZ;

                    float nLarge = largeNoise.Fbm(sx * invLarge, sz * invLarge, 3, 2.0f, 0.45f);
                    float nMed = mediumNoise.Fbm(sx * invMed, sz * invMed, 3, 2.05f, 0.48f);
                    float nFine = fineNoise.Fbm(wx * invFine, wz * invFine, 2, 2.1f, 0.45f);

                    // Large smooth biome patch field (curved organic regions, never small noisy confetti).
                    float bPatch = biomeNoise.Fbm((wx + warpX * 0.7f) * invBiome, (wz + warpZ * 0.7f) * invBiome, 3, 2.05f, 0.45f);
                    biomeMacro[row + ix] = bPatch;

                    float baseShape = nLarge * (1f - settings.mediumNoiseWeight) + nMed * settings.mediumNoiseWeight;

                    // Broaden and flatten lowlands so buildable pockets occur frequently between hills.
                    float shaped = baseShape;
                    if (shaped < 0.40f)
                    {
                        float t = shaped / 0.40f;
                        float flatLow = 0.14f + t * t * 0.26f;
                        shaped = Mathf.Lerp(shaped, flatLow, 0.68f);
                    }

                    // Flatten plateau tops with rounded shoulders.
                    float plateauT = 0f;
                    if (shaped > settings.plateauThreshold)
                    {
                        float over = shaped - settings.plateauThreshold;
                        float compressed = over * (1f - settings.plateauFlatness);
                        float blend = SmoothStep(0f, 0.075f, over);
                        shaped = Mathf.Lerp(shaped, settings.plateauThreshold + compressed, blend);
                        plateauT = blend;
                    }

                    // Localized sharp escarpments on a fraction of plateau-to-basin boundaries.
                    float eMask = escarpNoise.Sample(wx * invEscarp + 11.4f, wz * invEscarp - 7.1f);
                    float eThreshold = 1f - settings.escarpmentCoverage;
                    if (eMask > eThreshold && shaped > 0.30f && shaped < settings.plateauThreshold + 0.04f)
                    {
                        float eStrength = SmoothStep(eThreshold, Mathf.Min(1f, eThreshold + 0.16f), eMask);
                        float norm = (shaped - 0.30f) / Mathf.Max(0.05f, settings.plateauThreshold - 0.30f);
                        float stepped = SmoothStep(0.36f, 0.64f, norm);
                        float target = 0.30f + stepped * (settings.plateauThreshold - 0.30f);
                        shaped = Mathf.Lerp(shaped, target, eStrength * 0.88f);
                        if (eStrength > 0.35f && norm > 0.30f && norm < 0.70f)
                            cliffMask[row + ix] = 1;
                    }

                    float flatProtect = Mathf.Max(plateauT, 1f - SmoothStep(0.18f, 0.42f, shaped));
                    float fineAmp = settings.fineNoiseWeight * Mathf.Lerp(1f, 0.14f, flatProtect);
                    float h = shaped + (nFine - 0.5f) * fineAmp;

                    heights[row + ix] = h;

                    bool insideInterior = lx > borderW && lx < mapSize - borderW && lz > borderW && lz < mapSize - borderW;
                    if (insideInterior)
                    {
                        if (h < minInterior) minInterior = h;
                        if (h > maxInterior) maxInterior = h;
                    }
                }
            }

            float range = Mathf.Max(0.0001f, maxInterior - minInterior);
            for (int i = 0; i < total; i++)
            {
                float norm = (heights[i] - minInterior) / range;
                heights[i] = settings.baseInteriorElevation + norm * settings.interiorReliefRange;
            }

            if (settings.smoothingPasses > 0)
            {
                float[] temp = new float[total];
                for (int pass = 0; pass < settings.smoothingPasses; pass++)
                {
                    Array.Copy(heights, temp, total);
                    for (int iz = 1; iz < res - 1; iz++)
                    {
                        int row = iz * res;
                        for (int ix = 1; ix < res - 1; ix++)
                        {
                            int idx = row + ix;
                            if (cliffMask[idx] != 0)
                                continue;
                            float sum = temp[idx] * 4f
                                + temp[idx - 1] + temp[idx + 1] + temp[idx - res] + temp[idx + res]
                                + (temp[idx - res - 1] + temp[idx - res + 1] + temp[idx + res - 1] + temp[idx + res + 1]) * 0.5f;
                            heights[idx] = sum / 10f;
                        }
                    }
                }
            }

            int startIx = Mathf.Clamp(Mathf.RoundToInt((startWorldPos.x - origin.x) / step), 1, res - 2);
            int startIz = Mathf.Clamp(Mathf.RoundToInt((startWorldPos.y - origin.z) / step), 1, res - 2);
            float startElevation = Mathf.Clamp(
                heights[startIz * res + startIx],
                settings.baseInteriorElevation + 6f,
                settings.baseInteriorElevation + settings.interiorReliefRange * 0.55f);

            FlattenStartArea(heights, res, origin, step, startWorldPos, startElevation, settings.startFlatRadius, settings.startBlendWidth);

            // Border mountain ring.
            BuildBorderMountains(heights, features, res, mapSize, origin, step, borderW, settings.borderMountainHeight, maxHeight, ridgeNoise);

            // Compact canyons & dry riverbeds clustered naturally across the map (including several near the colony!).
            float protectedStartRadius = settings.startFlatRadius + settings.startBlendWidth + 8f;
            CarveCanyons(heights, features, res, mapSize, origin, step, borderW, startWorldPos, protectedStartRadius, settings, ref rng, warpNoise);
            List<Vector2> riverbedEnds = CarveDryRiverbeds(heights, features, moisture, res, mapSize, origin, step, borderW, startWorldPos, protectedStartRadius, settings, ref rng, warpNoise);

            // Small oasis ponds in genuine low depressions.
            var ponds = new List<PondPlacement>();
            PlacePonds(heights, features, moisture, ponds, res, mapSize, origin, step, borderW, startWorldPos, protectedStartRadius, riverbedEnds, settings, ref rng);

            // Re-affirm flat start pad.
            FlattenStartArea(heights, res, origin, step, startWorldPos, startElevation, settings.startFlatRadius, settings.startBlendWidth * 0.45f);

            for (int i = 0; i < total; i++)
                heights[i] = Mathf.Clamp(heights[i], 1f, maxHeight - 1f);

            // Compact, denser rocks proportioned cleanly to 1x1m buildings.
            var rocks = new List<RockPlacement>();
            PlaceRocks(heights, features, rocks, res, mapSize, origin, step, borderW, startWorldPos, settings.startFlatRadius + 6f, settings, ref rng);

            float[,] normalized = new float[res, res];
            float invMax = 1f / maxHeight;
            ulong hash = 14695981039346656037UL;
            for (int iz = 0; iz < res; iz++)
            {
                int row = iz * res;
                for (int ix = 0; ix < res; ix++)
                {
                    float hm = heights[row + ix];
                    normalized[iz, ix] = Mathf.Clamp01(hm * invMax);
                    ulong q = (ulong)(uint)Mathf.RoundToInt(hm * 1000f);
                    hash ^= q;
                    hash *= 1099511628211UL;
                }
            }

            return new GeneratedTerrainData
            {
                Seed = seed,
                GeneratorVersion = settings.generatorVersion,
                Resolution = res,
                MapSize = mapSize,
                MaxHeight = maxHeight,
                TerrainOrigin = origin,
                StartWorldPos = startWorldPos,
                StartElevation = startElevation,
                NormalizedHeights = normalized,
                BaseMeters = heights,
                FeatureMask = features,
                BiomeMacroField = biomeMacro,
                MoistureField = moisture,
                Ponds = ponds,
                Rocks = rocks,
                BaseHeightChecksum = hash
            };
        }

        private static void FlattenStartArea(float[] heights, int res, Vector3 origin, float step,
            Vector2 center, float targetHeight, float flatRadius, float blendWidth)
        {
            float outer = flatRadius + blendWidth;
            int minX = Mathf.Max(0, Mathf.FloorToInt((center.x - outer - origin.x) / step));
            int maxX = Mathf.Min(res - 1, Mathf.CeilToInt((center.x + outer - origin.x) / step));
            int minZ = Mathf.Max(0, Mathf.FloorToInt((center.y - outer - origin.z) / step));
            int maxZ = Mathf.Min(res - 1, Mathf.CeilToInt((center.y + outer - origin.z) / step));

            for (int iz = minZ; iz <= maxZ; iz++)
            {
                float wz = origin.z + iz * step;
                float dz = wz - center.y;
                int row = iz * res;
                for (int ix = minX; ix <= maxX; ix++)
                {
                    float wx = origin.x + ix * step;
                    float dx = wx - center.x;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (dist >= outer) continue;
                    if (dist <= flatRadius)
                        heights[row + ix] = targetHeight;
                    else
                    {
                        float t = SmoothStep(flatRadius, outer, dist);
                        heights[row + ix] = Mathf.Lerp(targetHeight, heights[row + ix], t);
                    }
                }
            }
        }

        private static void BuildBorderMountains(float[] heights, TerrainFeatureFlags[] features, int res,
            float mapSize, Vector3 origin, float step, float borderW, float mountainH, float maxHeight,
            DeterministicPerlin ridgeNoise)
        {
            float invRidge = 1f / 180f;
            float invDetail = 1f / 60f;
            for (int iz = 0; iz < res; iz++)
            {
                float lz = iz * step;
                float wz = origin.z + lz;
                float distZ = Mathf.Min(lz, mapSize - lz);
                int row = iz * res;
                for (int ix = 0; ix < res; ix++)
                {
                    float lx = ix * step;
                    float distEdge = Mathf.Min(Mathf.Min(lx, mapSize - lx), distZ);
                    if (distEdge >= borderW + 40f)
                        continue;

                    float wx = origin.x + lx;
                    float foothillWiggle = (ridgeNoise.Sample(wx * 0.0035f, wz * 0.0035f) - 0.5f) * 50f;
                    float effectiveWidth = borderW + foothillWiggle;
                    if (distEdge >= effectiveWidth)
                        continue;

                    float t = 1f - Mathf.Clamp01(distEdge / Mathf.Max(40f, effectiveWidth));
                    float ramp = SmoothStep(0f, 1f, t);
                    float ridge = ridgeNoise.Ridged(wx * invRidge, wz * invRidge, 4);
                    float crag = ridgeNoise.Ridged(wx * invDetail + 41f, wz * invDetail - 23f, 2);

                    float wallBase = ramp * ramp * mountainH * 0.68f;
                    float peaks = ramp * (0.45f + 0.55f * ridge) * mountainH * 0.55f + ramp * crag * 18f;
                    float target = heights[row + ix] + wallBase + peaks;
                    float minRim = (maxHeight - 55f) * SmoothStep(0.35f, 0.92f, t);
                    heights[row + ix] = Mathf.Min(maxHeight - 2f, Mathf.Max(target, minRim));

                    if (t > 0.16f)
                        features[row + ix] |= TerrainFeatureFlags.BorderMountain;
                }
            }
        }

        private static void CarveCanyons(float[] heights, TerrainFeatureFlags[] features, int res,
            float mapSize, Vector3 origin, float step, float borderW, Vector2 startPos, float startSafeRadius,
            ColonyWorldSettings settings, ref DeterministicRng rng, DeterministicPerlin meanderNoise)
        {
            int count = settings.canyonCount;
            if (count <= 0) return;

            var canyonCenters = new List<Vector2>();
            // Place first 4 canyons right in the 55..280m ring around the settlement so buildings sit noticeably beside compact canyons!
            int nearCount = Mathf.Min(4, count);
            for (int c = 0; c < count; c++)
            {
                Vector2 startPt = Vector2.zero;
                bool found = false;
                for (int attempt = 0; attempt < 36; attempt++)
                {
                    float wx, wz;
                    if (c < nearCount)
                    {
                        float angle = (c / (float)nearCount) * Mathf.PI * 2f + rng.Range(-0.45f, 0.45f);
                        float dist = rng.Range(startSafeRadius + 22f, Mathf.Min(260f, settings.visibilityRadius - 80f));
                        wx = startPos.x + Mathf.Cos(angle) * dist;
                        wz = startPos.y + Mathf.Sin(angle) * dist;
                    }
                    else
                    {
                        float margin = borderW + 140f;
                        wx = origin.x + rng.Range(margin, mapSize - margin);
                        wz = origin.z + rng.Range(margin, mapSize - margin);
                    }

                    Vector2 pt = new Vector2(wx, wz);
                    if (Vector2.Distance(pt, startPos) < startSafeRadius + 18f) continue;
                    float minSpacing = c < nearCount ? 75f : 140f;
                    bool tooClose = false;
                    for (int k = 0; k < canyonCenters.Count; k++)
                        if (Vector2.Distance(pt, canyonCenters[k]) < minSpacing) { tooClose = true; break; }
                    if (tooClose) continue;
                    startPt = pt;
                    found = true;
                    break;
                }

                if (!found) continue;
                canyonCenters.Add(startPt);

                float length = rng.Range(settings.canyonLengthRange.x, settings.canyonLengthRange.y);
                float halfWidth = rng.Range(settings.canyonHalfWidthRange.x, settings.canyonHalfWidthRange.y);
                float maxDepth = rng.Range(settings.canyonDepthRange.x, settings.canyonDepthRange.y);
                float heading = rng.Range(0f, Mathf.PI * 2f);
                if (c < nearCount)
                {
                    Vector2 toColony = (startPos - startPt).normalized;
                    heading = Mathf.Atan2(toColony.y, toColony.x) + Mathf.PI * 0.5f + rng.Range(-0.35f, 0.35f);
                }

                int spineSteps = Mathf.Max(16, Mathf.RoundToInt(length / 4.5f));
                var spine = new Vector2[spineSteps];
                Vector2 cursor = startPt - new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * (length * 0.5f);
                float segLen = length / (spineSteps - 1);
                for (int s = 0; s < spineSteps; s++)
                {
                    spine[s] = cursor;
                    float bend = (meanderNoise.Sample(cursor.x * 0.015f + c * 17f, cursor.y * 0.015f - c * 11f) - 0.5f) * 0.42f;
                    heading += bend;
                    Vector2 next = cursor + new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * segLen;
                    if (Vector2.Distance(next, startPos) < startSafeRadius + 12f)
                    {
                        Vector2 away = (next - startPos).normalized;
                        next = startPos + away * (startSafeRadius + 14f);
                    }
                    float minW = origin.x + borderW + 50f;
                    float maxW = origin.x + mapSize - borderW - 50f;
                    float minZ = origin.z + borderW + 50f;
                    float maxZ = origin.z + mapSize - borderW - 50f;
                    next.x = Mathf.Clamp(next.x, minW, maxW);
                    next.y = Mathf.Clamp(next.y, minZ, maxZ);
                    cursor = next;
                }

                float bMinX = float.MaxValue, bMaxX = float.MinValue, bMinZ = float.MaxValue, bMaxZ = float.MinValue;
                for (int s = 0; s < spineSteps; s++)
                {
                    if (spine[s].x < bMinX) bMinX = spine[s].x;
                    if (spine[s].x > bMaxX) bMaxX = spine[s].x;
                    if (spine[s].y < bMinZ) bMinZ = spine[s].y;
                    if (spine[s].y > bMaxZ) bMaxZ = spine[s].y;
                }

                float outerHalfW = halfWidth + 4.5f;
                int ix0 = Mathf.Max(1, Mathf.FloorToInt((bMinX - outerHalfW - origin.x) / step));
                int ix1 = Mathf.Min(res - 2, Mathf.CeilToInt((bMaxX + outerHalfW - origin.x) / step));
                int iz0 = Mathf.Max(1, Mathf.FloorToInt((bMinZ - outerHalfW - origin.z) / step));
                int iz1 = Mathf.Min(res - 2, Mathf.CeilToInt((bMaxZ + outerHalfW - origin.z) / step));

                for (int iz = iz0; iz <= iz1; iz++)
                {
                    float wz = origin.z + iz * step;
                    int row = iz * res;
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        if ((features[row + ix] & TerrainFeatureFlags.BorderMountain) != 0)
                            continue;
                        float wx = origin.x + ix * step;
                        float bestDistSq = float.MaxValue;
                        float bestT = 0f;
                        for (int s = 0; s < spineSteps - 1; s++)
                        {
                            float dSq = PointToSegmentDistSq(wx, wz, spine[s], spine[s + 1], out float segT);
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestT = (s + segT) / (spineSteps - 1);
                            }
                        }

                        if (bestDistSq >= outerHalfW * outerHalfW)
                            continue;

                        float dist = Mathf.Sqrt(bestDistSq);
                        float endRamp = SmoothStep(0f, 0.20f, bestT) * SmoothStep(0f, 0.20f, 1f - bestT);
                        float floorW = halfWidth * 0.42f;
                        float carve = dist <= floorW ? 1f : Mathf.Pow(1f - SmoothStep(floorW, halfWidth + 2.2f, dist), 2f);

                        float depth = maxDepth * endRamp * carve;
                        if (depth > 0.12f)
                        {
                            heights[row + ix] = Mathf.Max(3f, heights[row + ix] - depth);
                            if (dist <= floorW && endRamp > 0.25f)
                                features[row + ix] |= TerrainFeatureFlags.CanyonFloor;
                            else if (dist > floorW && dist <= halfWidth + 2f && endRamp > 0.35f)
                                features[row + ix] |= TerrainFeatureFlags.CanyonWall;
                        }
                    }
                }
            }
        }

        private static List<Vector2> CarveDryRiverbeds(float[] heights, TerrainFeatureFlags[] features, float[] moisture,
            int res, float mapSize, Vector3 origin, float step, float borderW, Vector2 startPos, float startSafeRadius,
            ColonyWorldSettings settings, ref DeterministicRng rng, DeterministicPerlin meanderNoise)
        {
            int count = settings.dryRiverbedCount;
            var ends = new List<Vector2>();
            if (count <= 0) return ends;

            int nearCount = Mathf.Min(6, count);
            for (int r = 0; r < count; r++)
            {
                Vector2 bestHead = Vector2.zero;
                float bestElev = float.MinValue;
                int trials = r < nearCount ? 26 : 18;
                for (int t = 0; t < trials; t++)
                {
                    float wx, wz;
                    if (r < nearCount)
                    {
                        float angle = rng.Range(0f, Mathf.PI * 2f);
                        float dist = rng.Range(startSafeRadius + 24f, 310f);
                        wx = startPos.x + Mathf.Cos(angle) * dist;
                        wz = startPos.y + Mathf.Sin(angle) * dist;
                    }
                    else
                    {
                        float margin = borderW + 110f;
                        wx = origin.x + rng.Range(margin, mapSize - margin);
                        wz = origin.z + rng.Range(margin, mapSize - margin);
                    }
                    int ix = Mathf.Clamp(Mathf.RoundToInt((wx - origin.x) / step), 2, res - 3);
                    int iz = Mathf.Clamp(Mathf.RoundToInt((wz - origin.z) / step), 2, res - 3);
                    if ((features[iz * res + ix] & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.CanyonWall)) != 0)
                        continue;
                    float h = heights[iz * res + ix];
                    if (h > bestElev)
                    {
                        bestElev = h;
                        bestHead = new Vector2(wx, wz);
                    }
                }

                if (bestElev == float.MinValue) continue;

                var path = new List<Vector2>(50);
                Vector2 pos = bestHead;
                Vector2 dir = Vector2.zero;
                float marchStep = 4.5f;
                float prevH = SampleHeightBilinear(heights, res, origin, step, pos.x, pos.y);
                for (int s = 0; s < 46; s++)
                {
                    path.Add(pos);
                    Vector2 grad = SampleGradient(heights, res, origin, step, pos.x, pos.y);
                    Vector2 downhill = -grad;
                    float slopeMag = downhill.magnitude;

                    if (slopeMag > 0.002f)
                        downhill /= slopeMag;
                    else if (dir.sqrMagnitude > 0.01f)
                        downhill = dir;
                    else
                        break;

                    Vector2 perp = new Vector2(-downhill.y, downhill.x);
                    float meander = (meanderNoise.Sample(pos.x * 0.022f + r * 31f, pos.y * 0.022f - r * 13f) - 0.5f) * 0.72f;
                    Vector2 desired = (downhill + perp * meander).normalized;
                    dir = dir.sqrMagnitude < 0.01f ? desired : Vector2.Lerp(dir, desired, 0.55f).normalized;

                    Vector2 next = pos + dir * marchStep;
                    if (Vector2.Distance(next, startPos) < startSafeRadius + 6f)
                        break;
                    float lx = next.x - origin.x;
                    float lz = next.y - origin.z;
                    if (lx < borderW + 25f || lx > mapSize - borderW - 25f || lz < borderW + 25f || lz > mapSize - borderW - 25f)
                        break;

                    float nextH = SampleHeightBilinear(heights, res, origin, step, next.x, next.y);
                    if (nextH > prevH + 0.2f && s > 8)
                        break;

                    pos = next;
                    prevH = Mathf.Min(prevH, nextH);
                }

                if (path.Count < 7) continue;
                ends.Add(path[path.Count - 1]);

                float baseHalfW = rng.Range(settings.riverbedHalfWidthRange.x, settings.riverbedHalfWidthRange.y);
                float baseDepth = rng.Range(settings.riverbedDepthRange.x, settings.riverbedDepthRange.y);
                float bMinX = float.MaxValue, bMaxX = float.MinValue, bMinZ = float.MaxValue, bMaxZ = float.MinValue;
                for (int i = 0; i < path.Count; i++)
                {
                    if (path[i].x < bMinX) bMinX = path[i].x;
                    if (path[i].x > bMaxX) bMaxX = path[i].x;
                    if (path[i].y < bMinZ) bMinZ = path[i].y;
                    if (path[i].y > bMaxZ) bMaxZ = path[i].y;
                }

                // Wide moisture aura (16m) so the river-pebble biome blends smoothly around riverbeds!
                float moistureOuter = baseHalfW + 16f;
                int ix0 = Mathf.Max(1, Mathf.FloorToInt((bMinX - moistureOuter - origin.x) / step));
                int ix1 = Mathf.Min(res - 2, Mathf.CeilToInt((bMaxX + moistureOuter - origin.x) / step));
                int iz0 = Mathf.Max(1, Mathf.FloorToInt((bMinZ - moistureOuter - origin.z) / step));
                int iz1 = Mathf.Min(res - 2, Mathf.CeilToInt((bMaxZ + moistureOuter - origin.z) / step));

                for (int iz = iz0; iz <= iz1; iz++)
                {
                    float wz = origin.z + iz * step;
                    int row = iz * res;
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        if ((features[row + ix] & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.CanyonWall)) != 0)
                            continue;
                        float wx = origin.x + ix * step;
                        float bestDistSq = float.MaxValue;
                        float bestT = 0f;
                        for (int s = 0; s < path.Count - 1; s++)
                        {
                            float dSq = PointToSegmentDistSq(wx, wz, path[s], path[s + 1], out float segT);
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestT = (s + segT) / (path.Count - 1);
                            }
                        }

                        if (bestDistSq >= moistureOuter * moistureOuter) continue;
                        float dist = Mathf.Sqrt(bestDistSq);

                        float moistVal = 1f - SmoothStep(baseHalfW * 0.6f, moistureOuter, dist);
                        if (moistVal > moisture[row + ix])
                            moisture[row + ix] = moistVal;

                        float localW = baseHalfW * Mathf.Lerp(0.75f, 1.25f, bestT);
                        float outerW = localW + 2.6f;
                        if (dist >= outerW) continue;

                        float taper = SmoothStep(0f, 0.14f, bestT) * SmoothStep(0f, 0.10f, 1f - bestT);
                        float profile = 1f - SmoothStep(0f, outerW, dist);
                        float carve = baseDepth * taper * profile;
                        if (carve > 0.05f)
                        {
                            heights[row + ix] = Mathf.Max(3f, heights[row + ix] - carve);
                            if (dist <= localW && taper > 0.25f)
                            {
                                features[row + ix] |= TerrainFeatureFlags.Riverbed;
                                if (bestT > 0.55f && dist <= localW * 0.5f)
                                {
                                    float moistNoise = meanderNoise.Sample(wx * 0.07f + 7f, wz * 0.07f - 13f);
                                    if (moistNoise > 0.62f)
                                        features[row + ix] |= TerrainFeatureFlags.MoistGround;
                                }
                            }
                        }
                    }
                }
            }

            return ends;
        }

        private static void PlacePonds(float[] heights, TerrainFeatureFlags[] features, float[] moisture, List<PondPlacement> ponds,
            int res, float mapSize, Vector3 origin, float step, float borderW, Vector2 startPos, float startSafeRadius,
            List<Vector2> riverbedEnds, ColonyWorldSettings settings, ref DeterministicRng rng)
        {
            int maxPonds = settings.pondCount;
            if (maxPonds <= 0) return;

            var candidates = new List<Vector2>();
            for (int i = 0; i < riverbedEnds.Count; i++)
                candidates.Add(riverbedEnds[i]);

            int samples = 24;
            float margin = borderW + 120f;
            var lowSpots = new List<(Vector2 pos, float h)>();
            for (int sz = 0; sz < samples; sz++)
            {
                for (int sx = 0; sx < samples; sx++)
                {
                    float wx = origin.x + margin + (sx + rng.Range(0.2f, 0.8f)) / samples * (mapSize - margin * 2f);
                    float wz = origin.z + margin + (sz + rng.Range(0.2f, 0.8f)) / samples * (mapSize - margin * 2f);
                    Vector2 p = new Vector2(wx, wz);
                    if (Vector2.Distance(p, startPos) < startSafeRadius + 24f) continue;
                    int ix = Mathf.Clamp(Mathf.RoundToInt((wx - origin.x) / step), 4, res - 5);
                    int iz = Mathf.Clamp(Mathf.RoundToInt((wz - origin.z) / step), 4, res - 5);
                    if ((features[iz * res + ix] & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.CanyonWall | TerrainFeatureFlags.CanyonFloor)) != 0)
                        continue;
                    lowSpots.Add((p, heights[iz * res + ix]));
                }
            }
            lowSpots.Sort((a, b) => a.h.CompareTo(b.h));
            for (int i = 0; i < Mathf.Min(28, lowSpots.Count); i++)
                candidates.Add(lowSpots[i].pos);

            foreach (Vector2 raw in candidates)
            {
                if (ponds.Count >= maxPonds) break;

                Vector2 center = raw;
                for (int iter = 0; iter < 12; iter++)
                {
                    Vector2 grad = SampleGradient(heights, res, origin, step, center.x, center.y);
                    if (grad.sqrMagnitude < 0.0004f) break;
                    Vector2 next = center - grad.normalized * 3f;
                    if (Vector2.Distance(next, startPos) < startSafeRadius + 22f) break;
                    float curH = SampleHeightBilinear(heights, res, origin, step, center.x, center.y);
                    float nxtH = SampleHeightBilinear(heights, res, origin, step, next.x, next.y);
                    if (nxtH >= curH) break;
                    center = next;
                }

                if (Vector2.Distance(center, startPos) < startSafeRadius + 22f) continue;
                bool spaced = true;
                for (int k = 0; k < ponds.Count; k++)
                {
                    float dx = center.x - ponds[k].CenterX;
                    float dz = center.y - ponds[k].CenterZ;
                    if (dx * dx + dz * dz < 145f * 145f) { spaced = false; break; }
                }
                if (!spaced) continue;

                float rx = rng.Range(settings.pondRadiusRange.x, settings.pondRadiusRange.y);
                float rz = rx * rng.Range(0.75f, 1.25f);
                float maxR = Mathf.Max(rx, rz);

                float minRimH = float.MaxValue;
                float maxRimH = float.MinValue;
                bool validSite = true;
                for (int a = 0; a < 20; a++)
                {
                    float ang = a * (Mathf.PI * 2f / 20f);
                    float px = center.x + Mathf.Cos(ang) * (rx + 3f);
                    float pz = center.y + Mathf.Sin(ang) * (rz + 3f);
                    int ix = Mathf.Clamp(Mathf.RoundToInt((px - origin.x) / step), 1, res - 2);
                    int iz = Mathf.Clamp(Mathf.RoundToInt((pz - origin.z) / step), 1, res - 2);
                    if ((features[iz * res + ix] & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.CanyonWall)) != 0)
                    {
                        validSite = false;
                        break;
                    }
                    float h = heights[iz * res + ix];
                    if (h < minRimH) minRimH = h;
                    if (h > maxRimH) maxRimH = h;
                }
                if (!validSite || (maxRimH - minRimH) > 3.2f)
                    continue;

                float waterY = minRimH - 0.38f;
                float bowlDepth = rng.Range(1.3f, 2.2f);
                float moistOuter = maxR + 22f;

                int ix0 = Mathf.Max(1, Mathf.FloorToInt((center.x - moistOuter - origin.x) / step));
                int ix1 = Mathf.Min(res - 2, Mathf.CeilToInt((center.x + moistOuter - origin.x) / step));
                int iz0 = Mathf.Max(1, Mathf.FloorToInt((center.y - moistOuter - origin.z) / step));
                int iz1 = Mathf.Min(res - 2, Mathf.CeilToInt((center.y + moistOuter - origin.z) / step));

                for (int iz = iz0; iz <= iz1; iz++)
                {
                    float wz = origin.z + iz * step;
                    float nz = (wz - center.y) / rz;
                    int row = iz * res;
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        float wx = origin.x + ix * step;
                        float nx = (wx - center.x) / rx;
                        float rNorm = Mathf.Sqrt(nx * nx + nz * nz);
                        float mVal = 1f - SmoothStep(0.85f, moistOuter / Mathf.Max(1f, maxR), rNorm);
                        if (mVal > moisture[row + ix])
                            moisture[row + ix] = mVal;

                        if (rNorm >= 1.65f) continue;

                        if (rNorm <= 1.0f)
                        {
                            float depth = (1f - rNorm * rNorm) * bowlDepth;
                            float target = waterY - depth;
                            heights[row + ix] = Mathf.Min(heights[row + ix], target);
                            if (heights[row + ix] <= waterY + 0.12f)
                                features[row + ix] |= TerrainFeatureFlags.Water;
                        }
                        else
                        {
                            float bankT = SmoothStep(1.0f, 1.65f, rNorm);
                            float rimTarget = Mathf.Max(waterY + 0.25f, heights[row + ix]);
                            heights[row + ix] = Mathf.Lerp(waterY + 0.08f, rimTarget, bankT);
                            if (rNorm < 1.25f)
                                features[row + ix] |= TerrainFeatureFlags.MoistGround;
                        }
                    }
                }

                ponds.Add(new PondPlacement(center.x, center.y, rx * 1.05f, rz * 1.05f, waterY));
            }
        }

        private static void PlaceRocks(float[] heights, TerrainFeatureFlags[] features, List<RockPlacement> rocks,
            int res, float mapSize, Vector3 origin, float step, float borderW, Vector2 startPos, float startSafeRadius,
            ColonyWorldSettings settings, ref DeterministicRng rng)
        {
            int targetCount = settings.rockCount;
            if (targetCount <= 0) return;

            float clearance = Mathf.Max(0.4f, settings.rockBuildClearance);
            float scaleMult = Mathf.Clamp(settings.rockScaleMultiplier, 0.2f, 2f);
            int maxAttempts = targetCount * 14;
            float margin = borderW + 25f;

            // Cluster ~20% of rocks within the colony's initial 500m visible neighborhood so details feel compact and dense.
            int nearQuota = Mathf.Min(targetCount / 5, 280);

            for (int attempt = 0; attempt < maxAttempts && rocks.Count < targetCount; attempt++)
            {
                bool nearColony = rocks.Count < nearQuota;
                float wx, wz;
                if (nearColony)
                {
                    float ang = rng.Range(0f, Mathf.PI * 2f);
                    float dist = rng.Range(startSafeRadius + 4f, Mathf.Max(startSafeRadius + 30f, settings.visibilityRadius - 25f));
                    wx = startPos.x + Mathf.Cos(ang) * dist;
                    wz = startPos.y + Mathf.Sin(ang) * dist;
                }
                else
                {
                    wx = origin.x + rng.Range(margin, mapSize - margin);
                    wz = origin.z + rng.Range(margin, mapSize - margin);
                }

                if (Vector2.Distance(new Vector2(wx, wz), startPos) < startSafeRadius)
                    continue;

                int ix = Mathf.Clamp(Mathf.RoundToInt((wx - origin.x) / step), 2, res - 3);
                int iz = Mathf.Clamp(Mathf.RoundToInt((wz - origin.z) / step), 2, res - 3);
                TerrainFeatureFlags f = features[iz * res + ix];
                if ((f & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.Water | TerrainFeatureFlags.Riverbed)) != 0)
                    continue;

                float slope = SampleSlopeDegrees(heights, res, step, ix, iz);
                bool onPreferredSlope = slope >= 6f && slope <= 42f;
                if (!onPreferredSlope && rng.NextFloat() > 0.16f)
                    continue;

                float roll = rng.NextFloat();
                Vector3 scale;
                if (roll < 0.16f)
                {
                    // Compact rock outcrop (2.2..4.4m wide — proportional to 1x1m buildings!)
                    float sx = rng.Range(4.8f, 9.0f) * scaleMult;
                    float sz = rng.Range(4.4f, 8.4f) * scaleMult;
                    float sy = rng.Range(3.4f, 6.8f) * scaleMult;
                    scale = new Vector3(sx, sy, sz);
                }
                else if (roll < 0.62f)
                {
                    // Medium boulder (1.1..2.3m wide)
                    float sx = rng.Range(2.3f, 4.8f) * scaleMult;
                    float sz = rng.Range(2.1f, 4.4f) * scaleMult;
                    float sy = rng.Range(1.6f, 3.6f) * scaleMult;
                    scale = new Vector3(sx, sy, sz);
                }
                else
                {
                    // Small crag / stone (0.6..1.4m wide)
                    float sx = rng.Range(1.3f, 2.8f) * scaleMult;
                    float sz = rng.Range(1.3f, 2.6f) * scaleMult;
                    float sy = rng.Range(1.2f, 2.8f) * scaleMult;
                    scale = new Vector3(sx, sy, sz);
                }

                float radius = Mathf.Max(scale.x, scale.z) * 0.50f;
                if (Vector2.Distance(new Vector2(wx, wz), startPos) < startSafeRadius + radius)
                    continue;

                float wy = SampleHeightBilinear(heights, res, origin, step, wx, wz);
                Vector3 pos = new Vector3(wx, wy - scale.y * 0.24f, wz);
                float topY = pos.y + scale.y * 0.85f;
                Quaternion rot = Quaternion.Euler(rng.Range(-10f, 10f), rng.Range(0f, 360f), rng.Range(-10f, 10f));
                int variant = rng.RangeInt(0, 6);
                float tone = rng.Range(0.76f, 1.06f);
                Color tint = new Color(
                    Mathf.Clamp01(0.84f * tone + rng.Range(-0.04f, 0.04f)),
                    Mathf.Clamp01(0.79f * tone + rng.Range(-0.03f, 0.03f)),
                    Mathf.Clamp01(0.77f * tone + rng.Range(-0.03f, 0.03f)),
                    1f);

                rocks.Add(new RockPlacement(pos, scale, rot, variant, tint, radius, topY));

                float totalR = radius + clearance;
                int rx0 = Mathf.Max(0, Mathf.FloorToInt((wx - totalR - origin.x) / step));
                int rx1 = Mathf.Min(res - 1, Mathf.CeilToInt((wx + totalR - origin.x) / step));
                int rz0 = Mathf.Max(0, Mathf.FloorToInt((wz - totalR - origin.z) / step));
                int rz1 = Mathf.Min(res - 1, Mathf.CeilToInt((wz + totalR - origin.z) / step));
                float rSq = radius * radius;
                float cSq = totalR * totalR;
                for (int gz = rz0; gz <= rz1; gz++)
                {
                    float gzz = origin.z + gz * step - wz;
                    int row = gz * res;
                    for (int gx = rx0; gx <= rx1; gx++)
                    {
                        float gxx = origin.x + gx * step - wx;
                        float dSq = gxx * gxx + gzz * gzz;
                        if (dSq <= rSq)
                            features[row + gx] |= TerrainFeatureFlags.Rock;
                        else if (dSq <= cSq)
                            features[row + gx] |= TerrainFeatureFlags.RockClearance;
                    }
                }
            }
        }

        public static float SampleHeightBilinear(float[] heights, int res, Vector3 origin, float step, float wx, float wz)
        {
            float fx = Mathf.Clamp((wx - origin.x) / step, 0f, res - 1.0001f);
            float fz = Mathf.Clamp((wz - origin.z) / step, 0f, res - 1.0001f);
            int ix = (int)fx;
            int iz = (int)fz;
            float tx = fx - ix;
            float tz = fz - iz;
            int row0 = iz * res;
            int row1 = row0 + res;
            float h00 = heights[row0 + ix];
            float h10 = heights[row0 + ix + 1];
            float h01 = heights[row1 + ix];
            float h11 = heights[row1 + ix + 1];
            float hx0 = h00 + (h10 - h00) * tx;
            float hx1 = h01 + (h11 - h01) * tx;
            return hx0 + (hx1 - hx0) * tz;
        }

        public static Vector2 SampleGradient(float[] heights, int res, Vector3 origin, float step, float wx, float wz)
        {
            int ix = Mathf.Clamp(Mathf.RoundToInt((wx - origin.x) / step), 1, res - 2);
            int iz = Mathf.Clamp(Mathf.RoundToInt((wz - origin.z) / step), 1, res - 2);
            float inv2 = 1f / (2f * step);
            float dhdx = (heights[iz * res + ix + 1] - heights[iz * res + ix - 1]) * inv2;
            float dhdz = (heights[(iz + 1) * res + ix] - heights[(iz - 1) * res + ix]) * inv2;
            return new Vector2(dhdx, dhdz);
        }

        public static float SampleSlopeDegrees(float[] heights, int res, float step, int ix, int iz)
        {
            int x0 = Mathf.Max(0, ix - 1);
            int x1 = Mathf.Min(res - 1, ix + 1);
            int z0 = Mathf.Max(0, iz - 1);
            int z1 = Mathf.Min(res - 1, iz + 1);
            float dhdx = (heights[iz * res + x1] - heights[iz * res + x0]) / ((x1 - x0) * step);
            float dhdz = (heights[z1 * res + ix] - heights[z0 * res + ix]) / ((z1 - z0) * step);
            float grad = Mathf.Sqrt(dhdx * dhdx + dhdz * dhdz);
            return Mathf.Atan(grad) * Mathf.Rad2Deg;
        }

        private static float PointToSegmentDistSq(float px, float pz, Vector2 a, Vector2 b, out float t)
        {
            float abx = b.x - a.x;
            float abz = b.y - a.y;
            float lenSq = abx * abx + abz * abz;
            if (lenSq < 0.0001f)
            {
                t = 0f;
                float dx0 = px - a.x;
                float dz0 = pz - a.y;
                return dx0 * dx0 + dz0 * dz0;
            }
            t = Mathf.Clamp01(((px - a.x) * abx + (pz - a.y) * abz) / lenSq);
            float cx = a.x + abx * t;
            float cz = a.y + abz * t;
            float dx = px - cx;
            float dz = pz - cz;
            return dx * dx + dz * dz;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(0.00001f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
