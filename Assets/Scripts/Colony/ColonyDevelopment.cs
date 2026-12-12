using System;

namespace ColonyPrototype
{

    public enum ResearchKind
    {
        FortifiedPositions, FieldPacks, ModularAssembly, EnrichedFood,
        LocalMaterials, Metallurgy, MachineTools, Mechanization, Electrification, Automation
    }

    public interface IColonyTerrainQuery
    {
        bool IsCellInsidePlayable(int cellX, int cellZ);
        bool IsCellImpassable(int cellX, int cellZ);
        float GetSlopeSpeedMultiplier(float cellX, float cellZ);
        string ValidateFootprintPlacement(float cellX, float cellZ, float sizeCellsX, float sizeCellsZ, bool checkVisibility);
    }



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
        internal readonly int Metal;
        internal readonly ResearchKind? Requires;
        internal readonly int CrewLimit;
        internal readonly int FoundationWork;
        internal readonly int AssemblyWork;

        internal int TotalWork => FoundationWork + AssemblyWork;

        internal BuildingPlan(string name, int materials, int crewLimit, int foundationWork, int assemblyWork,
            ResearchKind? requires = null, int metal = 0)
        {
            Name = name;
            Materials = materials;
            Metal = metal;
            Requires = requires;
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

        internal readonly ColonyRole Role;
        internal readonly BuildingKind? Site;
        internal readonly int Materials;
        internal readonly int RawMaterials;
        internal readonly int Metal;
        internal readonly bool RequiresPower;
        internal readonly string CostText;

        internal ResearchPlan(string name, string effect, ResearchKind? requires, int duration,
            ColonyRole role = ColonyRole.Civilian, BuildingKind? site = null, int materials = 0,
            int rawMaterials = 0, int metal = 0, int blueprintCost = 0, bool requiresPower = false)
        {
            Name = name;
            Effect = effect;
            Requires = requires;
            Duration = duration;
            Role = role;
            Site = site;
            Materials = materials;
            RawMaterials = rawMaterials;
            Metal = metal;
            BlueprintCost = blueprintCost;
            RequiresPower = requiresPower;

            var costs = new System.Collections.Generic.List<string>();
            if (materials > 0) costs.Add($"{materials} мат.");
            if (rawMaterials > 0) costs.Add($"{rawMaterials} сырья");
            if (metal > 0) costs.Add($"{metal} металла");
            if (blueprintCost > 0) costs.Add($"{blueprintCost} разведданных");
            CostText = costs.Count == 0 ? "Без расхода запасов" : string.Join(" · ", costs);
        }

        internal bool CanStart(ColonyRole role) => role == Role || role == ColonyRole.Solo;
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
            new BuildingPlan("Пищевой пресс", 10, 2, 5, 11, ResearchKind.EnrichedFood),
            new BuildingPlan("Модуль отдыха", 8, 2, 4, 8),
            new BuildingPlan("Участок добычи", 3, 1, 3, 5, ResearchKind.LocalMaterials),
            new BuildingPlan("Мастерская", 3, 1, 4, 6, ResearchKind.LocalMaterials),
            new BuildingPlan("Литейная", 6, 2, 5, 9, ResearchKind.Metallurgy),
            new BuildingPlan("Ветроустановка", 8, 2, 6, 10, ResearchKind.Electrification, metal: 4)
        };

        private static readonly ResearchPlan[] Research =
        {
            new ResearchPlan("Усиленные позиции", "+1 к стойкости защитников. Нужны данные о местных укреплениях.",
                null, 1, ColonyRole.Military, blueprintCost: 1),
            new ResearchPlan("Полевые ранцы", "+6 ед. к вместимости носильщика.",
                ResearchKind.LocalMaterials, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 2),
            new ResearchPlan("Сборные конструкции", "+50% к скорости работы строителей.",
                ResearchKind.LocalMaterials, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 4),
            new ResearchPlan("Обогащение пищи", "Открывает пищевой пресс. Улучшает питание и довольство.",
                ResearchKind.LocalMaterials, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 3),

            new ResearchPlan("Ремесленные мастерские", "Открывает добычу местного сырья и производство стройматериалов.",
                null, 1),
            new ResearchPlan("Литейное дело", "Открывает литейную. Она выплавляет металл из местного сырья.",
                ResearchKind.LocalMaterials, 2, site: BuildingKind.Workshop, materials: 4, rawMaterials: 4),
            new ResearchPlan("Станки и стандарты", "Мастерская выпускает на 1 материал больше за такт. Строители работают на 25% быстрее.",
                ResearchKind.Metallurgy, 3, site: BuildingKind.Workshop, materials: 4, metal: 3),
            new ResearchPlan("Механизация добычи", "Участок добычи выпускает 6 ед. сырья за такт вместо 4.",
                ResearchKind.MachineTools, 3, site: BuildingKind.Workshop, materials: 5, metal: 4),
            new ResearchPlan("Электрификация", "Открывает ветроустановку. С техником она даёт 2 ед. мощности.",
                ResearchKind.Mechanization, 4, site: BuildingKind.Workshop, materials: 6, metal: 5),
            new ResearchPlan("Автоматизация", "Мощность ускоряет оснащённые мастерские и литейные. При отключении они работают вручную.",
                ResearchKind.Electrification, 5, site: BuildingKind.Workshop, materials: 8, metal: 6, requiresPower: true)
        };

        internal const int WorkshopRawCost = 2;
        internal const int FoundryRawCost = 2;
        internal const int PowerPerGenerator = 2;
        internal const int AutomationWorkshopBonus = 2;
        internal const int AutomationFoundryBonus = 1;
        internal static int ResearchCount => Research.Length;

        internal static bool IsIndustry(BuildingKind kind) =>
            kind == BuildingKind.Quarry || kind == BuildingKind.Workshop ||
            kind == BuildingKind.Foundry || kind == BuildingKind.WindGenerator;

        internal static int QuarryOutput(ColonyState state) => state.HasResearch(ResearchKind.Mechanization) ? 6 : 4;
        internal static int WorkshopOutput(ColonyState state) => state.HasResearch(ResearchKind.MachineTools) ? 4 : 3;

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

        internal static string IndustryStage(ColonyState state)
        {
            for (int i = Research.Length - 1; i >= (int)ResearchKind.LocalMaterials; i--)
                if (state.HasResearch((ResearchKind)i))
                    return Research[i].Name;
            return "Высадка";
        }

        internal static string ResearchRequirement(ColonyState state, ResearchPlan plan)
        {
            if (plan.Requires.HasValue && !state.HasResearch(plan.Requires.Value))
                return $"Сначала «{GetResearch(plan.Requires.Value).Name}»";
            string blocker = ResearchWorkBlocker(state, plan);
            if (blocker != null)
                return blocker;
            if (state.materials < plan.Materials)
                return $"Нужно материалов: {plan.Materials}";
            if (state.rawMaterials < plan.RawMaterials)
                return $"Нужно местного сырья: {plan.RawMaterials}";
            if (state.metal < plan.Metal)
                return $"Нужно металла: {plan.Metal}";
            if (state.blueprints < plan.BlueprintCost)
                return "Нужны данные разведки";
            return null;
        }

        internal static string ResearchWorkBlocker(ColonyState state, ResearchPlan plan)
        {
            if (plan.Site.HasValue && !state.buildings.Exists(building =>
                building.kind == plan.Site.Value && building.IsComplete && building.industryWorkersPresent > 0))
                return "Нужна готовая мастерская с рабочим на месте";
            return plan.RequiresPower && state.industryPower == 0 ? "Нужна работающая ветроустановка" : null;
        }

        internal static bool BuildingUnlocked(ColonyState state, BuildingPlan plan) =>
            !plan.Requires.HasValue || state.HasResearch(plan.Requires.Value);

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
            if (!BuildingUnlocked(state, plan))
                return $"Сначала внедрите «{GetResearch(plan.Requires.Value).Name}».";
            if (state.buildings.Count >= MaxBuildings)
                return "Достигнут предел построек сценария.";
            if (footprint.Overlaps(Landing) || state.buildings.Exists(building => footprint.Overlaps(building.Footprint)))
                return "Постройка перекрывает другое здание или место высадки.";
            if (state.raidArea.IsClosed && state.raidArea.tiles.Exists(tile =>
                footprint.Overlaps(new ColonyFootprint(tile.x, tile.z))))
                return "По перекрытому участку нельзя вести стройку.";
            if (state.materials < plan.Materials)
                return $"Для проекта «{plan.Name}» нужно {plan.Materials} ед. материалов.";
            if (state.metal < plan.Metal)
                return $"Для проекта «{plan.Name}» нужно {plan.Metal} ед. металла.";
            return kind == BuildingKind.Housing ? HousingError(state) : null;
        }
    }
}
