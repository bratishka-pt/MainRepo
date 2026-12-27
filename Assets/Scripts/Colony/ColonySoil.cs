using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    [Serializable]
    public sealed class SilverDust
    {
        public float x, z, radius;
        public float secondsLeft;
        public const float Lifetime = 12f;
        public const float Recovery = 24f;

        public bool Contains(float px, float pz)
        {
            float dx = px - x, dz = pz - z;
            return dx * dx + dz * dz <= radius * radius;
        }

        internal bool Covers(ColonyFootprint lot) =>
            Contains(Math.Clamp(x, lot.X - lot.Width * 0.5f, lot.X + lot.Width * 0.5f),
                     Math.Clamp(z, lot.Z - lot.Depth * 0.5f, lot.Z + lot.Depth * 0.5f));
    }

    [Serializable]
    public sealed class ColonySoilState
    {
        public const float CrustMeters = 0.15f;
        public int terrainRevision;
        public List<long> brokenCells = new List<long>();
        public List<SilverDust> clouds = new List<SilverDust>();
        // Protective mats suppress wind erosion. They do not reconstruct the geological crust.
        public List<long> protectedCells = new List<long>();
        [NonSerialized] private HashSet<long> mats;
        internal bool IsProtected(long key)
        {
            mats ??= new HashSet<long>(protectedCells ??= new List<long>());
            return mats.Contains(key);
        }

        internal int CoverGround(ColonyBuilding preserve, int capacity)
        {
            int treated = 0;
            int region = FrontierState.Region(preserve.Footprint.X);
            foreach (long cell in brokenCells)
            {
                if (treated >= capacity) break;
                int x = (int)cell, z = (int)(cell >> 32);
                if (FrontierState.Region(x) != region || IsProtected(cell) || DustAt(x, z)) continue;
                mats.Add(cell);
                protectedCells.Add(cell);
                treated++;
            }
            return treated;
        }
        [NonSerialized] private HashSet<long> opened;

        internal bool IsBroken(long key)
        {
            if (opened == null)
                opened = new HashSet<long>(brokenCells);
            return opened.Contains(key);
        }

        // Dry ore processing releases new dust even on a previously opened site.
        // It must not change the recorded foundation cuts or consume another intact crust cell.
        internal void EmitMiningDust(ColonyFootprint lot)
        {
            clouds.Add(new SilverDust
            {
                x = lot.X, z = lot.Z, secondsLeft = SilverDust.Lifetime,
                radius = 1.5f + 0.5f * (float)Math.Sqrt(lot.Width * lot.Width + lot.Depth * lot.Depth)
            });
        }

        internal bool Fracture(SoilSurvey survey)
        {
            if (!survey.Hazard)
                return false;
            if (opened == null)
                opened = new HashSet<long>(brokenCells);
            bool changed = false;
            foreach (long cell in survey.Breaks)
            {
                if (IsProtected(cell))
                {
                    mats.Remove(cell);
                    protectedCells.Remove(cell);
                    changed = true;
                }
                if (!opened.Add(cell)) continue;
                brokenCells.Add(cell);
                changed = true;
            }
            if (!changed) return false;
            clouds.Add(new SilverDust
            {
                x = survey.CenterX, z = survey.CenterZ, radius = survey.Radius,
                secondsLeft = SilverDust.Lifetime
            });
            return true;
        }

        internal float DustAt(ColonyFootprint lot)
        {
            float left = 0f;
            foreach (SilverDust cloud in clouds)
                if (cloud.Covers(lot))
                    left = Math.Max(left, cloud.secondsLeft);
            return left;
        }

        internal bool DustAt(float x, float z)
        {
            foreach (SilverDust cloud in clouds)
                if (cloud.Contains(x, z))
                    return true;
            return false;
        }

        internal static bool Outdoors(ColonyBuilding site) => !site.IsComplete ||
            site.kind == BuildingKind.Farm || site.kind == BuildingKind.Quarry || site.kind == BuildingKind.WindGenerator;

        internal bool Advance(float seconds)
        {
            bool expired = false;
            for (int i = clouds.Count - 1; i >= 0; i--)
            {
                clouds[i].secondsLeft -= seconds;
                if (clouds[i].secondsLeft > 0f)
                    continue;
                clouds.RemoveAt(i);
                expired = true;
            }
            return expired;
        }
    }

    // One scratch survey for a whole lot or brush. Preview never opens a cell.
    internal sealed class SoilSurvey
    {
        internal readonly List<long> Breaks = new List<long>();
        private int minX, minZ, maxX, maxZ;
        private bool cut, silver, alreadyOpen, matAtRisk;
        internal float MinCover { get; private set; }
        internal bool Hazard => Breaks.Count > 0;
        internal float CenterX => (minX + maxX) * 0.5f;
        internal float CenterZ => (minZ + maxZ) * 0.5f;
        internal float Radius
        {
            get
            {
                float w = maxX - minX + 1, d = maxZ - minZ + 1;
                return 1.5f + 0.5f * (float)Math.Sqrt(w * w + d * d);
            }
        }

        internal void Clear()
        {
            Breaks.Clear();
            minX = minZ = int.MaxValue;
            maxX = maxZ = int.MinValue;
            cut = silver = alreadyOpen = matAtRisk = false;
            MinCover = float.MaxValue;
        }

        internal void Foundation(ColonySoilState soil, IColonyTerrainQuery terrain, ColonyFootprint lot, int excavationCm)
        {
            Clear();
            if (excavationCm <= 0)
                return;
            for (int z = lot.MinZ; z <= lot.MaxZ; z++)
                for (int x = lot.MinX; x <= lot.MaxX; x++)
                    Sample(soil, terrain, x, z, excavationCm / 100f);
        }

        internal void Sample(ColonySoilState soil, IColonyTerrainQuery terrain, int x, int z, float removal)
        {
            if (removal <= 0.0001f)
                return;
            cut = true;
            long key = ((long)z << 32) | (uint)x;
            bool protectedSite = soil.IsProtected(key);
            float cover = ColonySoilState.CrustMeters;
            if (!protectedSite && terrain != null && !terrain.TryGetSilverCover(x, z, out cover))
                return;
            if (!protectedSite && (soil.IsBroken(key) || cover <= 0.0001f))
            {
                alreadyOpen = true;
                return;
            }
            silver = true;
            MinCover = Math.Min(MinCover, cover);
            if (removal + 0.0001f < cover)
                return;

            matAtRisk |= protectedSite;
            Breaks.Add(key);
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }

        internal string Describe(ColonyState state)
        {
            if (!cut)
                return "Без выемки · корка не пострадает";
            if (!silver)
                return alreadyOpen ? "Корка уже вскрыта · нового выброса не будет" : "Выемка не затронет серебряную корку";
            if (!Hazard)
                return $"До рыхлого слоя от {MinCover * 100f:0.#} см · без выброса пыли";

            float x = CenterX, z = CenterZ, r = Radius;
            bool trail = false;
            foreach (ColonyTrail tile in state.logistics.trails)
            {
                float dx = tile.x - x, dz = tile.z - z;
                if (dx * dx + dz * dz > r * r)
                    continue;
                trail = true;
                break;
            }
            string warning = (matAtRisk ? " · сорвёт защитное покрытие" : "") + (trail ? " · заденет тропу" : "");
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind == BuildingKind.Road)
                    continue;
                ColonyFootprint lot = building.Footprint;
                float dx = lot.EntranceX - x, dz = lot.EntranceZ - z;
                if (dx * dx + dz * dz > r * r)
                    continue;
                warning += " · перекроет вход";
                break;
            }
            string hazard = matAtRisk ? "Повторное вскрытие грунта" : "Вскроется серебряная корка";
            return $"{hazard} · до рыхлого слоя от {MinCover * 100f:0.#} см · пыль на {SilverDust.Lifetime:0} с{warning}";
        }
    }
}
