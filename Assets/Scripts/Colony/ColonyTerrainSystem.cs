using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ColonyPrototype
{
    [Serializable]
    public struct TerrainDeltaEntry
    {
        public int x;
        public int z;
        public float delta;
    }

    public sealed class ColonyTerrainSystem : IColonyTerrainQuery, IDisposable
    {
        private const int FogTextureResolution = 512;
        private const float RockBucketSize = 32f;

        private static readonly int FogTexId = Shader.PropertyToID("_ColonyFogTex");
        private static readonly int FogBoundsId = Shader.PropertyToID("_ColonyFogBounds");
        private static readonly int FogColorId = Shader.PropertyToID("_ColonyFogColor");
        private static readonly int FogParamsId = Shader.PropertyToID("_ColonyFogParams");
        private static readonly int SurfaceTexId = Shader.PropertyToID("_ColonySurfaceTex");
        private static readonly int BiomeTexId = Shader.PropertyToID("_ColonyBiomeTex");
        private static readonly int BiomeTilingId = Shader.PropertyToID("_ColonyBiomeTiling");
        private static readonly int PomParamsId = Shader.PropertyToID("_ColonyPomParams");
        private static readonly int QualityParamsId = Shader.PropertyToID("_ColonyQualityParams");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int GrainStrengthId = Shader.PropertyToID("_GrainStrength");
        private static readonly int UseRockTriplanarId = Shader.PropertyToID("_UseRockTriplanar");
        private static readonly int EmissiveBoostId = Shader.PropertyToID("_EmissiveBoost");

        private readonly Terrain terrain;
        private readonly TerrainCollider terrainCollider;
        private readonly Transform propRoot;
        private readonly MaterialPropertyBlock propBlock = new MaterialPropertyBlock();

        private TerrainData runtimeTerrainData;
        private TerrainData originalTerrainData;
        private Vector3 originalTerrainPosition;
        private Material originalTerrainMaterial;

        private Material terrainMaterial;
        private Material rockMaterial;
        private Material waterMaterial;
        private Material propFogMaterial;
        private Material highlightFogMaterial;

        private Texture2D surfaceTexture;
        private Color32[] surfacePixels;
        private Texture2D biomeTexture;
        private Color32[] biomePixels;
        private int surfaceTexRes;
        private readonly List<RectInt> stampedBuildingMasks = new List<RectInt>();

        private Texture2D fogTexture;
        private byte[] fogPixels;
        private readonly List<Vector2> visibilityEmitters = new List<Vector2>();

        private GeneratedTerrainData generated;
        private ColonyRiver river;
        private readonly List<ColonyTrail> riverBanks = new List<ColonyTrail>();
        public IReadOnlyList<ColonyTrail> RiverBanks => riverBanks;
        public int RiverLayout => river != null ? river.Layout : -1;
        private float[] currentMeters;
        private float[,] brushPatch;
        private float[] cachedSlopeDeg;
        private readonly Dictionary<long, float> heightDeltas = new Dictionary<long, float>();

        private Mesh[] rockMeshes;
        private readonly List<(GameObject obj, Vector2 pos, float radius)> rockObjects = new List<(GameObject, Vector2, float)>();
        private readonly List<(GameObject obj, Vector2 pos, float radius)> pondObjects = new List<(GameObject, Vector2, float)>();
        private readonly Dictionary<long, List<int>> rockSpatialBuckets = new Dictionary<long, List<int>>();

        private float cellOriginX = 0.5f;
        private float cellOriginZ = 0.5f;
        private float cellSize = 1f;

        public ColonyWorldSettings Settings { get; }
        public int Seed => generated != null ? generated.Seed : 0;
        public int GeneratorVersion => generated != null ? generated.GeneratorVersion : Settings.generatorVersion;
        public ulong BaseHeightChecksum => generated != null ? generated.BaseHeightChecksum : 0UL;
        public float MapSize => generated != null ? generated.MapSize : Settings.mapSize;
        public float MaxTerrainHeight => generated != null ? generated.MaxHeight : Settings.maxTerrainHeight;
        public Vector3 TerrainOrigin => generated != null ? generated.TerrainOrigin : Vector3.zero;
        public Vector2 StartWorldPos => generated != null ? generated.StartWorldPos : new Vector2(50.5f, 51.5f);
        public float StartElevation => generated != null ? generated.StartElevation : 0f;
        public bool IsGenerated => generated != null;
        public int PondCount => generated != null ? generated.Ponds.Count : 0;
        public int RockCount => generated != null ? generated.Rocks.Count : 0;
        public int ActiveRockCount { get; private set; }
        public int ModifiedVertexCount => heightDeltas.Count;
        public Material PropFogMaterial => propFogMaterial;
        public Material HighlightFogMaterial => highlightFogMaterial;
        public bool HasPlanetTextures { get; private set; }

        public Vector2 PlayableWorldMin
        {
            get
            {
                float inset = Settings.borderMountainWidth + 8f;
                return new Vector2(TerrainOrigin.x + inset, TerrainOrigin.z + inset);
            }
        }

        public Vector2 PlayableWorldMax
        {
            get
            {
                float inset = Settings.borderMountainWidth + 8f;
                return new Vector2(TerrainOrigin.x + MapSize - inset, TerrainOrigin.z + MapSize - inset);
            }
        }

        public Vector2 CameraWorldMin
        {
            get
            {
                float inset = Settings.borderMountainWidth + Settings.cameraBorderMargin;
                return new Vector2(TerrainOrigin.x + inset, TerrainOrigin.z + inset);
            }
        }

        public Vector2 CameraWorldMax
        {
            get
            {
                float inset = Settings.borderMountainWidth + Settings.cameraBorderMargin;
                return new Vector2(TerrainOrigin.x + MapSize - inset, TerrainOrigin.z + MapSize - inset);
            }
        }

        public ColonyTerrainSystem(Terrain terrain, ColonyWorldSettings settings, Transform parent,
            float cellOriginX, float cellOriginZ, float cellSize)
        {
            this.terrain = terrain;
            this.terrainCollider = terrain != null ? terrain.GetComponent<TerrainCollider>() : null;
            Settings = settings != null ? settings : ColonyWorldSettings.CreateRuntimeDefault();
            this.cellOriginX = cellOriginX;
            this.cellOriginZ = cellOriginZ;
            this.cellSize = Mathf.Max(0.1f, cellSize);

            if (terrain != null)
            {
                originalTerrainData = terrain.terrainData;
                originalTerrainPosition = terrain.transform.position;
                originalTerrainMaterial = terrain.materialTemplate;
            }

            propRoot = new GameObject("Colony Terrain Props").transform;
            if (parent != null)
                propRoot.SetParent(parent, false);

            CreateMaterials();
            BuildRockMeshVariants();
            ApplyShaderSettings();
        }

        public int ChooseNewSeed()
        {
            if (Settings.useFixedSeed)
                return Settings.fixedSeed;
            int hash = Guid.NewGuid().GetHashCode() ^ Environment.TickCount;
            return hash == 0 ? 1337 : hash;
        }

        public void SetQualityPreset(TerrainQualityPreset preset)
        {
            Settings.qualityPreset = preset;
            if (terrain != null)
                terrain.heightmapPixelError = preset == TerrainQualityPreset.High ? 5f : 8f;
            ApplyShaderSettings();
        }

        public void SetParallaxEnabled(bool enabled)
        {
            Settings.enableParallaxOcclusion = enabled;
            ApplyShaderSettings();
        }

        public void ApplyShaderSettings()
        {
            HasPlanetTextures = Settings.sandyDiffuse != null && Settings.riverDiffuse != null
                && Settings.rockySteppeDiffuse != null && Settings.cliffRockDiffuse != null;

            if (HasPlanetTextures)
            {
                BindBiomeTextures(0, Settings.sandyDiffuse, Settings.sandyNormal, Settings.sandyHeight, Settings.sandyRoughness);
                BindBiomeTextures(1, Settings.riverDiffuse, Settings.riverNormal, Settings.riverHeight, Settings.riverRoughness);
                BindBiomeTextures(2, Settings.rockySteppeDiffuse, Settings.rockySteppeNormal, Settings.rockySteppeHeight, Settings.rockySteppeRoughness);
                BindBiomeTextures(3, Settings.cliffRockDiffuse, Settings.cliffRockNormal, Settings.cliffRockHeight, Settings.cliffRockRoughness);
            }

            float invGroundTile = 1f / Mathf.Max(0.5f, Settings.textureTileSize);
            float invRockTile = 1f / Mathf.Max(0.5f, Settings.rockTileSize);
            Shader.SetGlobalVector(BiomeTilingId, new Vector4(
                invGroundTile,
                invRockTile,
                Settings.heightBlendContrast,
                HasPlanetTextures ? 1f : 0f));

            bool highQ = Settings.qualityPreset == TerrainQualityPreset.High;
            bool pomOn = Settings.enableParallaxOcclusion && highQ && HasPlanetTextures;
            float fadeStart = Mathf.Max(2f, Settings.pomFadeStartDistance);
            float fadeEnd = Mathf.Max(fadeStart + 4f, Settings.pomFadeEndDistance);

            Shader.SetGlobalVector(PomParamsId, new Vector4(
                pomOn ? 1f : 0f,
                Settings.pomHeightScale,
                fadeStart,
                fadeEnd));

            Shader.SetGlobalVector(QualityParamsId, new Vector4(
                highQ ? 1f : 0f,
                Settings.enableAntiTiling && highQ ? 1f : 0f,
                Settings.normalMapStrength,
                Mathf.Clamp(Settings.pomMaxSteps, 4, 24)));

            if (rockMaterial != null)
                rockMaterial.SetFloat(UseRockTriplanarId, HasPlanetTextures ? 1f : 0f);
        }

        private static void BindBiomeTextures(int index, Texture2D diff, Texture2D norm, Texture2D height, Texture2D rough)
        {
            PrepareRuntimeFiltering(diff, 8);
            PrepareRuntimeFiltering(norm, 8);
            PrepareRuntimeFiltering(height, 4);
            PrepareRuntimeFiltering(rough, 4);

            Shader.SetGlobalTexture($"_BiomeDiff{index}", diff != null ? diff : Texture2D.grayTexture);
            Shader.SetGlobalTexture($"_BiomeNorm{index}", norm != null ? norm : Texture2D.normalTexture);
            Shader.SetGlobalTexture($"_BiomeHeight{index}", height != null ? height : Texture2D.grayTexture);
            Shader.SetGlobalTexture($"_BiomeRough{index}", rough != null ? rough : Texture2D.whiteTexture);
        }

        private static void PrepareRuntimeFiltering(Texture2D tex, int minAniso)
        {
            if (tex == null) return;
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            if (tex.anisoLevel < minAniso)
                tex.anisoLevel = minAniso;
        }

        public void Generate(int seed, Vector2 startWorldPos, IReadOnlyList<TerrainDeltaEntry> savedDeltas = null,
            int riverLayout = 0, ColonyState existingColony = null)
        {
            ClearProps();
            heightDeltas.Clear();
            stampedBuildingMasks.Clear();

            generated = ColonyTerrainGenerator.Generate(Settings, seed, startWorldPos);
            river = ColonyRiver.Create(generated, Settings.startFlatRadius, riverLayout, existingColony, savedDeltas,
                new Vector2(cellOriginX, cellOriginZ), cellSize);
            int res = generated.Resolution;
            int total = res * res;

            currentMeters = new float[total];
            Array.Copy(generated.BaseMeters, currentMeters, total);

            if (savedDeltas != null && savedDeltas.Count > 0)
            {
                float invMax = 1f / generated.MaxHeight;
                for (int i = 0; i < savedDeltas.Count; i++)
                {
                    TerrainDeltaEntry entry = savedDeltas[i];
                    if (entry.x < 0 || entry.x >= res || entry.z < 0 || entry.z >= res)
                        continue;
                    float clampedDelta = Mathf.Clamp(entry.delta, -Settings.terraformMaxDelta, Settings.terraformMaxDelta);
                    int idx = entry.z * res + entry.x;
                    float h = Mathf.Clamp(generated.BaseMeters[idx] + clampedDelta, 1f, generated.MaxHeight - 1f);
                    currentMeters[idx] = h;
                    generated.NormalizedHeights[entry.z, entry.x] = Mathf.Clamp01(h * invMax);
                    if (Mathf.Abs(clampedDelta) > 0.0005f)
                        heightDeltas[PackKey(entry.x, entry.z)] = clampedDelta;
                }
            }

            CollectRiverBanks();
            cachedSlopeDeg = new float[total];
            RecomputeSlopes(0, res - 1, 0, res - 1);

            ApplyShaderSettings();
            ApplyToUnityTerrain();
            BuildSurfaceAndBiomeTextures();
            SpawnPondsAndRocks();
            InitFogTexture();
            UpdateVisibility(null);
            ApplyLightingSettings();
        }

        public void ApplyLightingSettings()
        {
            Light[] lights = Object.FindObjectsByType<Light>();
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].type == LightType.Directional)
                {
                    lights[i].transform.rotation = Quaternion.Euler(Settings.sunElevationDegrees, Settings.sunAzimuthDegrees, 0f);
                    lights[i].shadows = LightShadows.Soft;
                    lights[i].shadowStrength = 0.85f;
                    break;
                }
            }

            RenderSettings.fog = false;
            RenderSettings.ambientSkyColor = new Color(0.36f, 0.31f, 0.38f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.28f, 0.24f, 0.27f, 1f);
            RenderSettings.ambientGroundColor = new Color(0.16f, 0.13f, 0.12f, 1f);
        }

        public void SetFogEnabled(bool enabled)
        {
            Color c = Settings.fogColor;
            c.a = enabled ? 1f : 0f;
            Shader.SetGlobalColor(FogColorId, c);
        }

        public void UpdateVisibility(IReadOnlyList<Vector2> buildingWorldPositions, IReadOnlyList<SavedVector2> extraExplored = null)
        {
            if (generated == null) return;

            visibilityEmitters.Clear();
            visibilityEmitters.Add(generated.StartWorldPos);
            if (buildingWorldPositions != null)
            {
                for (int i = 0; i < buildingWorldPositions.Count; i++)
                    visibilityEmitters.Add(buildingWorldPositions[i]);
            }
            if (extraExplored != null)
            {
                for (int i = 0; i < extraExplored.Count; i++)
                {
                    Vector2 p = new Vector2(extraExplored[i].x, extraExplored[i].z);
                    bool exists = false;
                    for (int k = 0; k < visibilityEmitters.Count; k++)
                    {
                        if ((visibilityEmitters[k] - p).sqrMagnitude < 1f) { exists = true; break; }
                    }
                    if (!exists)
                        visibilityEmitters.Add(p);
                }
            }

            UpdateFogTexturePixels();
            UpdateBuildingPomFlattenMask(buildingWorldPositions);
            CullPropsByVisibility();
        }

        public List<SavedVector2> ExportVisibilityCenters()
        {
            var list = new List<SavedVector2>(visibilityEmitters.Count);
            for (int i = 0; i < visibilityEmitters.Count; i++)
                list.Add(new SavedVector2 { x = visibilityEmitters[i].x, z = visibilityEmitters[i].y });
            return list;
        }

        public void IncludeRockCameraFloor(Vector3 point, float clearance, ref float floorY)
        {
            if (generated == null || generated.Rocks.Count == 0)
                return;

            int bx = Mathf.FloorToInt(point.x / RockBucketSize);
            int bz = Mathf.FloorToInt(point.z / RockBucketSize);
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!rockSpatialBuckets.TryGetValue(PackKey(bx + dx, bz + dz), out List<int> indices))
                        continue;
                    for (int i = 0; i < indices.Count; i++)
                    {
                        RockPlacement r = generated.Rocks[indices[i]];
                        float rx = point.x - r.Position.x;
                        float rz = point.z - r.Position.z;
                        float rad = r.Radius + clearance;
                        if (rx * rx + rz * rz <= rad * rad)
                        {
                            float top = r.TopY + clearance;
                            if (top > floorY)
                                floorY = top;
                        }
                    }
                }
            }
        }

        public bool IsVisible(float worldX, float worldZ)
        {
            if (generated == null) return true;
            float rSq = Settings.visibilityRadius * Settings.visibilityRadius;
            for (int i = 0; i < visibilityEmitters.Count; i++)
            {
                float dx = worldX - visibilityEmitters[i].x;
                float dz = worldZ - visibilityEmitters[i].y;
                if (dx * dx + dz * dz <= rSq)
                    return true;
            }
            return false;
        }

        public float SampleHeightWorld(float worldX, float worldZ)
        {
            if (generated == null || currentMeters == null)
                return terrain != null ? terrain.SampleHeight(new Vector3(worldX, 0f, worldZ)) + terrain.transform.position.y : 0f;

            float step = generated.MapSize / (generated.Resolution - 1);
            return ColonyTerrainGenerator.SampleHeightBilinear(currentMeters, generated.Resolution, generated.TerrainOrigin, step, worldX, worldZ);
        }

        public float SampleSlopeWorld(float worldX, float worldZ)
        {
            if (generated == null || cachedSlopeDeg == null) return 0f;
            float step = generated.MapSize / (generated.Resolution - 1);
            int ix = Mathf.Clamp(Mathf.RoundToInt((worldX - generated.TerrainOrigin.x) / step), 0, generated.Resolution - 1);
            int iz = Mathf.Clamp(Mathf.RoundToInt((worldZ - generated.TerrainOrigin.z) / step), 0, generated.Resolution - 1);
            return cachedSlopeDeg[iz * generated.Resolution + ix];
        }

        public Color SampleBiomeWeightsWorld(float worldX, float worldZ)
        {
            if (generated == null || biomePixels == null) return new Color(1, 0, 0, 0);
            int tx = Mathf.Clamp(Mathf.RoundToInt((worldX - generated.TerrainOrigin.x) / generated.MapSize * (surfaceTexRes - 1)), 0, surfaceTexRes - 1);
            int tz = Mathf.Clamp(Mathf.RoundToInt((worldZ - generated.TerrainOrigin.z) / generated.MapSize * (surfaceTexRes - 1)), 0, surfaceTexRes - 1);
            return biomePixels[tz * surfaceTexRes + tx];
        }

        public TerrainFeatureFlags SampleFeaturesWorld(float worldX, float worldZ)
        {
            if (generated == null) return TerrainFeatureFlags.None;
            float step = generated.MapSize / (generated.Resolution - 1);
            int ix = Mathf.Clamp(Mathf.RoundToInt((worldX - generated.TerrainOrigin.x) / step), 0, generated.Resolution - 1);
            int iz = Mathf.Clamp(Mathf.RoundToInt((worldZ - generated.TerrainOrigin.z) / step), 0, generated.Resolution - 1);
            TerrainFeatureFlags flags = generated.FeatureMask[iz * generated.Resolution + ix];
            // Avoid sending a carrier ankle-deep into the river when heightmap vertices are
            // farther apart than movement cells. Match the interpolated bed to the water surface.
            if (river != null && (flags & (TerrainFeatureFlags.Water | TerrainFeatureFlags.MoistGround)) != 0 &&
                river.TryLevel(new Vector2(worldX, worldZ), out float waterY))
            {
                if (SampleHeightWorld(worldX, worldZ) <= waterY)
                    flags |= TerrainFeatureFlags.Water;
                else
                    flags &= ~TerrainFeatureFlags.Water;
            }
            return flags;
        }

        public bool IsInsidePlayableWorld(float worldX, float worldZ)
        {
            if (generated == null) return true;
            Vector2 min = PlayableWorldMin;
            Vector2 max = PlayableWorldMax;
            return worldX >= min.x && worldX <= max.x && worldZ >= min.y && worldZ <= max.y;
        }

        public bool IsCellInsidePlayable(int cellX, int cellZ)
        {
            float wx = cellOriginX + cellX * cellSize;
            float wz = cellOriginZ + cellZ * cellSize;
            return IsInsidePlayableWorld(wx, wz);
        }

        // The wet channel is protected by ValidateTerraform. Blocked land cells are checked
        // by the pathfinder on each new route, including after a raid or terrain edit.
        private void CollectRiverBanks()
        {
            riverBanks.Clear();
            if (river == null) return;
            int cx = Mathf.RoundToInt((river.Center.x - cellOriginX) / cellSize);
            int cz = Mathf.RoundToInt((river.Center.y - cellOriginZ) / cellSize);
            int radius = Mathf.CeilToInt(ColonyRiver.BoundsRadius / cellSize);
            bool Water(float x, float z) => (SampleFeaturesWorld(x, z) & TerrainFeatureFlags.Water) != 0;
            for (int z = cz - radius; z <= cz + radius; z++)
            {
                for (int x = cx - radius; x <= cx + radius; x++)
                {
                    float wx = cellOriginX + x * cellSize, wz = cellOriginZ + z * cellSize;
                    if (!river.NearChannel(new Vector2(wx, wz)) || Water(wx, wz))
                        continue;
                    if (Water(wx - cellSize, wz) || Water(wx + cellSize, wz) ||
                        Water(wx, wz - cellSize) || Water(wx, wz + cellSize))
                        riverBanks.Add(new ColonyTrail { x = x, z = z });
                }
            }
        }

        internal string RiverDistance(ColonyFootprint lot)
        {
            if (riverBanks.Count == 0) return "Река недоступна";
            float nearest = float.MaxValue;
            int x = lot.EntranceX, z = lot.EntranceZ;
            foreach (ColonyTrail bank in riverBanks)
            {
                float dx = bank.x - x, dz = bank.z - z;
                nearest = Mathf.Min(nearest, dx * dx + dz * dz);
            }
            return $"До берега по прямой · {Mathf.CeilToInt(Mathf.Sqrt(nearest) * cellSize)} м";
        }

        public bool IsCellImpassable(int cellX, int cellZ)
        {
            if (generated == null) return false;
            float wx = cellOriginX + cellX * cellSize;
            float wz = cellOriginZ + cellZ * cellSize;
            if (!IsInsidePlayableWorld(wx, wz))
                return true;

            TerrainFeatureFlags f = SampleFeaturesWorld(wx, wz);
            if ((f & (TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.Water |
                      TerrainFeatureFlags.Rock | TerrainFeatureFlags.CanyonWall)) != 0)
                return true;

            return SampleSlopeWorld(wx, wz) >= Settings.impassableSlopeDegrees;
        }

        public bool TryGetSilverCover(int cellX, int cellZ, out float meters)
        {
            meters = 0f;
            if (generated == null || !IsCellInsidePlayable(cellX, cellZ))
                return false;
            float wx = cellOriginX + cellX * cellSize;
            float wz = cellOriginZ + cellZ * cellSize;
            const TerrainFeatureFlags excluded = TerrainFeatureFlags.BorderMountain | TerrainFeatureFlags.Rock |
                TerrainFeatureFlags.CanyonWall | TerrainFeatureFlags.Riverbed | TerrainFeatureFlags.Water |
                TerrainFeatureFlags.MoistGround;
            if ((SampleFeaturesWorld(wx, wz) & excluded) != 0)
                return false;

            // Geology follows the original relief. Raising or lowering the surface cannot turn basalt into silver.
            int res = generated.Resolution;
            float step = generated.MapSize / (res - 1);
            float natural = ColonyTerrainGenerator.SampleHeightBilinear(generated.BaseMeters, res,
                generated.TerrainOrigin, step, wx, wz);
            float plateau = Settings.baseInteriorElevation + Settings.interiorReliefRange * Settings.plateauThreshold;
            if (natural >= plateau)
                return false;
            meters = ColonySoilState.CrustMeters + (SampleHeightWorld(wx, wz) - natural);
            return true;
        }

        public float GetSlopeSpeedMultiplier(float cellX, float cellZ)
        {
            if (generated == null) return 1f;
            float wx = cellOriginX + cellX * cellSize;
            float wz = cellOriginZ + cellZ * cellSize;
            float slope = SampleSlopeWorld(wx, wz);
            float start = Settings.slopeSlowdownStartDegrees;
            float full = Mathf.Max(start + 0.5f, Settings.slopeSlowdownFullDegrees);
            if (slope <= start) return 1f;
            if (slope >= full) return Settings.slopeSpeedMultiplier;
            float t = (slope - start) / (full - start);
            t = t * t * (3f - 2f * t);
            return Mathf.Lerp(1f, Settings.slopeSpeedMultiplier, t);
        }

        private static int FootprintSamples(float sizeX, float sizeZ) =>
            Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(sizeX, sizeZ)) + 1, 3, 7);

        internal float GetFoundationHeight(float worldX, float worldZ, float sizeX, float sizeZ)
        {
            // The top face of a large pad must clear the highest point, including its uphill edge.
            int n = FootprintSamples(sizeX, sizeZ);
            float top = SampleHeightWorld(worldX, worldZ);
            for (int z = 0; z < n; z++)
            {
                float pz = worldZ + (z / (float)(n - 1) - 0.5f) * sizeZ;
                for (int x = 0; x < n; x++)
                {
                    float px = worldX + (x / (float)(n - 1) - 0.5f) * sizeX;
                    top = Mathf.Max(top, SampleHeightWorld(px, pz));
                }
            }
            return top;
        }

        public string ValidateFootprintPlacement(float cellX, float cellZ, float sizeCellsX, float sizeCellsZ, bool checkVisibility)
        {
            float wx = cellOriginX + cellX * cellSize;
            float wz = cellOriginZ + cellZ * cellSize;
            return ValidateBuildingPlacement(wx, wz, sizeCellsX * cellSize, sizeCellsZ * cellSize, checkVisibility);
        }

        public string ValidateBuildingPlacement(float worldX, float worldZ, float sizeX, float sizeZ, bool checkVisibility = true)
        {
            if (generated == null) return null;

            float hx = sizeX * 0.5f;
            float hz = sizeZ * 0.5f;
            if (!IsInsidePlayableWorld(worldX - hx, worldZ - hz) ||
                !IsInsidePlayableWorld(worldX + hx, worldZ + hz))
                return "Горная граница недоступна для строительства.";

            if (checkVisibility && !IsVisible(worldX, worldZ))
                return "Нельзя строить в тумане.";

            int gridN = FootprintSamples(sizeX, sizeZ);

            float minH = float.MaxValue;
            float maxH = float.MinValue;
            float maxSlope = 0f;

            for (int sz = 0; sz < gridN; sz++)
            {
                float tz = gridN == 1 ? 0.5f : sz / (float)(gridN - 1);
                float pz = worldZ - hz + tz * sizeZ;
                for (int sx = 0; sx < gridN; sx++)
                {
                    float tx = gridN == 1 ? 0.5f : sx / (float)(gridN - 1);
                    float px = worldX - hx + tx * sizeX;

                    if (checkVisibility && !IsVisible(px, pz))
                        return "Часть площадки скрыта туманом.";
                    TerrainFeatureFlags f = SampleFeaturesWorld(px, pz);
                    if ((f & TerrainFeatureFlags.BorderMountain) != 0)
                        return "Горная граница недоступна для строительства.";
                    if ((f & TerrainFeatureFlags.Water) != 0)
                        return "Нельзя строить на воде.";
                    if ((f & (TerrainFeatureFlags.Rock | TerrainFeatureFlags.RockClearance)) != 0)
                        return "Нельзя строить на скале или вплотную к ней.";
                    if ((f & TerrainFeatureFlags.Riverbed) != 0)
                        return "Нельзя строить в пересохшем русле.";
                    if ((f & TerrainFeatureFlags.CanyonWall) != 0)
                        return "Нельзя строить на стенке каньона.";

                    float h = SampleHeightWorld(px, pz);
                    if (h < minH) minH = h;
                    if (h > maxH) maxH = h;

                    float slope = SampleSlopeWorld(px, pz);
                    if (slope > maxSlope) maxSlope = slope;
                }
            }

            float dxH = Math.Abs(SampleHeightWorld(worldX + hx, worldZ) - SampleHeightWorld(worldX - hx, worldZ)) / Mathf.Max(0.25f, sizeX);
            float dzH = Math.Abs(SampleHeightWorld(worldX, worldZ + hz) - SampleHeightWorld(worldX, worldZ - hz)) / Mathf.Max(0.25f, sizeZ);
            float localSlope = Mathf.Atan(Mathf.Sqrt(dxH * dxH + dzH * dzH)) * Mathf.Rad2Deg;
            if (localSlope > maxSlope) maxSlope = localSlope;

            if (maxSlope > Settings.maxBuildSlopeDegrees)
                return $"Слишком крутой склон ({maxSlope:0.0}° > {Settings.maxBuildSlopeDegrees:0.#}°).";

            if (maxH - minH > Settings.maxBuildHeightDiff)
                return $"Слишком большой перепад высот ({maxH - minH:0.00} м > {Settings.maxBuildHeightDiff:0.##} м).";

            return null;
        }

        public bool ValidateTerraform(float worldX, float worldZ, int direction,
            IReadOnlyList<ColonyBuilding> buildings, out string reason)
        {
            reason = null;
            if (generated == null)
            {
                reason = "Рельеф не инициализирован.";
                return false;
            }
            if (direction != 1 && direction != -1)
            {
                reason = "Неверное направление правки рельефа.";
                return false;
            }
            if (!IsVisible(worldX, worldZ))
            {
                reason = "Нельзя изменять рельеф в тумане.";
                return false;
            }

            float halfBrush = Settings.terraformBrushSize * 0.5f;
            float outerHalf = halfBrush + Mathf.Max(generated.MapSize / (generated.Resolution - 1), Settings.terraformBlendMargin);
            if (!IsInsidePlayableWorld(worldX - outerHalf, worldZ - outerHalf) ||
                !IsInsidePlayableWorld(worldX + outerHalf, worldZ + outerHalf))
            {
                reason = "Нельзя изменять горный край карты.";
                return false;
            }

            float buildingPad = outerHalf + cellSize * 0.65f;
            if (Mathf.Abs(worldX - generated.StartWorldPos.x) < buildingPad &&
                Mathf.Abs(worldZ - generated.StartWorldPos.y) < buildingPad)
            {
                reason = "Нельзя изменять землю под местом высадки.";
                return false;
            }

            if (buildings != null)
            {
                for (int i = 0; i < buildings.Count; i++)
                {
                    ColonyFootprint fp = buildings[i].Footprint;
                    float bx = cellOriginX + fp.X * cellSize;
                    float bz = cellOriginZ + fp.Z * cellSize;
                    float padX = buildingPad + (fp.Width - 1) * cellSize * 0.5f;
                    float padZ = buildingPad + (fp.Depth - 1) * cellSize * 0.5f;
                    if (Mathf.Abs(worldX - bx) < padX && Mathf.Abs(worldZ - bz) < padZ)
                    {
                        reason = "Нельзя изменять землю под зданием или стройкой.";
                        return false;
                    }
                    if (Mathf.Abs(worldX - (cellOriginX + fp.EntranceX * cellSize)) < buildingPad &&
                        Mathf.Abs(worldZ - (cellOriginZ + fp.EntranceZ * cellSize)) < buildingPad)
                    {
                        reason = "Нельзя изменять землю у входа.";
                        return false;
                    }
                }
            }

            int res = generated.Resolution;
            float step = generated.MapSize / (res - 1);
            int ix0 = Mathf.Clamp(Mathf.FloorToInt((worldX - outerHalf - generated.TerrainOrigin.x) / step), 0, res - 1);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt((worldX + outerHalf - generated.TerrainOrigin.x) / step), 0, res - 1);
            int iz0 = Mathf.Clamp(Mathf.FloorToInt((worldZ - outerHalf - generated.TerrainOrigin.z) / step), 0, res - 1);
            int iz1 = Mathf.Clamp(Mathf.CeilToInt((worldZ + outerHalf - generated.TerrainOrigin.z) / step), 0, res - 1);

            bool anyCanMove = false;
            for (int iz = iz0; iz <= iz1; iz++)
            {
                float wz = generated.TerrainOrigin.z + iz * step;
                bool inCoreZ = Mathf.Abs(wz - worldZ) <= halfBrush + step * 0.5f;
                int row = iz * res;
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float wx = generated.TerrainOrigin.x + ix * step;
                    bool inCore = inCoreZ && Mathf.Abs(wx - worldX) <= halfBrush + step * 0.5f;
                    TerrainFeatureFlags f = generated.FeatureMask[row + ix];

                    if ((f & TerrainFeatureFlags.BorderMountain) != 0)
                    {
                        reason = "Нельзя изменять горный край карты.";
                        return false;
                    }
                    if ((f & TerrainFeatureFlags.Water) != 0)
                    {
                        reason = "Нельзя изменять рельеф под водой.";
                        return false;
                    }
                    if ((f & TerrainFeatureFlags.Rock) != 0)
                    {
                        reason = "Нельзя изменять рельеф под скалой.";
                        return false;
                    }

                    if (inCore)
                    {
                        float delta = currentMeters[row + ix] - generated.BaseMeters[row + ix];
                        if ((direction > 0 && delta < Settings.terraformMaxDelta - 0.01f) ||
                            (direction < 0 && delta > -Settings.terraformMaxDelta + 0.01f))
                            anyCanMove = true;
                    }
                }
            }

            if (!anyCanMove)
            {
                reason = direction > 0
                    ? $"Достигнут предел подъёма (+{Settings.terraformMaxDelta:0.#} м)."
                    : $"Достигнут предел опускания (−{Settings.terraformMaxDelta:0.#} м).";
                return false;
            }

            return true;
        }

        // Preview and commit evaluate the same clamped, feathered patch, including the outer slope.
        internal bool Terraform(float worldX, float worldZ, int direction, ColonySoilState soil,
            SoilSurvey survey, bool commit)
        {
            survey.Clear();
            if (generated == null || currentMeters == null) return false;

            int res = generated.Resolution;
            float step = generated.MapSize / (res - 1);
            float halfBrush = Settings.terraformBrushSize * 0.5f;
            float margin = Mathf.Max(step, Settings.terraformBlendMargin);
            float outerHalf = halfBrush + margin;

            int ix0 = Mathf.Clamp(Mathf.FloorToInt((worldX - outerHalf - generated.TerrainOrigin.x) / step), 1, res - 2);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt((worldX + outerHalf - generated.TerrainOrigin.x) / step), 1, res - 2);
            int iz0 = Mathf.Clamp(Mathf.FloorToInt((worldZ - outerHalf - generated.TerrainOrigin.z) / step), 1, res - 2);
            int iz1 = Mathf.Clamp(Mathf.CeilToInt((worldZ + outerHalf - generated.TerrainOrigin.z) / step), 1, res - 2);

            float deltaStep = direction * Settings.terraformStepHeight;
            float maxDelta = Settings.terraformMaxDelta;
            float invMax = 1f / generated.MaxHeight;

            int w = ix1 - ix0 + 1;
            int h = iz1 - iz0 + 1;
            if (brushPatch == null || brushPatch.GetLength(0) != h || brushPatch.GetLength(1) != w)
                brushPatch = new float[h, w];
            float[,] patch = brushPatch;
            bool changed = false;

            for (int iz = iz0; iz <= iz1; iz++)
            {
                float dz = Mathf.Max(0f, Mathf.Abs((generated.TerrainOrigin.z + iz * step) - worldZ) - halfBrush);
                int row = iz * res;
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs((generated.TerrainOrigin.x + ix * step) - worldX) - halfBrush);
                    float edgeDist = Mathf.Sqrt(dx * dx + dz * dz);
                    int idx = row + ix;

                    float currentH = currentMeters[idx];
                    if (edgeDist < margin)
                    {
                        float t = edgeDist / margin;
                        float weight = 1f - t * t * (3f - 2f * t);
                        float baseH = generated.BaseMeters[idx];
                        float nextDelta = Mathf.Clamp((currentH - baseH) + deltaStep * weight, -maxDelta, maxDelta);
                        float nextH = Mathf.Clamp(baseH + nextDelta, 1f, generated.MaxHeight - 1f);
                        if (Mathf.Abs(nextH - currentH) > 0.0001f)
                        {
                            currentH = nextH;
                            changed = true;
                        }
                    }
                    patch[iz - iz0, ix - ix0] = currentH;
                }
            }

            if (!changed) return false;
            if (direction < 0)
                SurveyCuts(soil, survey, patch, ix0, iz0, ix1, iz1, step);
            if (!commit)
                return true;

            for (int iz = iz0; iz <= iz1; iz++)
            {
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    int idx = iz * res + ix;
                    float nextH = patch[iz - iz0, ix - ix0];
                    float norm = Mathf.Clamp01(nextH * invMax);
                    generated.NormalizedHeights[iz, ix] = norm;
                    patch[iz - iz0, ix - ix0] = norm;
                    if (nextH == currentMeters[idx])
                        continue;
                    currentMeters[idx] = nextH;
                    long key = PackKey(ix, iz);
                    float storedDelta = nextH - generated.BaseMeters[idx];
                    if (Mathf.Abs(storedDelta) > 0.0005f)
                        heightDeltas[key] = storedDelta;
                    else
                        heightDeltas.Remove(key);
                }
            }

            if (runtimeTerrainData != null)
                runtimeTerrainData.SetHeights(ix0, iz0, patch);

            RecomputeSlopes(Mathf.Max(0, ix0 - 1), Mathf.Min(res - 1, ix1 + 1),
                Mathf.Max(0, iz0 - 1), Mathf.Min(res - 1, iz1 + 1));

            // Immediately update BOTH surface tint AND biome weights on the edited spot (zero holes or stretching!).
            UpdateSurfaceAndBiomeRegion(Mathf.Max(0, ix0 - 2), Mathf.Min(res - 1, ix1 + 2),
                Mathf.Max(0, iz0 - 2), Mathf.Min(res - 1, iz1 + 2));

            return true;
        }

        private void SurveyCuts(ColonySoilState soil, SoilSurvey survey, float[,] patch,
            int ix0, int iz0, int ix1, int iz1, float step)
        {
            // The terrain vertices are coarser than path cells. Interpolate the proposed heights
            // at exactly the same cell centres used by foundations and the dust exclusion map.
            Vector3 origin = generated.TerrainOrigin;
            int x0 = Mathf.CeilToInt((origin.x + ix0 * step - cellOriginX) / cellSize);
            int x1 = Mathf.FloorToInt((origin.x + ix1 * step - cellOriginX) / cellSize);
            int z0 = Mathf.CeilToInt((origin.z + iz0 * step - cellOriginZ) / cellSize);
            int z1 = Mathf.FloorToInt((origin.z + iz1 * step - cellOriginZ) / cellSize);
            for (int z = z0; z <= z1; z++)
            {
                float wz = cellOriginZ + z * cellSize;
                float fz = (wz - origin.z) / step - iz0;
                int j = Mathf.Clamp(Mathf.FloorToInt(fz), 0, iz1 - iz0 - 1);
                for (int x = x0; x <= x1; x++)
                {
                    float wx = cellOriginX + x * cellSize;
                    float fx = (wx - origin.x) / step - ix0;
                    int i = Mathf.Clamp(Mathf.FloorToInt(fx), 0, ix1 - ix0 - 1);
                    float south = Mathf.Lerp(patch[j, i], patch[j, i + 1], fx - i);
                    float north = Mathf.Lerp(patch[j + 1, i], patch[j + 1, i + 1], fx - i);
                    float after = Mathf.Lerp(south, north, fz - j);
                    survey.Sample(soil, this, x, z, SampleHeightWorld(wx, wz) - after);
                }
            }
        }

        public List<TerrainDeltaEntry> ExportTerrainDeltas()
        {
            var result = new List<TerrainDeltaEntry>(heightDeltas.Count);
            foreach (KeyValuePair<long, float> kvp in heightDeltas)
            {
                UnpackKey(kvp.Key, out int x, out int z);
                result.Add(new TerrainDeltaEntry { x = x, z = z, delta = kvp.Value });
            }
            return result;
        }

        private void ApplyToUnityTerrain()
        {
            if (terrain == null) return;

            if (runtimeTerrainData != null)
            {
                Object.Destroy(runtimeTerrainData);
                runtimeTerrainData = null;
            }

            runtimeTerrainData = new TerrainData
            {
                name = $"ColonyRuntimeTerrain_{generated.Seed}",
                heightmapResolution = generated.Resolution,
                size = new Vector3(generated.MapSize, generated.MaxHeight, generated.MapSize)
            };
            runtimeTerrainData.SetHeights(0, 0, generated.NormalizedHeights);

            terrain.terrainData = runtimeTerrainData;
            if (terrainCollider != null)
                terrainCollider.terrainData = runtimeTerrainData;

            terrain.transform.position = generated.TerrainOrigin;
            terrain.drawInstanced = false;
            terrain.heightmapPixelError = Settings.qualityPreset == TerrainQualityPreset.High ? 5f : 8f;
            terrain.basemapDistance = Settings.visibilityRadius + 200f;
            terrain.shadowCastingMode = ShadowCastingMode.TwoSided;
            if (terrainMaterial != null)
                terrain.materialTemplate = terrainMaterial;
            terrain.Flush();
        }

        private void RecomputeSlopes(int minX, int maxX, int minZ, int maxZ)
        {
            int res = generated.Resolution;
            float step = generated.MapSize / (res - 1);
            for (int iz = minZ; iz <= maxZ; iz++)
            {
                int row = iz * res;
                for (int ix = minX; ix <= maxX; ix++)
                    cachedSlopeDeg[row + ix] = ColonyTerrainGenerator.SampleSlopeDegrees(currentMeters, res, step, ix, iz);
            }
        }

        private void BuildSurfaceAndBiomeTextures()
        {
            int res = Mathf.Clamp(Settings.surfaceTextureResolution, 256, 2048);
            if (surfaceTexture == null || biomeTexture == null || surfaceTexRes != res)
            {
                if (surfaceTexture != null) Object.Destroy(surfaceTexture);
                if (biomeTexture != null) Object.Destroy(biomeTexture);
                surfaceTexRes = res;
                surfaceTexture = new Texture2D(res, res, TextureFormat.RGBA32, true, false)
                {
                    name = "ColonyTerrainSurface",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                biomeTexture = new Texture2D(res, res, TextureFormat.RGBA32, false, true)
                {
                    name = "ColonyTerrainBiomes",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                surfacePixels = new Color32[res * res];
                biomePixels = new Color32[res * res];
            }

            PaintSurfaceAndBiomePixels(0, res - 1, 0, res - 1, preserveAlpha: false);
            surfaceTexture.SetPixels32(surfacePixels);
            surfaceTexture.Apply(true, false);

            biomeTexture.SetPixels32(biomePixels);
            biomeTexture.Apply(false, false);

            Shader.SetGlobalTexture(SurfaceTexId, surfaceTexture);
            Shader.SetGlobalTexture(BiomeTexId, biomeTexture);
            if (terrainMaterial != null)
            {
                terrainMaterial.SetTexture(SurfaceTexId, surfaceTexture);
                terrainMaterial.SetTexture(BiomeTexId, biomeTexture);
            }
        }

        private void UpdateSurfaceAndBiomeRegion(int minIx, int maxIx, int minIz, int maxIz)
        {
            if (surfaceTexture == null || biomeTexture == null) return;
            float scale = (surfaceTexRes - 1) / (float)(generated.Resolution - 1);
            int tx0 = Mathf.Clamp(Mathf.FloorToInt(minIx * scale) - 1, 0, surfaceTexRes - 1);
            int tx1 = Mathf.Clamp(Mathf.CeilToInt(maxIx * scale) + 1, 0, surfaceTexRes - 1);
            int tz0 = Mathf.Clamp(Mathf.FloorToInt(minIz * scale) - 1, 0, surfaceTexRes - 1);
            int tz1 = Mathf.Clamp(Mathf.CeilToInt(maxIz * scale) + 1, 0, surfaceTexRes - 1);

            PaintSurfaceAndBiomePixels(tx0, tx1, tz0, tz1, preserveAlpha: true);
            int pw = tx1 - tx0 + 1;
            int ph = tz1 - tz0 + 1;
            Color32[] subSurf = new Color32[pw * ph];
            Color32[] subBiome = new Color32[pw * ph];
            for (int z = 0; z < ph; z++)
            {
                Array.Copy(surfacePixels, (tz0 + z) * surfaceTexRes + tx0, subSurf, z * pw, pw);
                Array.Copy(biomePixels, (tz0 + z) * surfaceTexRes + tx0, subBiome, z * pw, pw);
            }

            surfaceTexture.SetPixels32(tx0, tz0, pw, ph, subSurf);
            surfaceTexture.Apply(true, false);

            biomeTexture.SetPixels32(tx0, tz0, pw, ph, subBiome);
            biomeTexture.Apply(false, false);
        }

        private void UpdateBuildingPomFlattenMask(IReadOnlyList<Vector2> buildingWorldPositions)
        {
            if (surfaceTexture == null || surfacePixels == null || generated == null)
                return;

            // Clear previously stamped building flatten rects.
            int dirtyMinX = surfaceTexRes, dirtyMaxX = -1, dirtyMinZ = surfaceTexRes, dirtyMaxZ = -1;
            for (int i = 0; i < stampedBuildingMasks.Count; i++)
            {
                RectInt r = stampedBuildingMasks[i];
                dirtyMinX = Mathf.Min(dirtyMinX, r.xMin);
                dirtyMaxX = Mathf.Max(dirtyMaxX, r.xMax);
                dirtyMinZ = Mathf.Min(dirtyMinZ, r.yMin);
                dirtyMaxZ = Mathf.Max(dirtyMaxZ, r.yMax);
                for (int tz = r.yMin; tz <= r.yMax; tz++)
                {
                    int row = tz * surfaceTexRes;
                    for (int tx = r.xMin; tx <= r.xMax; tx++)
                        surfacePixels[row + tx].a = 0;
                }
            }
            stampedBuildingMasks.Clear();

            StampSingleBuildingFlatten(generated.StartWorldPos.x, generated.StartWorldPos.y, 4.5f,
                ref dirtyMinX, ref dirtyMaxX, ref dirtyMinZ, ref dirtyMaxZ);

            if (buildingWorldPositions != null)
            {
                for (int i = 0; i < buildingWorldPositions.Count; i++)
                    StampSingleBuildingFlatten(buildingWorldPositions[i].x, buildingWorldPositions[i].y, 3.8f,
                        ref dirtyMinX, ref dirtyMaxX, ref dirtyMinZ, ref dirtyMaxZ);
            }

            if (dirtyMaxX >= dirtyMinX && dirtyMaxZ >= dirtyMinZ)
            {
                int pw = dirtyMaxX - dirtyMinX + 1;
                int ph = dirtyMaxZ - dirtyMinZ + 1;
                Color32[] sub = new Color32[pw * ph];
                for (int z = 0; z < ph; z++)
                    Array.Copy(surfacePixels, (dirtyMinZ + z) * surfaceTexRes + dirtyMinX, sub, z * pw, pw);
                surfaceTexture.SetPixels32(dirtyMinX, dirtyMinZ, pw, ph, sub);
                surfaceTexture.Apply(true, false);
            }
        }

        private void StampSingleBuildingFlatten(float wx, float wz, float radiusMeters,
            ref int dirtyMinX, ref int dirtyMaxX, ref int dirtyMinZ, ref int dirtyMaxZ)
        {
            float texelPerMeter = (surfaceTexRes - 1) / generated.MapSize;
            float cx = (wx - generated.TerrainOrigin.x) * texelPerMeter;
            float cz = (wz - generated.TerrainOrigin.z) * texelPerMeter;
            float rTex = Mathf.Max(1.4f, radiusMeters * texelPerMeter);

            int x0 = Mathf.Clamp(Mathf.FloorToInt(cx - rTex), 0, surfaceTexRes - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(cx + rTex), 0, surfaceTexRes - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt(cz - rTex), 0, surfaceTexRes - 1);
            int z1 = Mathf.Clamp(Mathf.CeilToInt(cz + rTex), 0, surfaceTexRes - 1);

            stampedBuildingMasks.Add(new RectInt(x0, z0, x1 - x0, z1 - z0));
            dirtyMinX = Mathf.Min(dirtyMinX, x0);
            dirtyMaxX = Mathf.Max(dirtyMaxX, x1);
            dirtyMinZ = Mathf.Min(dirtyMinZ, z0);
            dirtyMaxZ = Mathf.Max(dirtyMaxZ, z1);

            for (int tz = z0; tz <= z1; tz++)
            {
                float dz = (tz - cz) / rTex;
                int row = tz * surfaceTexRes;
                for (int tx = x0; tx <= x1; tx++)
                {
                    float dx = (tx - cx) / rTex;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d >= 1f) continue;
                    byte val = (byte)Mathf.RoundToInt((1f - Smooth01(d)) * 255f);
                    if (val > surfacePixels[row + tx].a)
                        surfacePixels[row + tx].a = val;
                }
            }
        }

        private void PaintSurfaceAndBiomePixels(int tx0, int tx1, int tz0, int tz1, bool preserveAlpha)
        {
            int hRes = generated.Resolution;
            float toH = (hRes - 1) / (float)(surfaceTexRes - 1);
            float baseH = Settings.baseInteriorElevation;
            float range = Mathf.Max(1f, Settings.interiorReliefRange);
            float blendW = Mathf.Clamp(Settings.biomeBlendWidth, 0.1f, 0.6f);

            Color lowland = Settings.lowlandColor;
            Color midland = Settings.midlandColor;
            Color plateau = Settings.plateauColor;
            Color slopeRock = Settings.slopeRockColor;
            Color mountain = Settings.mountainColor;
            Color riverbed = Settings.riverbedColor;
            Color moist = Settings.moistGroundColor;

            for (int tz = tz0; tz <= tz1; tz++)
            {
                int iz = Mathf.Clamp(Mathf.RoundToInt(tz * toH), 0, hRes - 1);
                int hRow = iz * hRes;
                int pRow = tz * surfaceTexRes;
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    int ix = Mathf.Clamp(Mathf.RoundToInt(tx * toH), 0, hRes - 1);
                    int idx = hRow + ix;
                    float elev = currentMeters[idx];
                    float slope = cachedSlopeDeg[idx];
                    TerrainFeatureFlags f = generated.FeatureMask[idx];
                    float macro = generated.BiomeMacroField != null ? generated.BiomeMacroField[idx] : 0.5f;
                    float moisture = generated.MoistureField != null ? generated.MoistureField[idx] : 0f;

                    float hNorm = Mathf.Clamp01((elev - baseH) / range);

                    // --- 1. Compute 4 Biome Weights (R: sandy_gravel_02, G: river_small_rocks, B: rocks_ground_03, A: rocks_ground_05) ---
                    // Combine elevation + large smooth noise for wide organic sandy-plain vs rocky-steppe regions:
                    float steppeDrive = hNorm * 0.55f + macro * 0.65f;
                    float wSteppe = SmoothRange(0.56f - blendW * 0.5f, 0.56f + blendW * 0.5f, steppeDrive);
                    float wSandy = 1f - wSteppe;

                    // River pebble / basin biome around dry riverbeds, ponds, and low moist troughs:
                    float lowBasin = (1f - SmoothRange(0.08f, 0.34f, hNorm)) * SmoothRange(0.32f, 0.62f, 1f - macro) * 0.55f;
                    float riverDrive = Mathf.Max(moisture, lowBasin);
                    if ((f & (TerrainFeatureFlags.Riverbed | TerrainFeatureFlags.MoistGround | TerrainFeatureFlags.Water)) != 0)
                        riverDrive = Mathf.Max(riverDrive, 0.92f);
                    float wRiver = SmoothRange(0.16f, 0.16f + blendW * 0.85f, riverDrive);

                    wSandy *= (1f - wRiver);
                    wSteppe *= (1f - wRiver);

                    // Steep slopes, canyon walls, and mountains always expose Biome 3 (rocks_ground_05), regardless of biome!
                    float cliffDrive = SmoothRange(11f, 25f, slope);
                    if ((f & (TerrainFeatureFlags.CanyonWall | TerrainFeatureFlags.BorderMountain)) != 0)
                        cliffDrive = Mathf.Max(cliffDrive, 0.88f);
                    if ((f & TerrainFeatureFlags.Rock) != 0)
                        cliffDrive = Mathf.Max(cliffDrive, 0.65f);

                    wSandy *= (1f - cliffDrive);
                    wRiver *= (1f - cliffDrive);
                    wSteppe *= (1f - cliffDrive);
                    float wCliff = cliffDrive;

                    float wSum = Mathf.Max(0.0001f, wSandy + wRiver + wSteppe + wCliff);
                    biomePixels[pRow + tx] = new Color32(
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(wSandy / wSum) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(wRiver / wSum) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(wSteppe / wSum) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(wCliff / wSum) * 255f));

                    // --- 2. Harmonized Arid Planet Surface Tint ---
                    Color c = hNorm < 0.52f
                        ? Color.Lerp(lowland, midland, hNorm / 0.52f)
                        : Color.Lerp(midland, plateau, (hNorm - 0.52f) / 0.48f);

                    float mtnT = Mathf.Clamp01((elev - (baseH + range + 8f)) / 65f);
                    if ((f & TerrainFeatureFlags.BorderMountain) != 0)
                        mtnT = Mathf.Max(mtnT, 0.50f);
                    c = Color.Lerp(c, mountain, mtnT);

                    if ((f & TerrainFeatureFlags.Riverbed) != 0)
                        c = Color.Lerp(c, riverbed, 0.55f);
                    if ((f & TerrainFeatureFlags.MoistGround) != 0)
                        c = Color.Lerp(c, moist, 0.65f);
                    if ((f & TerrainFeatureFlags.Water) != 0)
                        c = Color.Lerp(c, moist * 0.78f, 0.80f);

                    float rockT = Mathf.Clamp01((slope - 6f) / 20f);
                    if ((f & TerrainFeatureFlags.CanyonWall) != 0)
                        rockT = Mathf.Max(rockT, 0.75f);
                    c = Color.Lerp(c, slopeRock, rockT * 0.72f);

                    byte prevAlpha = preserveAlpha ? surfacePixels[pRow + tx].a : (byte)0;
                    Color32 c32 = (Color32)c;
                    c32.a = prevAlpha;
                    surfacePixels[pRow + tx] = c32;
                }
            }
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(0.0001f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private void InitFogTexture()
        {
            if (fogTexture == null)
            {
                fogTexture = new Texture2D(FogTextureResolution, FogTextureResolution, TextureFormat.R8, false, true)
                {
                    name = "ColonyFogMask",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                fogPixels = new byte[FogTextureResolution * FogTextureResolution];
            }

            Shader.SetGlobalTexture(FogTexId, fogTexture);
            Shader.SetGlobalVector(FogBoundsId, new Vector4(
                generated.TerrainOrigin.x, generated.TerrainOrigin.z,
                1f / generated.MapSize, 1f / generated.MapSize));
            Shader.SetGlobalColor(FogColorId, new Color(Settings.fogColor.r, Settings.fogColor.g, Settings.fogColor.b, 1f));
            Shader.SetGlobalVector(FogParamsId, new Vector4(
                Settings.fogDensityPower, 0f, Settings.visibilityRadius, Settings.fogFadeDistance));
        }

        private void UpdateFogTexturePixels()
        {
            if (fogTexture == null || generated == null) return;

            int res = FogTextureResolution;
            float visR = Mathf.Max(50f, Settings.visibilityRadius);
            float fadeD = Mathf.Clamp(Settings.fogFadeDistance, 10f, visR);
            float clearR = visR - fadeD;
            float clearRSq = clearR * clearR;
            float visRSq = visR * visR;
            float invFade = 1f / Mathf.Max(1f, fadeD);

            int emitterCount = visibilityEmitters.Count;
            float originX = generated.TerrainOrigin.x;
            float originZ = generated.TerrainOrigin.z;
            float step = generated.MapSize / (res - 1);

            for (int iz = 0; iz < res; iz++)
            {
                float wz = originZ + iz * step;
                int row = iz * res;
                for (int ix = 0; ix < res; ix++)
                {
                    float wx = originX + ix * step;
                    float minSq = float.MaxValue;
                    for (int e = 0; e < emitterCount; e++)
                    {
                        float dx = wx - visibilityEmitters[e].x;
                        float dz = wz - visibilityEmitters[e].y;
                        float dSq = dx * dx + dz * dz;
                        if (dSq < minSq) minSq = dSq;
                    }

                    byte val;
                    if (minSq <= clearRSq)
                        val = 0;
                    else if (minSq >= visRSq)
                        val = 255;
                    else
                    {
                        float dist = Mathf.Sqrt(minSq);
                        float t = Mathf.Clamp01((dist - clearR) * invFade);
                        t = t * t * (3f - 2f * t);
                        val = (byte)Mathf.RoundToInt(t * 255f);
                    }
                    fogPixels[row + ix] = val;
                }
            }

            fogTexture.SetPixelData(fogPixels, 0);
            fogTexture.Apply(false, false);

            Shader.SetGlobalColor(FogColorId, new Color(Settings.fogColor.r, Settings.fogColor.g, Settings.fogColor.b, 1f));
            Shader.SetGlobalVector(FogParamsId, new Vector4(
                Settings.fogDensityPower, 0f, Settings.visibilityRadius, Settings.fogFadeDistance));
        }

        private void SpawnPondsAndRocks()
        {
            if (river != null)
            {
                var channel = new GameObject("Argyrea river") { layer = 2 };
                channel.transform.SetParent(propRoot, false);
                channel.transform.position = new Vector3(river.Center.x, 0f, river.Center.y);
                channel.AddComponent<MeshFilter>().sharedMesh = river.WaterMesh();
                MeshRenderer water = channel.AddComponent<MeshRenderer>();
                water.sharedMaterial = waterMaterial;
                water.shadowCastingMode = ShadowCastingMode.Off;
                propBlock.Clear();
                propBlock.SetColor(BaseColorId, new Color(0.30f, 0.78f, 0.76f, 0.9f));
                water.SetPropertyBlock(propBlock);
                pondObjects.Add((channel, river.Center, ColonyRiver.BoundsRadius));
            }

            for (int i = 0; i < generated.Ponds.Count; i++)
            {
                PondPlacement p = generated.Ponds[i];
                GameObject pondObj = new GameObject($"Pond_{i}");
                pondObj.transform.SetParent(propRoot, false);
                pondObj.transform.position = new Vector3(p.CenterX, p.WaterY, p.CenterZ);
                pondObj.layer = 2;

                MeshFilter mf = pondObj.AddComponent<MeshFilter>();
                mf.sharedMesh = BuildPondDiscMesh(p.RadiusX, p.RadiusZ, i);
                MeshRenderer mr = pondObj.AddComponent<MeshRenderer>();
                mr.sharedMaterial = waterMaterial;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;

                pondObjects.Add((pondObj, new Vector2(p.CenterX, p.CenterZ), Mathf.Max(p.RadiusX, p.RadiusZ)));
            }

            rockSpatialBuckets.Clear();
            for (int i = 0; i < generated.Rocks.Count; i++)
            {
                RockPlacement r = generated.Rocks[i];
                GameObject rockObj = new GameObject($"Rock_{i}");
                rockObj.transform.SetParent(propRoot, false);
                rockObj.transform.SetPositionAndRotation(r.Position, r.Rotation);
                rockObj.transform.localScale = r.Scale;
                rockObj.layer = 2;

                MeshFilter mf = rockObj.AddComponent<MeshFilter>();
                mf.sharedMesh = rockMeshes[r.MeshVariant % rockMeshes.Length];
                MeshRenderer mr = rockObj.AddComponent<MeshRenderer>();
                mr.sharedMaterial = rockMaterial;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                propBlock.Clear();
                propBlock.SetColor(BaseColorId, r.Tint);
                mr.SetPropertyBlock(propBlock);

                rockObjects.Add((rockObj, new Vector2(r.Position.x, r.Position.z), r.Radius));

                int bx = Mathf.FloorToInt(r.Position.x / RockBucketSize);
                int bz = Mathf.FloorToInt(r.Position.z / RockBucketSize);
                long bKey = PackKey(bx, bz);
                if (!rockSpatialBuckets.TryGetValue(bKey, out List<int> bucket))
                {
                    bucket = new List<int>(4);
                    rockSpatialBuckets.Add(bKey, bucket);
                }
                bucket.Add(i);
            }
        }

        private void CullPropsByVisibility()
        {
            float cullR = Settings.visibilityRadius + 30f;
            int activeRocks = 0;

            for (int i = 0; i < rockObjects.Count; i++)
            {
                var item = rockObjects[i];
                bool visible = IsWithinRadiusOfEmitters(item.pos.x, item.pos.y, cullR + item.radius);
                if (item.obj.activeSelf != visible)
                    item.obj.SetActive(visible);
                if (visible) activeRocks++;
            }
            ActiveRockCount = activeRocks;

            for (int i = 0; i < pondObjects.Count; i++)
            {
                var item = pondObjects[i];
                bool visible = IsWithinRadiusOfEmitters(item.pos.x, item.pos.y, cullR + item.radius);
                if (item.obj.activeSelf != visible)
                    item.obj.SetActive(visible);
            }
        }

        private bool IsWithinRadiusOfEmitters(float x, float z, float radius)
        {
            float rSq = radius * radius;
            for (int i = 0; i < visibilityEmitters.Count; i++)
            {
                float dx = x - visibilityEmitters[i].x;
                float dz = z - visibilityEmitters[i].y;
                if (dx * dx + dz * dz <= rSq)
                    return true;
            }
            return false;
        }

        private void CreateMaterials()
        {
            Shader terrainShader = LoadShader("Colony/Shaders/ColonyTerrainAridFog", "Colony/TerrainAridFog");
            Shader propShader = LoadShader("Colony/Shaders/ColonyPropAridFog", "Colony/PropAridFog");
            Shader waterShader = LoadShader("Colony/Shaders/ColonyWaterAridFog", "Colony/WaterAridFog");

            if (terrainShader != null)
            {
                terrainMaterial = new Material(terrainShader) { name = "ColonyTerrainRuntimeMat" };
                terrainMaterial.SetColor(BaseColorId, Color.white);
            }
            if (propShader != null)
            {
                rockMaterial = new Material(propShader) { name = "ColonyRockRuntimeMat", enableInstancing = true };
                rockMaterial.SetColor(BaseColorId, Color.white);
                rockMaterial.SetFloat(GrainStrengthId, 0.16f);
                rockMaterial.SetFloat(UseRockTriplanarId, 1f);
                rockMaterial.SetFloat(EmissiveBoostId, 0f);

                propFogMaterial = new Material(propShader) { name = "ColonyPropRuntimeMat", enableInstancing = true };
                propFogMaterial.SetColor(BaseColorId, Color.white);
                propFogMaterial.SetFloat(GrainStrengthId, 0.04f);
                propFogMaterial.SetFloat(UseRockTriplanarId, 0f);
                propFogMaterial.SetFloat(EmissiveBoostId, 0f);

                highlightFogMaterial = new Material(propShader) { name = "ColonyHighlightRuntimeMat", enableInstancing = true };
                highlightFogMaterial.SetColor(BaseColorId, Color.white);
                highlightFogMaterial.SetFloat(GrainStrengthId, 0f);
                highlightFogMaterial.SetFloat(UseRockTriplanarId, 0f);
                highlightFogMaterial.SetFloat(EmissiveBoostId, 0.65f);
            }
            if (waterShader != null)
            {
                waterMaterial = new Material(waterShader) { name = "ColonyWaterRuntimeMat" };
                waterMaterial.SetColor(BaseColorId, Settings.waterColor);
            }
        }

        private static Shader LoadShader(string resourcePath, string shaderName)
        {
            Shader s = Resources.Load<Shader>(resourcePath);
            if (s != null) return s;
            s = Shader.Find(shaderName);
            if (s != null) return s;
            return Shader.Find("Universal Render Pipeline/Lit");
        }

        private void BuildRockMeshVariants()
        {
            rockMeshes = new Mesh[6];
            for (int v = 0; v < rockMeshes.Length; v++)
                rockMeshes[v] = CreateProceduralRockMesh(v);
        }

        private static Mesh CreateProceduralRockMesh(int variant)
        {
            float phi = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var verts = new List<Vector3>
            {
                new Vector3(-1,  phi, 0).normalized, new Vector3( 1,  phi, 0).normalized,
                new Vector3(-1, -phi, 0).normalized, new Vector3( 1, -phi, 0).normalized,
                new Vector3(0, -1,  phi).normalized, new Vector3(0,  1,  phi).normalized,
                new Vector3(0, -1, -phi).normalized, new Vector3(0,  1, -phi).normalized,
                new Vector3( phi, 0, -1).normalized, new Vector3( phi, 0,  1).normalized,
                new Vector3(-phi, 0, -1).normalized, new Vector3(-phi, 0,  1).normalized
            };

            var tris = new List<int>
            {
                0,11,5,  0,5,1,   0,1,7,   0,7,10,  0,10,11,
                1,5,9,   5,11,4,  11,10,2, 10,7,6,  7,1,8,
                3,9,4,   3,4,2,   3,2,6,   3,6,8,   3,8,9,
                4,9,5,   2,4,11,  6,2,10,  8,6,7,   9,8,1
            };

            var midCache = new Dictionary<long, int>();
            var newTris = new List<int>(tris.Count * 4);
            for (int i = 0; i < tris.Count; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                int ab = MidPoint(verts, midCache, a, b);
                int bc = MidPoint(verts, midCache, b, c);
                int ca = MidPoint(verts, midCache, c, a);
                newTris.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }

            float seedA = 1.7f + variant * 2.31f;
            float seedB = 3.1f + variant * 1.67f;
            float seedC = 5.3f + variant * 2.93f;
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 p = verts[i];
                float d1 = Mathf.Sin(p.x * 2.7f + seedA) * Mathf.Cos(p.z * 2.4f + seedB);
                float d2 = Mathf.Sin((p.y * 3.5f + p.x * 2.1f) + seedC);
                float ridge = 1f - Mathf.Abs(d1);
                float r = 0.72f + ridge * 0.28f + d2 * 0.14f;
                if (p.y < -0.25f) r *= 0.85f;
                if (variant >= 3 && p.y > 0.2f)
                {
                    p.x *= 0.78f;
                    p.z *= 0.78f;
                    p.y *= 1.18f;
                }
                verts[i] = p * r;
            }

            var flatVerts = new Vector3[newTris.Count];
            var flatTris = new int[newTris.Count];
            for (int i = 0; i < newTris.Count; i++)
            {
                flatVerts[i] = verts[newTris[i]];
                flatTris[i] = i;
            }

            var mesh = new Mesh { name = $"ProceduralRock_{variant}" };
            mesh.vertices = flatVerts;
            mesh.triangles = flatTris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int MidPoint(List<Vector3> verts, Dictionary<long, int> cache, int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (cache.TryGetValue(key, out int idx)) return idx;
            idx = verts.Count;
            verts.Add((verts[a] + verts[b]).normalized);
            cache.Add(key, idx);
            return idx;
        }

        private static Mesh BuildPondDiscMesh(float rx, float rz, int seed)
        {
            const int segs = 28;
            var verts = new Vector3[segs + 1];
            var tris = new int[segs * 3];
            verts[0] = Vector3.zero;
            for (int i = 0; i < segs; i++)
            {
                float a = i * (Mathf.PI * 2f / segs);
                float wobble = 0.94f + 0.09f * Mathf.Sin(a * 3f + seed * 1.9f) + 0.05f * Mathf.Cos(a * 5f - seed);
                verts[i + 1] = new Vector3(Mathf.Cos(a) * rx * wobble, 0f, Mathf.Sin(a) * rz * wobble);
                tris[i * 3] = 0;
                tris[i * 3 + 1] = ((i + 1) % segs) + 1;
                tris[i * 3 + 2] = i + 1;
            }

            var mesh = new Mesh { name = $"PondMesh_{seed}" };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void ClearProps()
        {
            for (int i = 0; i < rockObjects.Count; i++)
                if (rockObjects[i].obj != null) Object.Destroy(rockObjects[i].obj);
            rockObjects.Clear();
            rockSpatialBuckets.Clear();

            for (int i = 0; i < pondObjects.Count; i++)
                if (pondObjects[i].obj != null)
                {
                    MeshFilter mf = pondObjects[i].obj.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null) Object.Destroy(mf.sharedMesh);
                    Object.Destroy(pondObjects[i].obj);
                }
            pondObjects.Clear();
            ActiveRockCount = 0;
        }

        private static long PackKey(int x, int z) => ((long)z << 32) | (uint)x;
        private static void UnpackKey(long key, out int x, out int z)
        {
            x = (int)(key & 0xFFFFFFFFL);
            z = (int)(key >> 32);
        }

        public void Dispose()
        {
            ClearProps();
            SetFogEnabled(false);

            if (terrain != null)
            {
                terrain.terrainData = originalTerrainData;
                if (terrainCollider != null)
                    terrainCollider.terrainData = originalTerrainData;
                terrain.transform.position = originalTerrainPosition;
                terrain.materialTemplate = originalTerrainMaterial;
            }

            if (runtimeTerrainData != null) Object.Destroy(runtimeTerrainData);
            if (surfaceTexture != null) Object.Destroy(surfaceTexture);
            if (biomeTexture != null) Object.Destroy(biomeTexture);
            if (fogTexture != null) Object.Destroy(fogTexture);
            if (terrainMaterial != null) Object.Destroy(terrainMaterial);
            if (rockMaterial != null) Object.Destroy(rockMaterial);
            if (waterMaterial != null) Object.Destroy(waterMaterial);
            if (propFogMaterial != null) Object.Destroy(propFogMaterial);
            if (highlightFogMaterial != null) Object.Destroy(highlightFogMaterial);

            if (rockMeshes != null)
            {
                for (int i = 0; i < rockMeshes.Length; i++)
                    if (rockMeshes[i] != null) Object.Destroy(rockMeshes[i]);
                rockMeshes = null;
            }

            if (propRoot != null) Object.Destroy(propRoot.gameObject);
        }
    }
}
