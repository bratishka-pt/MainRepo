using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ColonyPrototype
{
    internal sealed partial class ColonyMapView : IDisposable
    {
        internal const int LandingId = -2;
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly Vector2Int[] Sectors =
        {
            new Vector2Int(50, 63), new Vector2Int(60, 53), new Vector2Int(40, 53)
        };
        private static readonly Vector2Int Landing = new Vector2Int(ColonyLogistics.LandingX, ColonyLogistics.LandingZ);
        private static readonly Color RaidColor = new Color(0.9f, 0.26f, 0.23f);
        private static readonly Color RaidWarningColor = new Color(0.98f, 0.73f, 0.23f);
        private static readonly Color GarrisonColor = new Color(0.87f, 0.73f, 0.32f);
        private static readonly Color SurfacePadColor = new Color(0.35f, 0.79f, 0.85f);
        private static readonly Color TrailColor = new Color(0.53f, 0.35f, 0.21f);
        private static readonly Vector3 PersonSize = new Vector3(0.27f, 0.58f, 0.27f);

        private readonly GridManager grid;
        private readonly Terrain terrain;
        private readonly TerrainCollider ground;
        private readonly ColonyTerrainSystem terrainSystem;
        private readonly Material material;
        private readonly Transform root;
        private readonly Vector3 cellOrigin;
        private readonly float cellSize;
        private readonly Renderer[] markers = new Renderer[Sectors.Length];
        private readonly MaterialPropertyBlock color = new MaterialPropertyBlock();
        private readonly Dictionary<Vector2, BuildingView> buildings = new Dictionary<Vector2, BuildingView>();
        private readonly Dictionary<int, BuildingView> buildingsById = new Dictionary<int, BuildingView>();
        private readonly HashSet<Vector2> visibleBuildings = new HashSet<Vector2>();
        private readonly List<Vector2> removedBuildings = new List<Vector2>();
        private readonly HashSet<Vector2Int> buildingCells = new HashSet<Vector2Int>();
        private readonly Dictionary<Vector2Int, Renderer> trails = new Dictionary<Vector2Int, Renderer>();
        private readonly Dictionary<Vector2Int, Renderer> raidTiles = new Dictionary<Vector2Int, Renderer>();
        private readonly Dictionary<int, PersonView> people = new Dictionary<int, PersonView>();
        private readonly Dictionary<int, FighterView> fighters = new Dictionary<int, FighterView>();
        private readonly HashSet<Vector2Int> occupied = new HashSet<Vector2Int>();
        private readonly HashSet<int> visiblePeople = new HashSet<int>();
        private readonly List<Vector2Int> removed = new List<Vector2Int>();
        private readonly List<int> removedPeople = new List<int>();
        private readonly List<Vector2> fogBuildingPositions = new List<Vector2>();
        private List<SavedVector2> extraExploredCenters;
        private readonly Renderer landingTile;
        private readonly Renderer landingPlinth;
        private readonly Renderer preview;
        private readonly Renderer previewPad;
        private readonly Renderer previewDoor;
        private readonly Renderer previewApproach;
        private readonly Renderer terraformPreview;
        private readonly Material dustMaterial;
        private readonly DustPatch dustPreview;
        private readonly List<DustPatch> dustPatches = new List<DustPatch>();
        private int groundRevision;
        private readonly Renderer personMarker;
        private bool raidAreaClosed;
        private int lastFogBuildingHash = -1;

        // Each patch conforms to the terrain. Only the simulation phase changes between releases.
        private sealed class DustPatch
        {
            private const int Side = 19;
            private const int Count = Side * Side;
            private static readonly int Phase = Shader.PropertyToID("_Phase");
            private readonly Mesh mesh;
            private readonly MeshRenderer renderer;
            private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
            private readonly Vector3[] vertices;
            private Vector3 lastArea;
            private int revision = -1;

            internal DustPatch(Transform parent, Material material, int layers)
            {
                var obj = new GameObject(layers == 1 ? "Silver crust warning" : "Airborne silver dust");
                obj.transform.SetParent(parent, false);
                renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = false;
                mesh = new Mesh { name = obj.name };
                mesh.MarkDynamic();
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                vertices = new Vector3[layers * Count];
                var uv = new List<Vector3>(vertices.Length);
                var triangles = new List<int>(layers * (Side - 1) * (Side - 1) * 6);
                for (int layer = 0; layer < layers; layer++)
                {
                    for (int z = 0; z < Side; z++)
                    {
                        for (int x = 0; x < Side; x++)
                        {
                            uv.Add(new Vector3(Offset(x), Offset(z), layer / (float)Mathf.Max(1, layers - 1)));
                            if (x == 0 || z == 0) continue;
                            int i = layer * Count + z * Side + x;
                            triangles.Add(i - Side - 1);
                            triangles.Add(i - 1);
                            triangles.Add(i);
                            triangles.Add(i);
                            triangles.Add(i - Side);
                            triangles.Add(i - Side - 1);
                        }
                    }
                }
                mesh.vertices = vertices;
                mesh.SetUVs(0, uv);
                mesh.SetTriangles(triangles, 0);
            }

            private static float Offset(int i) => i * 2f / (Side - 1) - 1f;

            internal void Show(ColonyMapView map, float cx, float cz, float radius, float phase)
            {
                var area = new Vector3(cx, cz, radius);
                if (revision != map.groundRevision || lastArea != area)
                {
                    lastArea = area;
                    revision = map.groundRevision;
                    for (int z = 0; z < Side; z++)
                    {
                        for (int x = 0; x < Side; x++)
                        {
                            Vector3 pos = map.cellOrigin + new Vector3(cx + Offset(x) * radius, 0f, cz + Offset(z) * radius) * map.cellSize;
                            pos.y = map.SurfaceHeight(pos) + 0.13f;
                            vertices[z * Side + x] = map.root.InverseTransformPoint(pos);
                        }
                    }
                    for (int start = Count; start < vertices.Length; start += Count)
                        Array.Copy(vertices, 0, vertices, start, Count);
                    mesh.vertices = vertices;
                    mesh.RecalculateBounds();
                    Bounds bounds = mesh.bounds;
                    bounds.Expand(new Vector3(0f, 6f, 0f));
                    mesh.bounds = bounds;
                }
                properties.SetFloat(Phase, phase);
                renderer.SetPropertyBlock(properties);
                renderer.enabled = true;
            }

            internal void Hide() => renderer.enabled = false;
            internal void Release() => Object.Destroy(mesh);
        }

        private sealed class BuildingView
        {
            public int Id;
            public GameObject Root;
            public Renderer Foundation;
            public Renderer TankGauge;
            public int TankLevel = -1;
            public Renderer Entrance;
            public Renderer Main;
            public readonly List<Bounds> Parts = new List<Bounds>();
            public Bounds Bounds;
            public Vector3 Ground;
            public int Stage = -1;
            public BuildingKind Kind;
            public ColonyFootprint Lot;
            public int VisibleWorkers;
        }

        private sealed class PersonView
        {
            public readonly Renderer Body;
            public readonly Renderer Cargo;
            public bool WaterLoad;
            public Transform packAnimal;
            public Vector3 Target;
            public ServiceStatus Service;

            public PersonView(Renderer body, Renderer cargo, Vector3 target, ServiceStatus service)
            {
                Body = body;
                Cargo = cargo;
                Target = target;
                Service = service;
            }
        }

        private sealed class FighterView
        {
            public Transform Model;
            public Renderer Body;
            public Renderer Tracer;
            public Vector3 Target;
            public Quaternion Facing;
            public int LastShot;
            public float TracerTime;
        }

        internal ColonyMapView(GridManager grid, Terrain terrain, Material buildingMaterial, Transform parent,
            ColonyTerrainSystem terrainSystem = null)
        {
            this.grid = grid;
            this.terrain = terrain;
            this.terrainSystem = terrainSystem;
            ground = terrain.GetComponent<TerrainCollider>();
            material = terrainSystem != null && terrainSystem.PropFogMaterial != null
                ? terrainSystem.PropFogMaterial : buildingMaterial;
            cellOrigin = grid.CellToWorld(Vector2Int.zero);
            cellSize = grid.CellToWorld(Vector2Int.right).x - cellOrigin.x;
            root = new GameObject("Colony map").transform;
            root.SetParent(parent, false);
            Shader silver = Resources.Load<Shader>("Colony/Shaders/ColonySilverDust");
            if (silver != null)
            {
                dustMaterial = new Material(silver);
                dustPreview = new DustPatch(root, dustMaterial, 1);
            }
            else
                Debug.LogError("Не найден шейдер серебряной пыли ColonySilverDust.");
            Material highlightMat = terrainSystem != null && terrainSystem.HighlightFogMaterial != null
                ? terrainSystem.HighlightFogMaterial : material;
            preview = Box("Placement preview", root);
            preview.sharedMaterial = highlightMat;
            previewPad = Box("Placement pad highlight", root);
            previewPad.sharedMaterial = highlightMat;
            previewPad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            previewPad.gameObject.SetActive(false);
            previewDoor = Box("Entrance preview", root);
            previewApproach = Box("Door clearance preview", root);
            previewDoor.sharedMaterial = previewApproach.sharedMaterial = highlightMat;
            previewApproach.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            terraformPreview = Box("Terraform preview", root);
            terraformPreview.sharedMaterial = highlightMat;
            terraformPreview.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            terraformPreview.gameObject.SetActive(false);
            personMarker = Box("Selected resident", root);
            personMarker.transform.localScale = new Vector3(0.19f, 0.13f, 0.19f);
            Tint(personMarker, new Color(0.65f, 0.98f, 1f));

            landingPlinth = Box("Landing foundation", root);
            Tint(landingPlinth, new Color(0.36f, 0.34f, 0.33f));
            landingPlinth.gameObject.SetActive(false);

            landingTile = Box("Landing tile and warehouse", root);
            Tint(landingTile, new Color(0.22f, 0.48f, 0.82f));
            landingTile.gameObject.SetActive(false);

            for (int i = 0; i < Sectors.Length; i++)
            {
                markers[i] = Box($"Sector {i + 1}", root);
                markers[i].transform.localScale = new Vector3(2.7f, 0.13f, 2.7f);
            }

            RefreshTerrainAnchors();
            Reset();
        }

        internal void RefreshTerrainAnchors()
        {
            groundRevision++;
            Vector3 landingPos = Ground(Landing);
            PlaceBox(landingPlinth, landingPos - Vector3.up * 0.55f, new Vector3(cellSize * 1.06f, 0.56f, cellSize * 1.06f));
            PlaceBox(landingTile, landingPos, new Vector3(cellSize, 0.13f, cellSize));

            for (int i = 0; i < Sectors.Length; i++)
                markers[i].transform.position = Ground(Sectors[i]) + Vector3.up * 0.08f;

            foreach (KeyValuePair<Vector2Int, Renderer> entry in trails)
                PlaceBox(entry.Value, Ground(entry.Key), new Vector3(cellSize, 0.028f, cellSize));

            foreach (KeyValuePair<Vector2Int, Renderer> entry in raidTiles)
                PlaceBox(entry.Value, Ground(entry.Key) + Vector3.up * 0.04f, new Vector3(cellSize * 0.86f, 0.055f, cellSize * 0.86f));

            lastFogBuildingHash = -1;
        }

        internal bool TryPickWorldPoint(Ray ray, out Vector3 worldPoint)
        {
            worldPoint = default;
            if (!ground.Raycast(ray, out RaycastHit hit, 2500f))
                return false;
            if (terrainSystem != null && !terrainSystem.IsVisible(hit.point.x, hit.point.z))
                return false;
            worldPoint = hit.point;
            return true;
        }

        internal bool TryPickPosition(Ray ray, BuildingKind kind, bool snapToGrid, int turns, out ColonyFootprint footprint)
        {
            footprint = default;
            if (!TryPickWorldPoint(ray, out Vector3 hitPoint))
                return false;

            Vector2Int cell = grid.WorldToCell(hitPoint);
            if (grid.GetCellType(cell) == CellType.OutOfBounds)
                return false;

            footprint = ColonyFootprint.At(ColonyDevelopment.GetBuilding(kind),
                (hitPoint.x - cellOrigin.x) / cellSize, (hitPoint.z - cellOrigin.z) / cellSize, snapToGrid, turns);
            return true;
        }

        internal Vector3 WorldPosition(float x, float z) => Ground(x, z);
        internal Vector2Int CellAt(Vector3 hit) => grid.WorldToCell(hit);

        internal void Pick(Ray ray, out int id, out int buildingId, bool buildingsOnly = false)
        {
            buildingId = -1;
            id = 0;
            float distance = ground.Raycast(ray, out RaycastHit terrainHit, 2500f) ? terrainHit.distance : 2500f;
            if (terrainSystem != null && terrainHit.collider != null && !terrainSystem.IsVisible(terrainHit.point.x, terrainHit.point.z))
                return;
            if (landingTile.gameObject.activeSelf && HitBefore(ray, landingTile.bounds, ref distance))
                buildingId = LandingId;
            foreach (BuildingView building in buildings.Values)
            {
                if (!building.Bounds.IntersectRay(ray))
                    continue;
                foreach (Bounds part in building.Parts)
                    if (HitBefore(ray, part, ref distance))
                        buildingId = building.Id;
            }

            if (buildingsOnly) return;
            foreach (KeyValuePair<int, PersonView> entry in people)
            {
                Bounds hitArea = entry.Value.Body.bounds;
                hitArea.Expand(0.12f);
                if (HitBefore(ray, hitArea, ref distance))
                    id = entry.Key;
            }
            foreach (KeyValuePair<int, FighterView> entry in fighters)
            {
                if (entry.Key <= 0)
                    continue;
                Bounds hitArea = entry.Value.Body.bounds;
                hitArea.Expand(0.22f);
                if (HitBefore(ray, hitArea, ref distance))
                    id = entry.Key;
            }

            if (id > 0)
                buildingId = -1;
        }

        private const float GroundClearance = 1.6f;
        private const float RoofClearance = 0.25f;

        internal Vector3 ResolveCameraMovement(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            if (delta.sqrMagnitude < 0.0000001f)
            {
                from.y = Mathf.Max(from.y, CameraFloor(from));
                return from;
            }
            int steps = Mathf.Max(1, Mathf.CeilToInt(delta.magnitude / 0.5f));
            Vector3 step = delta / steps;
            float floor = CameraFloor(from);
            from.y = Mathf.Max(from.y, floor);
            for (int i = 0; i < steps; i++)
            {
                Vector3 candidate = from + new Vector3(step.x, 0f, step.z);
                float nextFloor = CameraFloor(candidate);
                from.x = candidate.x;
                from.z = candidate.z;
                floor = nextFloor;
                float dy = step.y;
                if (dy < 0f && from.y > floor)
                    dy = Mathf.Max(dy, -(from.y - floor) * 0.5f);
                from.y = Mathf.Max(floor, from.y + dy);
            }
            return from;
        }

        private float CameraFloor(Vector3 point)
        {
            float height = SurfaceHeight(point) + GroundClearance;
            terrainSystem?.IncludeRockCameraFloor(point, RoofClearance, ref height);
            if (landingTile.gameObject.activeSelf)
                IncludeRoof(landingTile.bounds, point, ref height);
            foreach (BuildingView view in buildings.Values)
            {
                Vector3 min = view.Bounds.min;
                Vector3 max = view.Bounds.max;
                if (point.x < min.x - RoofClearance || point.x > max.x + RoofClearance ||
                    point.z < min.z - RoofClearance || point.z > max.z + RoofClearance)
                    continue;
                foreach (Bounds part in view.Parts)
                    IncludeRoof(part, point, ref height);
            }
            return height;
        }

        private static void IncludeRoof(Bounds bounds, Vector3 point, ref float height)
        {
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            if (point.x >= min.x - RoofClearance && point.x <= max.x + RoofClearance &&
                point.z >= min.z - RoofClearance && point.z <= max.z + RoofClearance)
                height = Mathf.Max(height, max.y + RoofClearance);
        }

        private static bool HitBefore(Ray ray, Bounds bounds, ref float nearest)
        {
            if (!bounds.IntersectRay(ray, out float distance) || distance >= nearest)
                return false;
            nearest = distance;
            return true;
        }

        internal void ShowPersonSelection(int id)
        {
            Renderer selected = null;
            if (id > 0 && people.TryGetValue(id, out PersonView person))
                selected = person.Body;
            else if (id > 0 && fighters.TryGetValue(id, out FighterView fighter))
                selected = fighter.Body;

            personMarker.gameObject.SetActive(selected != null);
            if (selected != null)
            {
                Bounds bounds = selected.bounds;
                personMarker.transform.position = bounds.center + Vector3.up * (bounds.extents.y + 0.33f);
            }
        }

        internal void SetExtraExploredCenters(List<SavedVector2> centers)
        {
            extraExploredCenters = centers;
            lastFogBuildingHash = -1;
        }

        internal void ShowPreview(ColonyFootprint footprint, BuildingKind kind, bool canPlace, bool surfaceFoundation)
        {
            HideTerraformPreview();
            Vector3 groundPos = FootprintGround(footprint);
            Vector3 shape = MainShape(kind, footprint);

            preview.gameObject.SetActive(true);
            PlaceBox(preview, groundPos + Vector3.up * 0.05f, shape);
            Tint(preview, canPlace ? Color.Lerp(BuildingColor(kind), Color.white, 0.28f) : new Color(1f, 0.25f, 0.20f));

            // High-contrast bright base ring so placement spot is unmistakable on every biome texture!
            previewPad.gameObject.SetActive(true);
            PlaceBox(previewPad, groundPos + Vector3.up * 0.015f, new Vector3(footprint.Width * cellSize, 0.06f, footprint.Depth * cellSize));
            Color padTint = surfaceFoundation ? SurfacePadColor : new Color(0.16f, 0.98f, 0.62f);
            Tint(previewPad, canPlace ? padTint : new Color(1f, 0.20f, 0.16f));

            Color entryColor = canPlace ? new Color(1f, 0.82f, 0.21f) : new Color(1f, 0.40f, 0.18f);
            previewDoor.gameObject.SetActive(true);
            previewApproach.gameObject.SetActive(true);
            PlaceEntry(previewDoor, footprint, groundPos.y + 0.06f, PersonSize.y * 1.24f);
            Vector3 approach = Ground(new Vector2Int(footprint.EntranceX, footprint.EntranceZ));
            PlaceBox(previewApproach, approach + Vector3.up * 0.07f, new Vector3(cellSize * 0.92f, 0.06f, cellSize * 0.92f));
            Tint(previewDoor, entryColor);
            Tint(previewApproach, entryColor);
        }

        internal void HidePreview()
        {
            dustPreview?.Hide();
            preview.gameObject.SetActive(false);
            previewPad.gameObject.SetActive(false);
            previewDoor.gameObject.SetActive(false);
            previewApproach.gameObject.SetActive(false);
        }

        internal void ShowTerraformPreview(Vector3 worldCenter, float brushSize, bool raise, bool valid)
        {
            HidePreview();
            terraformPreview.gameObject.SetActive(true);
            float y = SurfaceHeight(worldCenter) + 0.06f;
            PlaceBox(terraformPreview, new Vector3(worldCenter.x, y, worldCenter.z), new Vector3(brushSize, 0.14f, brushSize));
            Color tint = !valid ? new Color(1f, 0.20f, 0.16f) : raise ? new Color(0.18f, 0.96f, 0.64f) : new Color(1f, 0.72f, 0.18f);
            Tint(terraformPreview, tint);
        }

        internal void HideTerraformPreview()
        {
            dustPreview?.Hide();
            terraformPreview.gameObject.SetActive(false);
        }

        internal void ShowSoilPreview(SoilSurvey survey)
        {
            if (survey.Hazard)
                dustPreview?.Show(this, survey.CenterX, survey.CenterZ, survey.Radius, -1f);
        }

        private void RenderDust(ColonySoilState soil)
        {
            if (dustMaterial == null) return;
            for (int i = 0; i < soil.clouds.Count; i++)
            {
                if (i == dustPatches.Count)
                    dustPatches.Add(new DustPatch(root, dustMaterial, 5));
                SilverDust cloud = soil.clouds[i];
                dustPatches[i].Show(this, cloud.x, cloud.z, cloud.radius, 1f - cloud.secondsLeft / SilverDust.Lifetime);
            }
            for (int i = soil.clouds.Count; i < dustPatches.Count; i++)
                dustPatches[i].Hide();
        }

        internal void Render(ColonyState state)
        {
            RenderDust(state.soil);
            if (!landingTile.gameObject.activeSelf)
            {
                grid.SetCellType(Landing, CellType.Building);
                landingPlinth.gameObject.SetActive(true);
                landingTile.gameObject.SetActive(true);
            }

            occupied.Clear();
            visibleBuildings.Clear();
            buildingsById.Clear();
            fogBuildingPositions.Clear();
            int fogHash = 17;
            for (int i = 0; i < state.buildings.Count; i++)
            {
                ColonyBuilding building = state.buildings[i];
                ColonyFootprint footprint = building.Footprint;
                var position = new Vector2(footprint.X, footprint.Z);
                visibleBuildings.Add(position);
                if (!buildings.TryGetValue(position, out BuildingView view) || view.Id != building.id)
                {
                    if (view != null)
                        Object.Destroy(view.Root);
                    view = CreateBuilding(building.kind, footprint, building.surfaceFoundation);
                    buildings[position] = view;
                }

                CellType type = building.kind == BuildingKind.Road && building.IsComplete ? CellType.Road : CellType.Building;
                MarkBuildingCells(footprint, type);
                view.Id = building.id;
                view.VisibleWorkers = 0;
                buildingsById[view.Id] = view;
                RenderBuilding(view, building);
                if (view.TankGauge != null && view.TankLevel != building.waterStock)
                {
                    view.TankLevel = building.waterStock;
                    float ratio = building.waterStock / (float)ColonyDevelopment.WaterCapacity;
                    view.TankGauge.transform.localScale = new Vector3(0.52f, 0.05f + 0.38f * ratio, 0.52f);
                    Tint(view.TankGauge, building.waterStock > 0
                        ? new Color(0.13f, 0.77f, 0.94f) : new Color(0.95f, 0.34f, 0.13f));
                }

                float wx = cellOrigin.x + footprint.X * cellSize;
                float wz = cellOrigin.z + footprint.Z * cellSize;
                fogBuildingPositions.Add(new Vector2(wx, wz));
                unchecked { fogHash = fogHash * 31 + building.id * 13 + Mathf.RoundToInt(wx * 4f) + Mathf.RoundToInt(wz * 4f); }
            }

            if (terrainSystem != null && fogHash != lastFogBuildingHash)
            {
                lastFogBuildingHash = fogHash;
                terrainSystem.UpdateVisibility(fogBuildingPositions, extraExploredCenters);
            }

            removedBuildings.Clear();
            foreach (Vector2 position in buildings.Keys)
            {
                if (!visibleBuildings.Contains(position))
                    removedBuildings.Add(position);
            }

            foreach (Vector2 position in removedBuildings)
            {
                Object.Destroy(buildings[position].Root);
                buildings.Remove(position);
            }
            foreach (Vector2Int cell in buildingCells)
            {
                if (!occupied.Contains(cell))
                    grid.SetCellType(cell, CellType.Empty);
            }
            buildingCells.Clear();
            buildingCells.UnionWith(occupied);

            RenderTrails(state.logistics.trails);
            RenderRaidArea(state.raidArea);
            RenderPeople(state.logistics.people, state.paused || state.ended, state.frontier.packBonus > 0);
            RenderBattle(state.battle);
            RenderFront(state);
            RenderNetwork(state);
            UpdateWildlife(state);
        }

        private void MarkBuildingCells(ColonyFootprint footprint, CellType type)
        {
            for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
            {
                for (int x = footprint.MinX; x <= footprint.MaxX; x++)
                {
                    var cell = new Vector2Int(x, z);
                    if (occupied.Add(cell) || type == CellType.Building)
                        grid.SetCellType(cell, type);
                }
            }
        }

        private void RenderRaidArea(ColonyRaidArea area)
        {
            bool recolor = raidAreaClosed != area.IsClosed;
            raidAreaClosed = area.IsClosed;
            occupied.Clear();
            foreach (ColonyTrail tile in area.tiles)
            {
                var cell = new Vector2Int(tile.x, tile.z);
                occupied.Add(cell);
                bool created = !raidTiles.TryGetValue(cell, out Renderer marker);
                if (created)
                {
                    marker = Box($"Raid area {tile.x},{tile.z}", root);
                    Vector3 size = new Vector3(cellSize * 0.86f, 0.055f, cellSize * 0.86f);
                    PlaceBox(marker, Ground(cell) + Vector3.up * 0.04f, size);
                    raidTiles.Add(cell, marker);
                }

                if (created || recolor)
                    Tint(marker, raidAreaClosed ? RaidColor : RaidWarningColor);
            }

            removed.Clear();
            foreach (Vector2Int cell in raidTiles.Keys)
            {
                if (!occupied.Contains(cell))
                    removed.Add(cell);
            }

            foreach (Vector2Int cell in removed)
            {
                Object.Destroy(raidTiles[cell].gameObject);
                raidTiles.Remove(cell);
            }
        }

        private void RenderTrails(List<ColonyTrail> trailState)
        {
            occupied.Clear();
            foreach (ColonyTrail trail in trailState)
            {
                var cell = new Vector2Int(trail.x, trail.z);
                if (!grid.IsCellFree(cell))
                    continue;

                occupied.Add(cell);
                if (trails.ContainsKey(cell))
                    continue;

                Renderer tile = Box($"Trail {cell.x},{cell.y}", root);
                PlaceBox(tile, Ground(cell), new Vector3(cellSize, 0.028f, cellSize));
                Tint(tile, TrailColor);
                trails.Add(cell, tile);
            }

            removed.Clear();
            foreach (Vector2Int cell in trails.Keys)
            {
                if (!occupied.Contains(cell))
                    removed.Add(cell);
            }

            foreach (Vector2Int cell in removed)
            {
                Object.Destroy(trails[cell].gameObject);
                trails.Remove(cell);
            }
        }

        private void RenderPeople(List<ColonyPerson> personState, bool snap, bool packAnimals)
        {
            visiblePeople.Clear();
            foreach (ColonyPerson person in personState)
            {
                if (person.detached || person.riding > 0)
                    continue;
                Vector3 target;
                if (person.insideBuildingId != 0)
                {
                    if (!buildingsById.TryGetValue(person.insideBuildingId, out BuildingView site) ||
                        !OutdoorPosition(site, out target))
                        continue;
                }
                else
                    target = PersonPosition(person);
                visiblePeople.Add(person.id);
                if (!people.TryGetValue(person.id, out PersonView view))
                {
                    Renderer body = Box($"Colonist {person.id}", root);
                    body.transform.localScale = PersonSize;
                    body.transform.position = target;
                    Tint(body, PersonColor(person));

                    Renderer cargo = Box("Cargo", body.transform);
                    cargo.transform.localPosition = new Vector3(0.65f, 0.06f, 0);
                    cargo.transform.localScale = new Vector3(0.8f, 0.52f, 0.85f);
                    Tint(cargo, new Color(0.91f, 0.53f, 0.19f));
                    view = new PersonView(body, cargo, target, person.service);
                    people.Add(person.id, view);
                }

                if (snap)
                    view.Body.transform.position = target;
                else if (target != view.Target)
                    view.Body.transform.position = view.Target;
                view.Target = target;
                if (view.Service != person.service)
                {
                    view.Service = person.service;
                    Tint(view.Body, PersonColor(person));
                }

                bool water = person.cargoKind == ColonyCargo.Water;
                if (view.WaterLoad != water)
                {
                    view.WaterLoad = water;
                    Tint(view.Cargo, water ? new Color(0.1f, 0.85f, 1f) : new Color(0.91f, 0.53f, 0.19f));
                }
                bool withAnimal = packAnimals && person.cargo > 0 && !water && person.insideBuildingId == 0;
                if (withAnimal && view.packAnimal == null) view.packAnimal = CreatePackAnimal(view.Body.transform);
                if (view.packAnimal != null) view.packAnimal.gameObject.SetActive(withAnimal);
                view.Cargo.gameObject.SetActive(person.cargo > 0 && !withAnimal);
            }

            removedPeople.Clear();
            foreach (int id in people.Keys)
            {
                if (!visiblePeople.Contains(id))
                    removedPeople.Add(id);
            }

            foreach (int id in removedPeople)
            {
                Object.Destroy(people[id].Body.gameObject);
                people.Remove(id);
            }
        }

        private static bool OutdoorPosition(BuildingView site, out Vector3 position)
        {
            position = default;
            bool field = site.Stage == 2 && site.Kind == BuildingKind.Farm;
            bool turbine = site.Stage == 2 && site.Kind == BuildingKind.WindGenerator;
            bool quarry = site.Stage == 2 && (site.Kind == BuildingKind.Quarry || site.Kind == BuildingKind.ClayPit);
            if (site.Stage != 3 && site.Stage != 0 && !field && !quarry && !turbine)
                return false;

            // Workers already passed the gate. Show them on the open part of the site.
            int slot = site.VisibleWorkers++;
            float x = ((slot & 1) == 0 ? -1f : 1f) * Mathf.Min(0.65f, site.Lot.FacadeWidth * 0.21f);
            float z = (slot < 2 ? -1f : 1f) * Mathf.Min(0.68f, site.Lot.FacadeDepth * 0.22f);
            float floor = turbine ? site.Foundation.bounds.max.y : site.Main.bounds.max.y;
            if (field)
                floor += PersonSize.y * 0.24f;
            position = site.Ground + Quaternion.Euler(0f, site.Lot.Turns * 90f, 0f) * new Vector3(x, 0f, z);
            position.y = floor + PersonSize.y * 0.5f;
            return true;
        }

        private Vector3 PersonPosition(ColonyPerson person)
        {
            Vector3 position = cellOrigin + new Vector3(person.x * cellSize, 0, person.z * cellSize);
            bool onLandingTile = Mathf.Abs(person.x - Landing.x) < 0.45f && Mathf.Abs(person.z - Landing.y) < 0.45f;
            position.y = SurfaceHeight(position) + PersonSize.y * 0.5f;
            if (onLandingTile)
                position.y += landingTile.transform.localScale.y;
            if (person.thresholdId != 0 && buildingsById.TryGetValue(person.thresholdId, out BuildingView site))
            {
                Bounds entry = site.Entrance.bounds;
                float distance = Vector2.Distance(new Vector2(position.x, position.z), new Vector2(entry.center.x, entry.center.z));
                float onStep = Mathf.Clamp01(1.4f - distance * 2f);
                position.y = Mathf.Lerp(position.y, entry.max.y + PersonSize.y * 0.5f, onStep);
            }
            return position;
        }

        internal void AnimatePeople(float dt)
        {
            AnimateWildlife(dt);
            float blend = 1f - Mathf.Exp(-20f * dt);
            foreach (PersonView view in people.Values)
            {
                Transform body = view.Body.transform;
                if (body.position == view.Target)
                    continue;
                Vector3 next = Vector3.MoveTowards(body.position, view.Target, dt * 6f);
                next.y = Mathf.Max(next.y, SurfaceHeight(next) + PersonSize.y * 0.5f);
                // A slow frame or two LAN updates at once can skip a corner of the route.
                // Keep interpolated bodies separate as well as their simulation destinations.
                foreach (PersonView other in people.Values)
                {
                    if (other == view)
                        continue;
                    Vector3 gap = other.Body.transform.position - next;
                    if (Mathf.Abs(gap.x) < PersonSize.x && Mathf.Abs(gap.z) < PersonSize.z)
                    {
                        // Never let a delayed frame leave two views waiting for each other.
                        foreach (PersonView resident in people.Values)
                            resident.Body.transform.position = resident.Target;
                        next = view.Target;
                        break;
                    }
                }
                body.position = next;
            }
            foreach (FighterView view in fighters.Values)
            {
                view.Model.position = Vector3.Lerp(view.Model.position, view.Target, blend);
                view.Model.rotation = Quaternion.Slerp(view.Model.rotation, view.Facing, blend);
                if (view.TracerTime > 0f)
                {
                    view.TracerTime -= dt;
                    if (view.TracerTime <= 0f)
                        view.Tracer.gameObject.SetActive(false);
                }
            }
        }

        private void RenderBattle(ColonyBattleState battle)
        {
            if (battle.fighters.Count == 0)
            {
                ClearFighters();
                return;
            }

            visiblePeople.Clear();
            foreach (ColonyFighter fighter in battle.fighters)
            {
                if (fighter.health <= 0 || fighter.admitted)
                    continue;

                visiblePeople.Add(fighter.id);
                Vector3 target = Ground(fighter.x, fighter.z);
                Vector3 direction = new Vector3(fighter.facingX, 0f, fighter.facingZ);
                Quaternion rotation = Quaternion.LookRotation(direction.sqrMagnitude > 0.001f ? direction : Vector3.forward);
                if (!fighters.TryGetValue(fighter.id, out FighterView view))
                {
                    view = CreateFighter(fighter, target, rotation);
                    fighters.Add(fighter.id, view);
                }

                view.Target = target;
                view.Facing = rotation;
                view.Model.localScale = fighter.Casualty ? new Vector3(1.25f, 0.4f, 1.25f) : Vector3.one;
                Tint(view.Body, fighter.Casualty ? Color.white : fighter.attacker ? RaidColor : GarrisonColor);
                if (fighter.shot > view.LastShot)
                {
                    view.LastShot = fighter.shot;
                    DrawShot(view, target, Ground(fighter.shotX, fighter.shotZ));
                }
            }

            removedPeople.Clear();
            foreach (int id in fighters.Keys)
            {
                if (!visiblePeople.Contains(id))
                    removedPeople.Add(id);
            }
            foreach (int id in removedPeople)
            {
                DestroyFighter(fighters[id]);
                fighters.Remove(id);
            }
        }

        private FighterView CreateFighter(ColonyFighter fighter, Vector3 position, Quaternion rotation)
        {
            Color uniform = fighter.attacker ? RaidColor : GarrisonColor;
            var model = new GameObject(fighter.attacker ? $"Raider {fighter.id}" : $"Defender {fighter.id}");
            model.transform.SetParent(root, false);
            model.transform.SetPositionAndRotation(position, rotation);
            Renderer body = FighterPart(model.transform, "Body", new Vector3(0f, 0.38f, 0f),
                new Vector3(0.38f, 0.55f, 0.27f), uniform);
            FighterPart(model.transform, "Helmet", new Vector3(0f, 0.73f, 0f),
                new Vector3(0.28f, 0.23f, 0.26f), Color.Lerp(uniform, Color.white, 0.38f));
            FighterPart(model.transform, "Weapon", new Vector3(0.17f, 0.5f, 0.22f),
                new Vector3(0.09f, 0.09f, 0.48f), new Color(0.18f, 0.22f, 0.25f));

            Renderer tracer = Box("Shot", root);
            tracer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Tint(tracer, fighter.attacker ? new Color(1f, 0.40f, 0.32f) : new Color(1f, 0.92f, 0.57f));
            tracer.gameObject.SetActive(false);
            return new FighterView { Model = model.transform, Body = body, Target = position, Facing = rotation, Tracer = tracer };
        }

        private Renderer FighterPart(Transform parent, string name, Vector3 position, Vector3 size, Color tint)
        {
            Renderer part = Box(name, parent);
            part.transform.localPosition = position;
            part.transform.localScale = size;
            Tint(part, tint);
            return part;
        }

        private static void DrawShot(FighterView view, Vector3 from, Vector3 to)
        {
            from += Vector3.up * 0.55f;
            to += Vector3.up * 0.48f;
            Vector3 direction = to - from;
            if (direction.sqrMagnitude < 0.01f)
                return;
            view.Tracer.transform.SetPositionAndRotation((from + to) * 0.5f, Quaternion.LookRotation(direction));
            view.Tracer.transform.localScale = new Vector3(0.042f, 0.042f, direction.magnitude);
            view.Tracer.gameObject.SetActive(true);
            view.TracerTime = 0.15f;
        }

        private Vector3 Ground(float x, float z)
        {
            Vector3 point = cellOrigin + new Vector3(x * cellSize, 0f, z * cellSize);
            point.y = SurfaceHeight(point);
            return point;
        }

        private static void DestroyFighter(FighterView view)
        {
            Object.Destroy(view.Model.gameObject);
            Object.Destroy(view.Tracer.gameObject);
        }

        private void ClearFighters()
        {
            foreach (FighterView view in fighters.Values)
                DestroyFighter(view);
            fighters.Clear();
        }

        private readonly List<Renderer> rescueMarkers = new List<Renderer>();

        private void RenderFront(ColonyState state)
        {
            for (int i = 0; i < markers.Length; i++)
            {
                bool present = i < state.border.settlements.Count;
                markers[i].gameObject.SetActive(present);
                if (!present) continue;
                Settlement town = state.border.settlements[i];
                PlaceBox(markers[i], Ground(town.x, town.z), new Vector3(2.6f, 1.2f + town.industry * 0.3f, 2.6f));
                Tint(markers[i], state.border.planned && i == state.border.source ? RaidColor : new Color(0.49f, 0.25f, 0.38f));
            }

            int used = 0;
            void Marker(float x, float z, Color tint)
            {
                if (used >= rescueMarkers.Count) rescueMarkers.Add(Box("Transport", root));
                Renderer marker = rescueMarkers[used++];
                marker.gameObject.SetActive(true);
                PlaceBox(marker, Ground(x, z), new Vector3(0.66f, 0.5f, 0.86f));
                Tint(marker, tint);
            }
            if (state.border.trading)
                Marker(state.border.tradeX, state.border.tradeZ, new Color(0.66f, 0.39f, 0.8f));
            if (state.border.moving && state.border.incident != Incident.Evacuation)
                Marker(state.border.travellerX, state.border.travellerZ, SurfacePadColor);
            foreach (ColonyFighter f in state.battle.fighters)
                if (f.medicSent) Marker(f.carried ? f.x : f.rescueX, f.carried ? f.z : f.rescueZ, Color.white);
            for (int i = used; i < rescueMarkers.Count; i++) rescueMarkers[i].gameObject.SetActive(false);
        }

        internal void Reset()
        {
            ResetNetwork();
            ClearWildlife();
            foreach (Renderer marker in rescueMarkers) marker.gameObject.SetActive(false);
            foreach (DustPatch patch in dustPatches)
                patch.Hide();
            foreach (BuildingView building in buildings.Values)
                Object.Destroy(building.Root);
            foreach (Vector2Int cell in buildingCells)
                grid.SetCellType(cell, CellType.Empty);
            buildingCells.Clear();
            buildings.Clear();
            buildingsById.Clear();
            foreach (Renderer tile in trails.Values)
                Object.Destroy(tile.gameObject);
            trails.Clear();
            foreach (Renderer tile in raidTiles.Values)
                Object.Destroy(tile.gameObject);
            raidTiles.Clear();
            raidAreaClosed = false;

            foreach (PersonView person in people.Values)
                Object.Destroy(person.Body.gameObject);
            people.Clear();
            ClearFighters();

            if (landingTile.gameObject.activeSelf)
            {
                grid.SetCellType(Landing, CellType.Empty);
                landingPlinth.gameObject.SetActive(false);
                landingTile.gameObject.SetActive(false);
            }

            HidePreview();
            HideTerraformPreview();
            ShowPersonSelection(0);
            foreach (Renderer marker in markers)
                marker.gameObject.SetActive(false);
            extraExploredCenters = null;
            lastFogBuildingHash = -1;

        }

        private void PlaceEntry(Renderer marker, ColonyFootprint lot, float bottomY, float height)
        {
            float x = lot.DoorX + lot.FrontX * 0.15f;
            float z = lot.DoorZ + lot.FrontZ * 0.15f;
            Vector3 bottom = new Vector3(cellOrigin.x + x * cellSize, bottomY, cellOrigin.z + z * cellSize);
            marker.transform.rotation = Quaternion.Euler(0f, lot.Turns * 90f, 0f);
            PlaceBox(marker, bottom, new Vector3(0.48f, height, 0.32f * cellSize));
        }

        private BuildingView CreateBuilding(BuildingKind kind, ColonyFootprint footprint, bool surfaceFoundation)
        {
            var building = new GameObject($"{kind} {footprint.X:F2},{footprint.Z:F2}");
            building.transform.SetParent(root, false);
            Vector3 groundPos = FootprintGround(footprint);
            if (surfaceFoundation)
                groundPos.y += ColonyDevelopment.GetBuilding(kind).HeavyPlatform ? 0.095f : 0.055f;
            Renderer foundation = Box(surfaceFoundation ? "Surface base" : "Foundation", building.transform);
            float padDepth = kind == BuildingKind.Road ? 0.18f : 0.55f;
            PlaceBox(foundation, groundPos - Vector3.up * padDepth,
                new Vector3(footprint.Width * cellSize - 0.02f, padDepth + 0.02f, footprint.Depth * cellSize - 0.02f));
            Tint(foundation, surfaceFoundation ? SurfacePadColor : new Color(0.36f, 0.34f, 0.33f));
            Renderer entrance = Box("Delivery threshold", building.transform);
            PlaceEntry(entrance, footprint, groundPos.y - 0.06f, 0.112f);
            Tint(entrance, new Color(0.96f, 0.70f, 0.23f));
            return new BuildingView
            {
                Root = building,
                Kind = kind,
                Lot = footprint,
                Foundation = foundation,
                Entrance = entrance,
                Main = Box("Structure", building.transform),
                Ground = groundPos
            };
        }

        private void RenderBuilding(BuildingView view, ColonyBuilding building)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(building.kind);
            int stage = building.IsBlueprint ? 3 : building.IsComplete ? 2 : building.workLeft > plan.AssemblyWork ? 0 : 1;
            if (view.Stage == stage)
                return;

            view.Stage = stage;
            ColonyFootprint footprint = building.Footprint;
            Vector3 size = MainShape(building.kind, footprint);
            if (stage != 2)
            {
                size.x = footprint.Width * cellSize * 0.95f;
                size.z = footprint.Depth * cellSize * 0.95f;
            }
            Color tint = BuildingColor(building.kind);
            if (stage == 3)
            {
                size.y = 0.04f;
                tint = building.surfaceFoundation ? SurfacePadColor : new Color(0.39f, 0.55f, 0.61f);
            }
            else if (stage == 0)
            {
                size.y = 0.08f;
                tint = building.surfaceFoundation ? SurfacePadColor : new Color(0.59f, 0.52f, 0.40f);
            }
            else if (stage == 1)
            {
                size.y *= 0.56f;
                tint = Color.Lerp(tint, RaidWarningColor, 0.4f);
            }

            PlaceBox(view.Main, view.Ground, size);
            Tint(view.Main, tint);
            view.Parts.Clear();
            view.Bounds = view.Foundation.bounds;
            view.Parts.Add(view.Bounds);
            view.Parts.Add(view.Entrance.bounds);
            view.Bounds.Encapsulate(view.Entrance.bounds);
            view.Parts.Add(view.Main.bounds);
            view.Bounds.Encapsulate(view.Main.bounds);
            if (stage == 2 && building.kind != BuildingKind.Road)
                AddBuildingDetails(view, building.kind, size, footprint, tint);
        }

        private void AddBuildingDetails(BuildingView view, BuildingKind kind, Vector3 size,
            ColonyFootprint footprint, Color tint)
        {
            Quaternion facing = Quaternion.Euler(0f, footprint.Turns * 90f, 0f);
            if ((footprint.Turns & 1) != 0)
                size = new Vector3(size.z, size.y, size.x);
            float h = PersonSize.y;
            Color light = Color.Lerp(tint, Color.white, 0.42f);
            Color dark = Color.Lerp(tint, Color.black, 0.56f);
            void Part(string name, float x, float y, float z, float w, float height, float d, Color shade)
            {
                Renderer part = Box(name, view.Root.transform);
                part.transform.rotation = facing;
                PlaceBox(part, view.Ground + facing * new Vector3(x, y, z), new Vector3(w, height, d));
                Tint(part, shade);
                view.Parts.Add(part.bounds);
                view.Bounds.Encapsulate(part.bounds);
            }

            float front = -footprint.FacadeDepth * cellSize * ColonyFootprint.WallCoverage * 0.5f;
            float door = footprint.DoorOffset * cellSize;
            if (kind == BuildingKind.Farm || kind == BuildingKind.ClayPit || kind == BuildingKind.Quarry || kind == BuildingKind.WindGenerator)
            {
                Part("Left gatepost", door - 0.24f, 0f, front, 0.07f, h * 1.28f, 0.09f, dark);
                Part("Right gatepost", door + 0.24f, 0f, front, 0.07f, h * 1.28f, 0.09f, dark);
                Part("Gate", door, h * 1.28f, front, 0.55f, 0.07f, 0.09f, light);
            }
            switch (kind)
            {
                case BuildingKind.Farm:
                    int rows = footprint.FacadeDepth + 1;
                    for (int i = 0; i < rows; i++)
                    {
                        float z = ((i + 0.5f) / rows - 0.5f) * size.z;
                        Part("Crop row", 0f, size.y, z, size.x * 0.93f, h * 0.24f, size.z * 0.60f / rows,
                            Color.Lerp(tint, light, i % 2 == 0 ? 0.7f : 0.3f));
                    }
                    return;
                case BuildingKind.ClayPit:
                case BuildingKind.Quarry:
                    if (kind == BuildingKind.Quarry)
                    {
                        // A hoist above the shaft distinguishes the mine from a clay pit.
                        float shaftX = -size.x * 0.26f;
                        float shaftZ = -size.z * 0.2f;
                        Part("Shaft", shaftX, size.y, shaftZ, h * 2f, h * 0.08f, h * 1.65f, dark);
                        for (int side = -1; side <= 1; side += 2)
                            Part("Hoist support", shaftX + side * h * 0.85f, size.y, shaftZ,
                                h * 0.2f, h * 2.6f, h * 0.55f, dark);
                        Part("Hoist beam", shaftX, size.y + h * 2.6f, shaftZ,
                            h * 2.4f, h * 0.3f, h * 0.7f, new Color(0.94f, 0.64f, 0.21f));
                        Part("Hoist cable", shaftX, size.y, shaftZ, h * 0.07f, h * 2.6f, h * 0.07f, light);
                        Vector3 tank = new Vector3(size.x * 0.34f, size.y, -size.z * 0.3f);
                        Part("Water tank", tank.x, tank.y, tank.z, 0.68f, 0.3f, 0.68f, dark);
                        view.TankGauge = Box("Water level", view.Root.transform);
                        view.TankGauge.transform.rotation = facing;
                        view.TankGauge.transform.position = view.Ground + facing * tank + Vector3.up * 0.3f;
                        view.Parts.Add(new Bounds(view.TankGauge.transform.position, new Vector3(0.52f, 0.43f, 0.52f)));
                        view.Bounds.Encapsulate(view.Parts[view.Parts.Count - 1]);
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        float depth = size.z * (0.50f - i * 0.14f);
                        Part("Terrace", 0f, size.y + i * h * 0.37f, (size.z - depth) * 0.5f,
                            size.x, h * 0.37f, depth, Color.Lerp(tint, light, i * 0.38f));
                    }
                    return;
                case BuildingKind.WindGenerator:
                    float span = footprint.FacadeWidth * cellSize * 0.88f;
                    Part("Nacelle", 0f, size.y, 0f, h * 0.8f, h * 0.65f, h, light);
                    Part("Rotor X", 0f, size.y + h * 0.24f, -h * 0.56f, span, h * 0.16f, h * 0.13f, light);
                    Part("Rotor Y", 0f, size.y + h * 0.32f - span * 0.5f, -h * 0.56f, h * 0.16f, span, h * 0.13f, light);
                    return;
            }

            if (kind == BuildingKind.Warehouse || CargoStock.Factory(kind))
            {
                for (int i = -1; i <= 1; i++)
                    Part("Skylight", i * size.x * 0.3f, size.y, 0, size.x * 0.18f, h * 0.18f, size.z * 0.83f, light);
                return;
            }
            if (kind == BuildingKind.Preserve)
            {
                Part("Nursery roof", 0, size.y, 0, size.x * 0.74f, h * 0.3f, size.z * 0.65f, light);
                return;
            }
            if (kind == BuildingKind.Junction)
            {
                Part("Manifold", 0, size.y, 0, size.x * 0.7f, 0.15f, size.z * 0.7f, GarrisonColor);
                return;
            }
            if (kind == BuildingKind.Exchange)
                Part("Mast", 0f, size.y, 0f, 0.085f, h * 2.8f, 0.085f, dark);
            if (kind == BuildingKind.Pump || kind == BuildingKind.Treatment || kind == BuildingKind.AirPlant)
                for (int i = -1; i <= 1; i += 2)
                    Part("Filter", i * size.x * 0.22f, size.y, 0f, size.x * 0.25f, h * 0.55f, size.z * 0.62f, light);
            if (kind == BuildingKind.Stronghold)
            {
                Part("Rim", 0f, size.y, 0f, size.x, h * 0.13f, size.z * 0.76f, light);
                Part("Stripe", 0f, h * 0.6f, front, size.x * 0.84f, h * 0.14f, 0.06f, dark);
                return;
            }
            if (kind == BuildingKind.Hospital)
            {
                Part("Clinic sign", 0f, size.y + h * 0.16f, 0f, size.x * 0.52f, 0.04f, 0.32f, Color.white);
                Part("Clinic sign", 0f, size.y + h * 0.17f, 0f, 0.32f, 0.04f, size.z * 0.69f, Color.white);
            }
            Part("Door", door, 0.02f, front, h * 0.63f, h * 1.17f, 0.05f, dark);
            Part("Roof", 0f, size.y, 0f, size.x * 1.04f, h * 0.14f, size.z * 1.04f, light);
            if (kind == BuildingKind.Workshop)
            {
                for (int i = -1; i <= 1; i++)
                    Part("Skylight", 0f, size.y + h * 0.14f, i * size.z * 0.28f,
                        size.x * 0.78f, h * 0.22f, size.z * 0.13f, light);
                Part("Workshop windows", 0f, h * 1.52f, front, size.x * 0.82f, h * 0.42f, 0.05f, light);
            }
            if (kind == BuildingKind.Foundry || kind == BuildingKind.BrickFactory)
                Part("Chimney", size.x * 0.28f, size.y, size.z * 0.21f, h * 0.8f, h * 2.4f, h * 0.8f, dark);
            if (kind == BuildingKind.BrickFactory)
            {
                Part("Kiln stack", -size.x * 0.28f, size.y, size.z * 0.21f, h * 0.6f, h * 1.8f, h * 0.6f, dark);
                for (int i = 0; i < 3; i++)
                    Part("Firing chamber", size.x * (0.25f - i * 0.25f), h * 1.55f, front,
                        h * 0.65f, h * 0.38f, 0.055f, new Color(0.98f, 0.47f, 0.19f));
            }
            if (kind == BuildingKind.Housing || kind == BuildingKind.DesignOffice || kind == BuildingKind.Recreation)
                Part("Window", size.x * 0.21f, h * 0.73f, front, size.x * 0.36f, h * 0.5f, 0.04f, light);
            if (kind == BuildingKind.Housing)
                Part("Upper windows", 0f, h * 2.36f, front, size.x * 0.78f, h * 0.5f, 0.04f, light);
            if (kind == BuildingKind.Outpost)
                Part("Lookout", 0f, size.y, 0f, size.x * 0.70f, h * 0.62f, size.z * 0.70f, dark);
        }

        private Vector3 Ground(Vector2Int cell)
        {
            Vector3 position = grid.CellToWorld(cell);
            position.y = SurfaceHeight(position);
            return position;
        }

        private Vector3 Ground(ColonyFootprint footprint) => Ground(footprint.X, footprint.Z);

        private Vector3 FootprintGround(ColonyFootprint footprint)
        {
            float wx = cellOrigin.x + footprint.X * cellSize;
            float wz = cellOrigin.z + footprint.Z * cellSize;
            float y = terrainSystem != null
                ? terrainSystem.GetFoundationHeight(wx, wz, footprint.Width * cellSize, footprint.Depth * cellSize)
                : SurfaceHeight(new Vector3(wx, 0f, wz));
            return new Vector3(wx, y, wz);
        }

        internal float SurfaceHeight(Vector3 position) =>
            terrainSystem != null && terrainSystem.IsGenerated
                ? terrainSystem.SampleHeightWorld(position.x, position.z)
                : terrain.SampleHeight(position) + terrain.transform.position.y;

        private Renderer Box(string name, Transform parent)
        {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.transform.SetParent(parent, false);
            box.layer = 2; // Ignore Raycast.
            Object.Destroy(box.GetComponent<BoxCollider>());
            Renderer renderer = box.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }

        private static void PlaceBox(Renderer renderer, Vector3 bottom, Vector3 size)
        {
            renderer.transform.position = bottom + Vector3.up * (size.y * 0.5f);
            renderer.transform.localScale = size;
        }

        private void Tint(Renderer renderer, Color tint)
        {
            color.SetColor(BaseColor, tint);
            renderer.SetPropertyBlock(color);
        }

        private Vector3 MainShape(BuildingKind kind, ColonyFootprint footprint)
        {
            float height = ColonyDevelopment.GetBuilding(kind).HeightInPeople * PersonSize.y;
            if (kind == BuildingKind.WindGenerator)
                return new Vector3(0.52f * PersonSize.y, height, 0.52f * PersonSize.y);
            float coverage = kind == BuildingKind.Road ? 0.98f : ColonyFootprint.WallCoverage;
            return new Vector3(footprint.Width * cellSize * coverage, height, footprint.Depth * cellSize * coverage);
        }

        private static Color BuildingColor(BuildingKind kind)
        {
            switch (kind)
            {
                case BuildingKind.Pump: return ServiceColor(1);
                case BuildingKind.Treatment: return ServiceColor(2);
                case BuildingKind.HeatingPlant: return ServiceColor(3);
                case BuildingKind.AirPlant: return ServiceColor(4);
                case BuildingKind.Exchange: return ServiceColor(5);
                case BuildingKind.Recycling: return ServiceColor(6);
                case BuildingKind.Depot: return ServiceColor(7);
                case BuildingKind.Warehouse: return new Color(0.72f, 0.51f, 0.30f);
                case BuildingKind.Preserve: return new Color(0.31f, 0.69f, 0.54f);
                case BuildingKind.PrecisionShop: return new Color(0.53f, 0.63f, 0.77f);
                case BuildingKind.ElectronicsPlant: return new Color(0.29f, 0.45f, 0.77f);
                case BuildingKind.AssemblyHall: return new Color(0.78f, 0.52f, 0.23f);
                case BuildingKind.Junction: return new Color(0.52f, 0.59f, 0.65f);
                case BuildingKind.Hospital: return new Color(0.52f, 0.91f, 0.82f);
                case BuildingKind.Stronghold: return new Color(0.45f, 0.49f, 0.27f);
                case BuildingKind.DesignOffice: return new Color(0.25f, 0.57f, 0.67f);
                case BuildingKind.Housing: return new Color(0.39f, 0.66f, 0.86f);
                case BuildingKind.Farm: return new Color(0.42f, 0.68f, 0.39f);
                case BuildingKind.Outpost: return new Color(0.81f, 0.62f, 0.32f);
                case BuildingKind.BrickPress: return new Color(0.68f, 0.49f, 0.72f);
                case BuildingKind.Recreation: return new Color(0.26f, 0.62f, 0.54f);
                case BuildingKind.Quarry: return new Color(0.56f, 0.49f, 0.39f);
                case BuildingKind.Workshop: return new Color(0.32f, 0.52f, 0.57f);
                case BuildingKind.ClayPit: return new Color(0.73f, 0.38f, 0.21f);
                case BuildingKind.BrickFactory: return new Color(0.67f, 0.45f, 0.31f);
                case BuildingKind.Foundry: return new Color(0.57f, 0.35f, 0.31f);
                case BuildingKind.WindGenerator: return new Color(0.55f, 0.73f, 0.76f);
                default: return new Color(0.34f, 0.37f, 0.38f);
            }
        }

        private static Color PersonColor(ColonyPerson person) => person.Serving ? GarrisonColor : Color.white;

        public void Dispose()
        {
            Reset();
            dustPreview?.Release();
            foreach (DustPatch patch in dustPatches)
                patch.Release();
            if (dustMaterial != null)
                Object.Destroy(dustMaterial);
            Object.Destroy(root.gameObject);
        }
    }
}
