using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ColonyPrototype
{
    internal sealed class ColonyMapView : IDisposable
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
        private readonly Renderer terraformPreview;
        private readonly Renderer personMarker;
        private bool raidAreaClosed;
        private int lastFogBuildingHash = -1;

        private sealed class BuildingView
        {
            public int Id;
            public GameObject Root;
            public Renderer Foundation;
            public Renderer Main;
            public readonly List<Bounds> Parts = new List<Bounds>();
            public Bounds Bounds;
            public Vector3 Ground;
            public int Stage = -1;
        }

        private sealed class PersonView
        {
            public readonly Renderer Body;
            public readonly GameObject Cargo;
            public Vector3 Target;
            public ColonyJob Job;
            public bool Resting;

            public PersonView(Renderer body, GameObject cargo, Vector3 target, ColonyJob job, bool resting)
            {
                Body = body;
                Cargo = cargo;
                Target = target;
                Job = job;
                Resting = resting;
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
            Material highlightMat = terrainSystem != null && terrainSystem.HighlightFogMaterial != null
                ? terrainSystem.HighlightFogMaterial : material;
            preview = Box("Placement preview", root);
            preview.sharedMaterial = highlightMat;
            previewPad = Box("Placement pad highlight", root);
            previewPad.sharedMaterial = highlightMat;
            previewPad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            previewPad.gameObject.SetActive(false);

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

        internal bool TryPickPosition(Ray ray, BuildingKind kind, bool snapToGrid, out ColonyFootprint footprint)
        {
            footprint = default;
            if (!TryPickWorldPoint(ray, out Vector3 hitPoint))
                return false;

            Vector2Int cell = grid.WorldToCell(hitPoint);
            if (grid.GetCellType(cell) == CellType.OutOfBounds)
                return false;

            footprint = ColonyFootprint.At(ColonyDevelopment.GetBuilding(kind),
                (hitPoint.x - cellOrigin.x) / cellSize, (hitPoint.z - cellOrigin.z) / cellSize, snapToGrid);
            return true;
        }

        internal void Pick(Ray ray, out int id, out int buildingId)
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

        internal void ShowPreview(ColonyFootprint footprint, BuildingKind kind, bool canPlace)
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
            Tint(previewPad, canPlace ? new Color(0.16f, 0.98f, 0.62f) : new Color(1f, 0.20f, 0.16f));
        }

        internal void HidePreview()
        {
            preview.gameObject.SetActive(false);
            previewPad.gameObject.SetActive(false);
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
            terraformPreview.gameObject.SetActive(false);
        }

        internal void Render(ColonyState state)
        {
            if (!landingTile.gameObject.activeSelf)
            {
                grid.SetCellType(Landing, CellType.Building);
                landingPlinth.gameObject.SetActive(true);
                landingTile.gameObject.SetActive(true);
            }

            occupied.Clear();
            visibleBuildings.Clear();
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
                    view = CreateBuilding(building.kind, footprint);
                    buildings[position] = view;
                }

                CellType type = building.kind == BuildingKind.Road && building.IsComplete ? CellType.Road : CellType.Building;
                MarkBuildingCells(footprint, type);
                view.Id = building.id;
                RenderBuilding(view, building);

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
            RenderPeople(state.logistics.people, state.paused || state.ended);
            RenderBattle(state.battle);
            RenderFront(state);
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

        private void RenderPeople(List<ColonyPerson> personState, bool snap)
        {
            visiblePeople.Clear();
            foreach (ColonyPerson person in personState)
            {
                if (person.detached)
                    continue;
                visiblePeople.Add(person.id);
                Vector3 target = PersonPosition(person);
                if (!people.TryGetValue(person.id, out PersonView view))
                {
                    Renderer body = Box($"Colonist {person.id}", root);
                    body.transform.localScale = PersonSize;
                    body.transform.position = target;
                    Tint(body, PersonColor(person.job, person.resting));

                    Renderer cargo = Box("Food cargo", body.transform);
                    cargo.transform.localPosition = new Vector3(0.65f, 0.06f, 0);
                    cargo.transform.localScale = new Vector3(0.8f, 0.52f, 0.85f);
                    Tint(cargo, new Color(0.91f, 0.53f, 0.19f));
                    view = new PersonView(body, cargo.gameObject, target, person.job, person.resting);
                    people.Add(person.id, view);
                }

                if (snap)
                    view.Body.transform.position = target;
                else if (target != view.Target)
                    view.Body.transform.position = view.Target;
                view.Target = target;
                if (view.Job != person.job || view.Resting != person.resting)
                {
                    view.Job = person.job;
                    view.Resting = person.resting;
                    Tint(view.Body, PersonColor(person.job, person.resting));
                }

                view.Cargo.SetActive(person.cargo > 0);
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

        private Vector3 PersonPosition(ColonyPerson person)
        {
            Vector3 position = cellOrigin + new Vector3(person.x * cellSize, 0, person.z * cellSize);
            bool onLandingTile = Mathf.Abs(person.x - Landing.x) < 0.45f && Mathf.Abs(person.z - Landing.y) < 0.45f;
            position.y = SurfaceHeight(position) + PersonSize.y * 0.5f;
            if (onLandingTile)
                position.y += landingTile.transform.localScale.y;
            return position;
        }

        internal void AnimatePeople(float dt)
        {
            float blend = 1f - Mathf.Exp(-20f * dt);
            foreach (PersonView view in people.Values)
            {
                Transform body = view.Body.transform;
                if (body.position == view.Target)
                    continue;
                Vector3 next = Vector3.MoveTowards(body.position, view.Target, dt * 6f);
                next.y = SurfaceHeight(next) + PersonSize.y * 0.5f;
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
            if (!battle.active)
            {
                ClearFighters();
                return;
            }

            visiblePeople.Clear();
            foreach (ColonyFighter fighter in battle.fighters)
            {
                if (fighter.health <= 0)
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

        private void RenderFront(ColonyState state)
        {
            for (int i = 0; i < Sectors.Length; i++)
            {
                bool threatened = !state.ended && state.incomingSector == i;
                markers[i].gameObject.SetActive(!state.ended);
                Color marker = state.protectedSector == i ? GarrisonColor : new Color(0.43f, 0.55f, 0.62f);
                if (threatened)
                    marker = state.battle.active ? RaidColor : RaidWarningColor;
                Tint(markers[i], marker);
            }
        }

        internal void Reset()
        {
            foreach (BuildingView building in buildings.Values)
                Object.Destroy(building.Root);
            foreach (Vector2Int cell in buildingCells)
                grid.SetCellType(cell, CellType.Empty);
            buildingCells.Clear();
            buildings.Clear();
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

        private BuildingView CreateBuilding(BuildingKind kind, ColonyFootprint footprint)
        {
            var building = new GameObject($"{kind} {footprint.X:F2},{footprint.Z:F2}");
            building.transform.SetParent(root, false);
            Vector3 groundPos = FootprintGround(footprint);
            Renderer foundation = Box("Foundation", building.transform);
            float padDepth = kind == BuildingKind.Road ? 0.18f : 0.55f;
            PlaceBox(foundation, groundPos - Vector3.up * padDepth,
                new Vector3(footprint.Width * cellSize - 0.02f, padDepth + 0.02f, footprint.Depth * cellSize - 0.02f));
            Tint(foundation, new Color(0.36f, 0.34f, 0.33f));
            return new BuildingView
            {
                Root = building,
                Foundation = foundation,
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
                tint = new Color(0.39f, 0.55f, 0.61f);
            }
            else if (stage == 0)
            {
                size.y = 0.08f;
                tint = new Color(0.59f, 0.52f, 0.40f);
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
            view.Parts.Add(view.Main.bounds);
            view.Bounds.Encapsulate(view.Main.bounds);
            if (stage == 2 && building.kind != BuildingKind.Road)
                AddBuildingDetails(view, building.kind, size, footprint, tint);
        }

        private void AddBuildingDetails(BuildingView view, BuildingKind kind, Vector3 size,
            ColonyFootprint footprint, Color tint)
        {
            float h = PersonSize.y;
            Color light = Color.Lerp(tint, Color.white, 0.42f);
            Color dark = Color.Lerp(tint, Color.black, 0.56f);
            void Part(string name, float x, float y, float z, float w, float height, float d, Color shade)
            {
                Renderer part = Box(name, view.Root.transform);
                PlaceBox(part, view.Ground + new Vector3(x, y, z), new Vector3(w, height, d));
                Tint(part, shade);
                view.Parts.Add(part.bounds);
                view.Bounds.Encapsulate(part.bounds);
            }

            // Keep the doors at human scale, regardless of lot width or number of floors.
            switch (kind)
            {
                case BuildingKind.Farm:
                    int rows = footprint.Depth + 1;
                    for (int i = 0; i < rows; i++)
                    {
                        float z = ((i + 0.5f) / rows - 0.5f) * size.z;
                        Part("Crop row", 0f, size.y, z, size.x * 0.93f, h * 0.24f, size.z * 0.60f / rows,
                            Color.Lerp(tint, light, i % 2 == 0 ? 0.7f : 0.3f));
                    }
                    return;
                case BuildingKind.Quarry:
                    for (int i = 0; i < 3; i++)
                    {
                        float depth = size.z * (0.50f - i * 0.14f);
                        Part("Terrace", 0f, size.y + i * h * 0.37f, (size.z - depth) * 0.5f,
                            size.x, h * 0.37f, depth, Color.Lerp(tint, light, i * 0.38f));
                    }
                    return;
                case BuildingKind.WindGenerator:
                    float span = footprint.Width * cellSize * 0.88f;
                    Part("Nacelle", 0f, size.y, 0f, h * 0.8f, h * 0.65f, h, light);
                    Part("Rotor X", 0f, size.y + h * 0.24f, -h * 0.56f, span, h * 0.16f, h * 0.13f, light);
                    Part("Rotor Y", 0f, size.y + h * 0.32f - span * 0.5f, -h * 0.56f, h * 0.16f, span, h * 0.13f, light);
                    return;
            }

            float front = -size.z * 0.5f;
            Part("Door", -size.x * 0.2f, 0.02f, front, h * 0.63f, h * 1.17f, 0.05f, dark);
            Part("Roof", 0f, size.y, 0f, size.x * 1.04f, h * 0.14f, size.z * 1.04f, light);
            if (kind == BuildingKind.Foundry)
                Part("Chimney", size.x * 0.28f, size.y, size.z * 0.21f, h * 0.8f, h * 2.4f, h * 0.8f, dark);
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
            float coverage = kind == BuildingKind.Road ? 0.98f : 0.92f;
            return new Vector3(footprint.Width * cellSize * coverage, height, footprint.Depth * cellSize * coverage);
        }

        private static Color BuildingColor(BuildingKind kind)
        {
            switch (kind)
            {
                case BuildingKind.DesignOffice: return new Color(0.25f, 0.57f, 0.67f);
                case BuildingKind.Housing: return new Color(0.39f, 0.66f, 0.86f);
                case BuildingKind.Farm: return new Color(0.42f, 0.68f, 0.39f);
                case BuildingKind.Outpost: return new Color(0.81f, 0.62f, 0.32f);
                case BuildingKind.BrickPress: return new Color(0.68f, 0.49f, 0.72f);
                case BuildingKind.Recreation: return new Color(0.26f, 0.62f, 0.54f);
                case BuildingKind.Quarry: return new Color(0.56f, 0.49f, 0.39f);
                case BuildingKind.Workshop: return new Color(0.67f, 0.45f, 0.31f);
                case BuildingKind.Foundry: return new Color(0.57f, 0.35f, 0.31f);
                case BuildingKind.WindGenerator: return new Color(0.55f, 0.73f, 0.76f);
                default: return new Color(0.34f, 0.37f, 0.38f);
            }
        }

        private static Color PersonColor(ColonyJob job, bool resting)
        {
            if (resting)
                return new Color(0.57f, 0.98f, 0.78f);

            switch (job)
            {
                case ColonyJob.Designer: return new Color(0.34f, 0.91f, 0.98f);
                case ColonyJob.Farm: return new Color(0.55f, 0.81f, 0.39f);
                case ColonyJob.Garrison: return GarrisonColor;
                case ColonyJob.Courier: return new Color(0.30f, 0.81f, 0.88f);
                case ColonyJob.IndustryCourier: return new Color(0.68f, 0.64f, 0.92f);
                case ColonyJob.Builder: return RaidWarningColor;
                case ColonyJob.Processor: return new Color(0.76f, 0.56f, 0.82f);
                case ColonyJob.Industry: return new Color(0.84f, 0.68f, 0.48f);
                default: return new Color(0.91f, 0.9f, 0.8f);
            }
        }

        public void Dispose()
        {
            Reset();
            Object.Destroy(root.gameObject);
        }
    }
}
