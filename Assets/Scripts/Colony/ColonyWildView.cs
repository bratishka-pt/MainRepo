using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ColonyPrototype
{
    internal sealed partial class ColonyMapView
    {
        private sealed class WildModel
        {
            internal Transform body;
            internal Vector3 home;
            internal bool roaming;
            internal float phase;
        }

        // A small number of representatives per district keeps the simulation counts
        // independent from camera visibility, scene detail and LAN interpolation.
        private readonly List<WildModel> wildlife = new List<WildModel>();
        private int wildStamp = int.MinValue;
        private float wildClock;

        private void ClearWildlife()
        {
            foreach (WildModel m in wildlife) Object.Destroy(m.body.gameObject);
            wildlife.Clear();
            wildStamp = int.MinValue;
        }

        private void UpdateWildlife(ColonyState state)
        {
            if (terrainSystem == null || !terrainSystem.IsGenerated) return;
            FrontierState f = state.frontier;
            int stamp = unchecked(groundRevision * 23 + state.buildings.Count * 17 + (int)FrontierState.Weather(state.tick));
            foreach (int count in f.wild) stamp = unchecked(stamp * 31 + count);
            foreach (int cover in f.vegetation) stamp = unchecked(stamp * 13 + cover / 10);
            foreach (ColonyBuilding b in state.buildings)
                if (b.kind == BuildingKind.Preserve) stamp = unchecked(stamp * 23 + b.captive * 5 + b.species);
            if (stamp != wildStamp)
            {
                ClearWildlife();
                wildStamp = stamp;
                PlanetEvent weather = FrontierState.Weather(state.tick);
                for (int d = 0; d < 3; d++)
                {
                    for (int kind = 1; kind <= 4; kind++)
                    {
                        var rng = new System.Random(unchecked(terrainSystem.Seed + d * 8309 + kind * 127));
                        bool plant = kind == 4;
                        int amount = plant ? f.vegetation[d] / 12 : Mathf.Min(3, (f.wild[d * 4 + kind] + 4) / 5);
                        var banks = terrainSystem.RiverBanks;
                        for (int n = 0; n < amount; n++)
                        {
                            for (int retry = 0; retry < 24; retry++)
                            {
                                int x = ColonyLogistics.LandingX + (d - 1) * 13 + rng.Next(-6, 7);
                                int z = ColonyLogistics.LandingZ + rng.Next(-18, 19);
                                if (kind == 1 && banks.Count > 0)
                                {
                                    ColonyTrail bank = banks[rng.Next(banks.Count)];
                                    x = bank.x;
                                    z = bank.z;
                                }
                                if (FrontierState.Region(x) != d || !CityGrid.Passable(terrainSystem, x, z) ||
                                    grid.GetCellType(new Vector2Int(x, z)) == CellType.Building) continue;
                                Vector3 home = Ground(x, z);
                                if (plant)
                                {
                                    bool blooms = weather == PlanetEvent.Bloom;
                                    WildModel tuft = WildRoot("Лиловые веера", home, false);
                                    Piece(tuft, new Vector3(0, 0.21f, 0), new Vector3(0.10f, 0.42f, 0.10f), new Color(0.24f, 0.39f, 0.31f));
                                    Piece(tuft, new Vector3(0, 0.45f, 0), new Vector3(0.58f, 0.14f, 0.44f),
                                        blooms ? new Color(1f, 0.61f, 0.24f) : new Color(0.57f, 0.36f, 0.74f));
                                }
                                else MakeAnimal(home, kind, true);
                                break;
                            }
                        }
                    }
                }
                foreach (ColonyBuilding b in state.buildings)
                {
                    if (!b.IsComplete || b.kind != BuildingKind.Preserve || b.captive == 0) continue;
                    ColonyFootprint lot = b.Footprint;
                    for (int i = 0; i < Mathf.Min(3, b.captive); i++)
                        MakeAnimal(Ground(lot.EntranceX, lot.EntranceZ) +
                            new Vector3(lot.FrontZ, 0, -lot.FrontX) * ((i - 1) * cellSize * 0.65f) +
                            new Vector3(lot.FrontX, 0, lot.FrontZ) * 0.33f, b.species, false);
                }
                if (weather == PlanetEvent.Flood)
                {
                    var banks = terrainSystem.RiverBanks;
                    int step = Mathf.Max(1, banks.Count / 90);
                    for (int i = 0; i < banks.Count; i += step)
                    {
                        Vector3 p = Ground(banks[i].x, banks[i].z);
                        Piece(WildRoot("Разлив", p, false), Vector3.up * 0.06f,
                            new Vector3(cellSize * 1.65f, 0.08f, cellSize * 1.65f), new Color(0.24f, 0.64f, 0.71f));
                    }
                }
                if (f.crisisSite > 0)
                {
                    var scar = WildRoot("Просадка грунта", Ground(f.crisisX, f.crisisZ), false);
                    Piece(scar, Vector3.up * 0.05f, new Vector3(cellSize * 4.8f, 0.1f, cellSize * 4.8f), new Color(0.29f, 0.17f, 0.13f));
                }
            }
            foreach (WildModel m in wildlife)
                m.body.gameObject.SetActive(terrainSystem.IsVisible(m.home.x, m.home.z));
        }

        private WildModel WildRoot(string title, Vector3 at, bool moves)
        {
            Transform t = new GameObject(title).transform;
            t.SetParent(root, false);
            t.position = at;
            var model = new WildModel { body = t, home = at, roaming = moves, phase = wildlife.Count * 2.4f };
            wildlife.Add(model);
            return model;
        }

        private void Piece(WildModel m, Vector3 at, Vector3 size, Color shade, float tilt = 0f)
        {
            Renderer part = Box("Segment", m.body);
            part.transform.localScale = size;
            part.transform.localPosition = at;
            part.transform.localRotation = Quaternion.Euler(0, 0, tilt);
            Tint(part, shade);
        }

        private void MakeAnimal(Vector3 home, int kind, bool roam)
        {
            WildModel m = WildRoot(FrontierState.Animals[kind], home, roam);
            Color shell = kind == 0 ? new Color(0.83f, 0.85f, 0.96f) : kind == 1 ? new Color(0.12f, 0.81f, 0.76f) :
                kind == 2 ? new Color(0.85f, 0.47f, 0.76f) : new Color(0.84f, 0.56f, 0.24f);
            float h = kind == 3 ? 0.34f : 0.17f;
            Piece(m, new Vector3(0, h, 0), new Vector3(h * 1.1f, h, h * 2.1f), Color.Lerp(shell, Color.black, 0.33f));
            Piece(m, new Vector3(0, h, h * 1.2f), new Vector3(h * 0.8f, h * 0.7f, h * 0.65f), shell);
            for (int i = -1; i <= 1; i += 2)
            {
                Piece(m, new Vector3(i * h * 0.46f, h * 0.45f, 0), new Vector3(0.08f, h, h * 1.55f), Color.Lerp(shell, Color.black, 0.55f));
                Piece(m, new Vector3(i * h * 0.5f, h * 1.5f, 0), new Vector3(kind == 2 ? 0.45f : 0.17f,
                    kind == 1 ? 0.31f : 0.12f, h * 1.46f), shell, i * (kind == 2 ? 34 : 14));
            }
        }

        private Transform CreatePackAnimal(Transform carrier)
        {
            // Use the same silhouette as the wild amber pack animal. The carrier owns
            // this child, so boarding a vehicle or disappearing into fog hides both.
            Transform t = new GameObject("Вьючный складень").transform;
            t.SetParent(carrier, false);
            t.localPosition = new Vector3(1.7f, -0.5f, -0.65f);
            t.localScale = new Vector3(0.7f / PersonSize.x, 0.7f / PersonSize.y, 0.7f / PersonSize.z);
            var model = new WildModel { body = t };
            Color amber = new Color(0.84f, 0.56f, 0.24f);
            Piece(model, new Vector3(0, 0.33f, 0), new Vector3(0.36f, 0.33f, 0.71f), amber);
            Piece(model, new Vector3(0, 0.37f, 0.4f), new Vector3(0.28f, 0.22f, 0.22f), amber);
            Piece(model, new Vector3(0, 0.54f, 0), new Vector3(0.42f, 0.17f, 0.45f), new Color(0.59f, 0.67f, 0.71f));
            for (int i = -1; i <= 1; i += 2)
                Piece(model, new Vector3(0.15f * i, 0.1f, 0), new Vector3(0.08f, 0.24f, 0.48f), Color.Lerp(amber, Color.black, 0.4f));
            return t;
        }

        private void AnimateWildlife(float dt)
        {
            wildClock += dt;
            foreach (WildModel m in wildlife)
            {
                if (!m.roaming || !m.body.gameObject.activeSelf) continue;
                float angle = wildClock * 0.63f + m.phase;
                Vector3 p = m.home + new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * (0.28f * cellSize);
                p.y = SurfaceHeight(p);
                m.body.position = p;
                m.body.rotation = Quaternion.Euler(0, angle * Mathf.Rad2Deg + 90, 0);
            }
        }
    }
}
