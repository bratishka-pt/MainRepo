using System;

namespace ColonyPrototype
{
    public interface IColonyTerrainQuery
    {
        bool IsCellInsidePlayable(int cellX, int cellZ);
        bool IsCellImpassable(int cellX, int cellZ);
        float GetSlopeSpeedMultiplier(float cellX, float cellZ);
        string ValidateFootprintPlacement(float cellX, float cellZ, float sizeCellsX, float sizeCellsZ, bool checkVisibility);
    }

    public enum ResearchKind { FortifiedPositions, FieldPacks, ModularAssembly, EnrichedFood }

    internal readonly struct ColonyFootprint
    {
        private const float EdgeTolerance = 0.0001f;
        internal readonly float X;
        internal readonly float Z;

        internal ColonyFootprint(float x, float z)
        {
            X = x;
            Z = z;
        }

        internal bool InsideMap => X >= 0f && X <= ColonySimulation.MapSize - 1
            && Z >= 0f && Z <= ColonySimulation.MapSize - 1;

        internal bool InsidePlayable(IColonyTerrainQuery terrain) =>
            terrain != null
                ? terrain.IsCellInsidePlayable(MinX, MinZ) && terrain.IsCellInsidePlayable(MaxX, MaxZ)
                : InsideMap;
        internal int MinX => (int)Math.Floor(X + EdgeTolerance);
        internal int MaxX => (int)Math.Ceiling(X - EdgeTolerance);
        internal int MinZ => (int)Math.Floor(Z + EdgeTolerance);
        internal int MaxZ => (int)Math.Ceiling(Z - EdgeTolerance);

        internal bool Overlaps(ColonyFootprint other) =>
            Math.Abs(X - other.X) < 1f - EdgeTolerance && Math.Abs(Z - other.Z) < 1f - EdgeTolerance;

        internal bool HasEntranceAt(int x, int z) =>
            ((x == MinX - 1 || x == MaxX + 1) && z >= MinZ && z <= MaxZ)
            || ((z == MinZ - 1 || z == MaxZ + 1) && x >= MinX && x <= MaxX);
    }

    internal sealed class BuildingPlan
    {
        internal readonly string Name;
        internal readonly int Materials;
        internal readonly int CrewLimit;
        internal readonly int FoundationWork;
        internal readonly int AssemblyWork;

        internal int TotalWork => FoundationWork + AssemblyWork;

        internal BuildingPlan(string name, int materials, int crewLimit, int foundationWork, int assemblyWork)
        {
            Name = name;
            Materials = materials;
            CrewLimit = crewLimit;
            FoundationWork = foundationWork;
            AssemblyWork = assemblyWork;
        }
    }

    internal sealed class ResearchPlan
    {
        internal readonly string Name;
        internal readonly string Effect;
        internal readonly ResearchKind? Requires;
        internal readonly int Duration;
        internal readonly int BlueprintCost;

        internal ResearchPlan(string name, string effect, ResearchKind? requires, int duration, int blueprintCost = 1)
        {
            Name = name;
            Effect = effect;
            Requires = requires;
            Duration = duration;
            BlueprintCost = blueprintCost;
        }
    }

    internal static class ColonyDevelopment
    {
        private const int MaxBuildings = 160;
        private static readonly ColonyFootprint Landing =
            new ColonyFootprint(ColonyLogistics.LandingX, ColonyLogistics.LandingZ);

        private static readonly BuildingPlan[] Buildings =
        {
            new BuildingPlan("Жилой модуль", 10, 2, 6, 12),
            new BuildingPlan("Ферма", 12, 2, 4, 10),
            new BuildingPlan("Блокпост", 16, 2, 8, 16),
            new BuildingPlan("Дорога", 2, 1, 2, 3),
            new BuildingPlan("Пищевой пресс", 10, 2, 5, 11),
            new BuildingPlan("Модуль отдыха", 8, 2, 4, 8)
        };

        private static readonly ResearchPlan[] Research =
        {
            new ResearchPlan("Усиленные позиции", "+1 к стойкости каждого защитника в бою", null, 1),
            new ResearchPlan("Полевые ранцы", "+6 ед. к вместимости носильщика", ResearchKind.FortifiedPositions, 2),
            new ResearchPlan("Сборные конструкции", "+50% к скорости работы строителей", ResearchKind.FortifiedPositions, 2),
            new ResearchPlan("Обогащение пищи", "Открывает пищевой пресс. Улучшает питание и довольство.",
                ResearchKind.FortifiedPositions, duration: 2, blueprintCost: 1)
        };

        internal static BuildingPlan GetBuilding(BuildingKind kind)
        {
            int index = (int)kind;
            return index >= 0 && index < Buildings.Length ? Buildings[index] : null;
        }

        internal static ResearchPlan GetResearch(ResearchKind kind)
        {
            int index = (int)kind;
            return index >= 0 && index < Research.Length ? Research[index] : null;
        }

        internal static string ResearchRequirement(ColonyState state, ResearchPlan plan)
        {
            if (plan.Requires.HasValue && !state.HasResearch(plan.Requires.Value))
                return $"Сначала «{GetResearch(plan.Requires.Value).Name}»";
            return null;
        }

        internal static string HousingError(ColonyState state)
        {
            if (state.population <= ColonySimulation.HousingResidents)
                return "После оплаты жилого модуля в колонии должен остаться хотя бы один житель.";
            int available = 0;
            foreach (ColonyPerson person in state.logistics.people)
                if (!person.detached && ++available >= ColonySimulation.HousingResidents)
                    return null;
            return "Дождитесь возвращения жителей с задания.";
        }

        internal static string PlacementError(ColonyState state, BuildingKind kind, ColonyFootprint footprint,
            IColonyTerrainQuery terrain = null, bool checkVisibility = true)
        {
            BuildingPlan plan = GetBuilding(kind);
            if (plan == null)
                return "Неизвестный тип постройки.";
            if (!footprint.InsidePlayable(terrain))
                return "Постройка выходит за пределы доступной территории.";
            if (terrain != null)
            {
                string terrainError = terrain.ValidateFootprintPlacement(footprint.X, footprint.Z, 1f, 1f, checkVisibility);
                if (terrainError != null)
                    return terrainError;
            }
            if (kind == BuildingKind.BrickPress && !state.HasResearch(ResearchKind.EnrichedFood))
                return "Сначала изучите обогащение пищи.";
            if (state.buildings.Count >= MaxBuildings)
                return "Достигнут предел построек сценария.";
            if (footprint.Overlaps(Landing) || state.buildings.Exists(building => footprint.Overlaps(building.Footprint)))
                return "Постройка перекрывает другое здание или место высадки.";
            if (state.raidArea.IsClosed && state.raidArea.tiles.Exists(tile =>
                footprint.Overlaps(new ColonyFootprint(tile.x, tile.z))))
                return "По перекрытому участку нельзя вести стройку.";
            if (state.materials < plan.Materials)
                return $"Для проекта «{plan.Name}» нужно {plan.Materials} ед. материалов.";
            return kind == BuildingKind.Housing ? HousingError(state) : null;
        }
    }
}
