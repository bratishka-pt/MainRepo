using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    internal sealed class ColonyGlassweavers
    {
        internal const string ResourcePath = "Colony/Fauna/Glassweaver";
        private const int Population = 7;

        private readonly ColonyTerrainSystem terrain;
        private readonly GridManager grid;
        private readonly Transform parent;
        private readonly Glassweaver prefab;
        private readonly List<Glassweaver> animals = new List<Glassweaver>(Population);
        private readonly List<Renderer> renderers = new List<Renderer>(Population);
        private GameObject root;
        private readonly System.Func<Vector3, bool> canWalk;
        private readonly System.Func<Vector3, Vector2?> dustCenter;
        private readonly System.Func<Vector3, float> ground;
        private ColonyState state;
        private bool populated;

        internal ColonyGlassweavers(ColonyTerrainSystem terrain, GridManager grid, Transform parent)
        {
            this.terrain = terrain;
            this.grid = grid;
            this.parent = parent;
            canWalk = CanWalk;
            dustCenter = DustCenter;
            ground = Ground;
            GameObject asset = Resources.Load<GameObject>(ResourcePath);
            prefab = asset != null ? asset.GetComponent<Glassweaver>() : null;
        }

        internal void Prepare(ColonyState current)
        {
            state = current;
            if (prefab == null || !terrain.IsGenerated)
                return;
            if (!populated)
                Populate();

            for (int i = 0; i < animals.Count; i++)
            {
                Vector3 point = animals[i].transform.position;
                int district = FrontierState.Region(grid.WorldToCell(point).x);
                int local = current.frontier.wild[district * 4];
                renderers[i].forceRenderingOff = local == 0 || i >= current.frontier.WildCount(0) ||
                    !terrain.IsVisible(point.x, point.z);
            }
        }

        internal void Advance(float elapsed)
        {
            foreach (Glassweaver animal in animals)
                animal.Advance(elapsed, canWalk, dustCenter, ground);
        }

        internal void Reset()
        {
            if (root != null)
            {
                root.SetActive(false);
                Object.Destroy(root);
                root = null;
            }
            animals.Clear();
            renderers.Clear();
            state = null;
            populated = false;
        }

        private void Populate()
        {
            populated = true;
            root = new GameObject("Стеклопряды");
            root.transform.SetParent(parent, false);
            var rng = new System.Random(terrain.Seed ^ 0x5347);
            Vector2 center = terrain.StartWorldPos;
            float rotation = (float)rng.NextDouble() * Mathf.PI * 2f;

            for (int ring = 0; ring < 20 && animals.Count < Population; ring++)
            {
                float radius = 4.5f + ring * 3f;
                for (int i = 0; i < 12 && animals.Count < Population; i++)
                {
                    float angle = rotation + i * (Mathf.PI / 6f) + ring * 0.64f;
                    Vector2 flat = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                    Vector3 site = new Vector3(flat.x, 0f, flat.y);
                    Vector2Int cell = grid.WorldToCell(site);
                    long key = ((long)cell.y << 32) | (uint)cell.x;
                    if (!CanWalk(site) || !terrain.TryGetSilverCover(cell.x, cell.y, out float cover) || cover <= 0f ||
                        state.soil.IsBroken(key) || DustCenter(site).HasValue || IsCrowded(site))
                        continue;

                    site.y = Ground(site) + 0.005f;
                    var animal = Object.Instantiate(prefab, site,
                        Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f), root.transform);
                    // Preserve biological scale in the prefab. Slightly enlarge the ambient population for the overhead camera.
                    animal.transform.localScale *= 1.45f;
                    animal.name = "Стеклопряд " + (animals.Count + 1);
                    animal.Place(rng.Next());
                    animals.Add(animal);
                    renderers.Add(animal.GetComponentInChildren<SkinnedMeshRenderer>());
                }
            }
        }

        private bool IsCrowded(Vector3 site)
        {
            foreach (Glassweaver animal in animals)
            {
                Vector3 offset = animal.transform.position - site;
                if (offset.x * offset.x + offset.z * offset.z < 2.35f * 2.35f)
                    return true;
            }
            return false;
        }

        private bool CanWalk(Vector3 point)
        {
            Vector2Int cell = grid.WorldToCell(point);
            if (grid.GetCellType(cell) == CellType.Building || terrain.IsCellImpassable(cell.x, cell.y))
                return false;
            const TerrainFeatureFlags blocked = TerrainFeatureFlags.Water | TerrainFeatureFlags.RockClearance |
                TerrainFeatureFlags.Rock | TerrainFeatureFlags.CanyonWall | TerrainFeatureFlags.BorderMountain;
            return (terrain.SampleFeaturesWorld(point.x, point.z) & blocked) == 0 &&
                terrain.SampleSlopeWorld(point.x, point.z) < 30f;
        }

        private Vector2? DustCenter(Vector3 point)
        {
            foreach (SilverDust cloud in state.soil.clouds)
                if (cloud.secondsLeft > 0f && cloud.Contains(point.x, point.z))
                    return new Vector2(cloud.x, cloud.z);
            return null;
        }

        private float Ground(Vector3 point) => terrain.SampleHeightWorld(point.x, point.z);
    }
}

