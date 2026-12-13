using System;

namespace ColonyPrototype
{

    public enum ResearchKind
    {
        FortifiedPositions, FieldPacks, ModularAssembly, EnrichedFood,
        LocalMaterials, Metallurgy, MachineTools, Mechanization, Electrification, Automation,
        // Existing save files store the enum positions as bits in researchMask.
        SupportSlabs, ReinforcedPlatforms
    }

    public interface IColonyTerrainQuery
    {
        System.Collections.Generic.IReadOnlyList<ColonyTrail> RiverBanks { get; }
        bool IsCellInsidePlayable(int cellX, int cellZ);
        bool IsCellImpassable(int cellX, int cellZ);
        bool TryGetSilverCover(int cellX, int cellZ, out float meters);
        float GetSlopeSpeedMultiplier(float cellX, float cellZ);
        string ValidateFootprintPlacement(float cellX, float cellZ, float sizeCellsX, float sizeCellsZ, bool checkVisibility);
    }



    internal readonly struct ColonyFootprint
    {
        private const float EdgeTolerance = 0.0001f;
        internal readonly float X;
        internal readonly float Z;

        internal readonly int Width;
        internal readonly int Depth;
        internal readonly int Turns;

        internal ColonyFootprint(float x, float z, int width = 1, int depth = 1, int turns = 0)
        {
            X = x;
            Z = z;
            Width = width;
            Depth = depth;
            Turns = turns;
        }

        // Even spans straddle a cell boundary. Both ends of a snapped lot align with the grid.
        internal static ColonyFootprint At(BuildingPlan plan, float x, float z, bool snap, int turns)
        {
            int width = (turns & 1) == 0 ? plan.Width : plan.Depth;
            int depth = (turns & 1) == 0 ? plan.Depth : plan.Width;
            if (snap)
            {
                x = SnapCenter(x, width);
                z = SnapCenter(z, depth);
            }
            return new ColonyFootprint(x, z, width, depth, turns);
        }

        // Facing and threshold are shared by the model, preview, placement checks and both pathfinders.
        internal int FrontX => Turns == 1 ? -1 : Turns == 3 ? 1 : 0;
        internal int FrontZ => Turns == 0 ? -1 : Turns == 2 ? 1 : 0;
        internal int FacadeWidth => (Turns & 1) == 0 ? Width : Depth;
        internal int FacadeDepth => (Turns & 1) == 0 ? Depth : Width;
        internal const float WallCoverage = 0.92f;
        internal float DoorOffset => -0.2f * WallCoverage * FacadeWidth;
        internal float DoorX => X - FrontZ * DoorOffset + FrontX * FacadeDepth * WallCoverage * 0.5f;
        internal float DoorZ => Z + FrontX * DoorOffset + FrontZ * FacadeDepth * WallCoverage * 0.5f;
        internal int EntranceX => FrontX < 0 ? MinX - 1 : FrontX > 0 ? MaxX + 1 : (int)Math.Floor(DoorX + 0.5f);
        internal int EntranceZ => FrontZ < 0 ? MinZ - 1 : FrontZ > 0 ? MaxZ + 1 : (int)Math.Floor(DoorZ + 0.5f);
        internal bool CoversCell(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

        private static float SnapCenter(float value, int span) => span % 2 == 0
            ? (float)Math.Floor(value) + 0.5f : (float)Math.Floor(value + 0.5f);

        internal bool InsideMap => MinX >= 0 && MaxX < ColonySimulation.MapSize
            && MinZ >= 0 && MaxZ < ColonySimulation.MapSize;

        internal bool InsidePlayable(IColonyTerrainQuery terrain) =>
            Math.Abs(X) < int.MaxValue - Width && Math.Abs(Z) < int.MaxValue - Depth &&
            (terrain != null
                ? terrain.IsCellInsidePlayable(MinX, MinZ) && terrain.IsCellInsidePlayable(MaxX, MaxZ)
                : InsideMap);
        internal int MinX => (int)Math.Floor(X - (Width - 1) * 0.5f + EdgeTolerance);
        internal int MaxX => (int)Math.Ceiling(X + (Width - 1) * 0.5f - EdgeTolerance);
        internal int MinZ => (int)Math.Floor(Z - (Depth - 1) * 0.5f + EdgeTolerance);
        internal int MaxZ => (int)Math.Ceiling(Z + (Depth - 1) * 0.5f - EdgeTolerance);

        internal bool Overlaps(ColonyFootprint other) =>
            Math.Abs(X - other.X) < (Width + other.Width) * 0.5f - EdgeTolerance &&
            Math.Abs(Z - other.Z) < (Depth + other.Depth) * 0.5f - EdgeTolerance;

        internal bool HasEntranceAt(int x, int z) => x == EntranceX && z == EntranceZ;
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
        internal readonly int Width;
        internal readonly int Depth;
        internal readonly float HeightInPeople;
        internal readonly int ExcavationCm;
        internal readonly ResearchKind SurfaceDrawing;

        internal bool HeavyPlatform => SurfaceDrawing == ResearchKind.ReinforcedPlatforms;
        internal string SurfaceName => HeavyPlatform ? "Усиленная платформа" : "Опорная плита";
        internal int ExtraWork => HeavyPlatform ? ColonyDevelopment.PlatformWork : ColonyDevelopment.SlabWork;
        internal int WorkRequired(bool surface) => FoundationWork + AssemblyWork + (surface ? ExtraWork : 0);
        internal int CutDepthCm(bool surface) => surface ? 0 : ExcavationCm;

        internal BuildingPlan(string name, int materials, int crewLimit, int foundationWork, int assemblyWork,
            int width, int depth, float heightInPeople, int excavationCm, ResearchKind? requires = null, int metal = 0,
            ResearchKind surfaceDrawing = ResearchKind.SupportSlabs)
        {
            Name = name;
            Materials = materials;
            Metal = metal;
            Requires = requires;
            CrewLimit = crewLimit;
            FoundationWork = foundationWork;
            AssemblyWork = assemblyWork;
            Width = width;
            Depth = depth;
            HeightInPeople = heightInPeople;
            ExcavationCm = excavationCm;
            SurfaceDrawing = surfaceDrawing;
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
        internal readonly bool IsDrawing;
        internal float WorkSeconds => Duration * ColonySimulation.TickDuration;
        internal readonly string CostText;

        internal ResearchPlan(string name, string effect, ResearchKind? requires, int duration,
            ColonyRole role = ColonyRole.Civilian, BuildingKind? site = null, int materials = 0,
            int rawMaterials = 0, int metal = 0, int blueprintCost = 0, bool requiresPower = false, bool isDrawing = false)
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
            IsDrawing = isDrawing;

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
        internal const int SlabWork = 4;
        internal const int PlatformWork = 8;
        private static readonly ColonyFootprint Landing =
            new ColonyFootprint(ColonyLogistics.LandingX, ColonyLogistics.LandingZ);

        private static readonly BuildingPlan[] Buildings =
        {
            // Lot in cells, wall height in residents, excavation below the current surface in cm.
            new BuildingPlan("Жилой модуль", 10, 2, 6, 12, 4, 3, 3.4f, 10),
            new BuildingPlan("Ферма", 12, 2, 4, 10, 6, 4, 0.32f, 5),
            new BuildingPlan("Воинская часть", 16, 2, 8, 16, 2, 2, 2.45f, 35),
            new BuildingPlan("Дорога", 2, 1, 2, 3, 1, 1, 0.13f, 5),
            new BuildingPlan("Пищевой пресс", 10, 2, 5, 11, 2, 2, 2.2f, 25, ResearchKind.EnrichedFood),
            new BuildingPlan("Модуль отдыха", 8, 2, 4, 8, 3, 2, 1.65f, 10),
            new BuildingPlan("Участок добычи", 3, 1, 3, 5, 5, 4, 0.4f, 75, ResearchKind.LocalMaterials,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms),
            new BuildingPlan("Мастерская", 3, 1, 4, 6, 3, 3, 2.4f, 30, ResearchKind.LocalMaterials),
            new BuildingPlan("Литейная", 6, 2, 5, 9, 4, 3, 3.8f, 60, ResearchKind.Metallurgy,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms),
            new BuildingPlan("Ветроустановка", 8, 2, 6, 10, 3, 2, 6.5f, 55, ResearchKind.Electrification, metal: 4,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms),
            new BuildingPlan("Проектное бюро", 2, 1, 3, 5, 2, 2, 1.8f, 10)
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
                null, 1, isDrawing: true),
            new ResearchPlan("Литейное дело", "Открывает литейную. Она выплавляет металл из местного сырья.",
                ResearchKind.LocalMaterials, 2, rawMaterials: 4, isDrawing: true),
            new ResearchPlan("Станки и стандарты", "Мастерская выпускает на 1 материал больше за такт. Строители работают на 25% быстрее.",
                ResearchKind.Metallurgy, 3, metal: 3, isDrawing: true),
            new ResearchPlan("Механизация добычи", "Участок добычи выпускает 6 ед. сырья за такт вместо 4.",
                ResearchKind.MachineTools, 3, site: BuildingKind.Workshop, materials: 5, metal: 4),
            new ResearchPlan("Электрификация", "Открывает ветроустановку. С техником она даёт 2 ед. мощности.",
                ResearchKind.Mechanization, 4, site: BuildingKind.Workshop, materials: 6, metal: 5),
            new ResearchPlan("Автоматизация", "Мощность ускоряет оснащённые мастерские и литейные. При отключении они работают вручную.",
                ResearchKind.Electrification, 5, site: BuildingKind.Workshop, materials: 8, metal: 6, requiresPower: true),

            new ResearchPlan("Опорные плиты",
                $"Плиты подходят для воинской части, мастерской, пищевого пресса, жилья, фермы, бюро и модуля отдыха. Один строитель при 100% скорости тратит на монтаж ещё {SlabWork} с.",
                null, 1, isDrawing: true),
            new ResearchPlan("Усиленные платформы",
                $"Платформы подходят для участка добычи, литейной и ветроустановки. Один строитель при 100% скорости тратит на монтаж ещё {PlatformWork} с.",
                ResearchKind.SupportSlabs, 2, isDrawing: true)
        };

        internal const int WaterCapacity = 8;
        internal const int WaterReorder = 4;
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
            // The foundation drawings form a separate branch, independent of industry.
            for (int i = (int)ResearchKind.Automation; i >= (int)ResearchKind.LocalMaterials; i--)
                if (state.HasResearch((ResearchKind)i))
                    return Research[i].Name;
            return "Высадка";
        }

        internal static bool AllDrawingsReady(ColonyState state)
        {
            for (int i = 0; i < Research.Length; i++)
                if (Research[i].IsDrawing && !state.HasResearch((ResearchKind)i))
                    return false;
            return true;
        }

        internal static string ResearchRequirement(ColonyState state, ResearchPlan plan)
        {
            if (plan.Requires.HasValue && !state.HasResearch(plan.Requires.Value))
                return $"Сначала «{GetResearch(plan.Requires.Value).Name}»";
            // An assigned drafter may still be walking to the office when the order is placed.
            string blocker = plan.IsDrawing ? DrawingRequirement(state) : ResearchWorkBlocker(state, plan);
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

        private static string DrawingRequirement(ColonyState state)
        {
            bool built = false;
            foreach (ColonyBuilding office in state.buildings)
            {
                if (office.kind != BuildingKind.DesignOffice || !office.IsComplete)
                    continue;
                built = true;
                if (office.designerId > 0)
                    return null;
            }
            return built ? "Назначьте жителя в проектное бюро" : "Постройте проектное бюро";
        }

        internal static string ResearchWorkBlocker(ColonyState state, ResearchPlan plan)
        {
            if (plan.IsDrawing && state.researchEndsAtTick == 0)
                return DrawingRequirement(state) ?? (state.drawingRatePercent > 0
                    ? null : "Ждём прибытия проектировщика в бюро");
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

        internal static bool HasClearEntrance(ColonyState state, ColonyFootprint lot, IColonyTerrainQuery terrain)
        {
            int x = lot.EntranceX;
            int z = lot.EntranceZ;
            var approach = new ColonyFootprint(x, z);
            if (!approach.InsidePlayable(terrain) || (terrain != null && terrain.IsCellImpassable(x, z)))
                return false;
            foreach (ColonyBuilding other in state.buildings)
                if ((!other.IsComplete || other.kind != BuildingKind.Road) && other.Footprint.CoversCell(x, z))
                    return false;
            return true;
        }

        internal static string PlacementError(ColonyState state, BuildingKind kind, ColonyFootprint footprint,
            bool surfaceFoundation, IColonyTerrainQuery terrain = null, bool checkVisibility = true)
        {
            BuildingPlan plan = GetBuilding(kind);
            if (plan == null)
                return "Неизвестный тип постройки.";

            if (!footprint.InsidePlayable(terrain))
                return "Постройка выходит за пределы доступной территории.";
            if (terrain != null)
            {
                string terrainError = terrain.ValidateFootprintPlacement(footprint.X, footprint.Z, footprint.Width, footprint.Depth, checkVisibility);
                if (terrainError != null)
                    return terrainError;
            }
            if (!BuildingUnlocked(state, plan))
            {
                ResearchPlan required = GetResearch(plan.Requires.Value);
                return required.IsDrawing ? $"Сначала подготовьте чертёж «{required.Name}»."
                    : $"Сначала внедрите «{required.Name}».";
            }
            if (surfaceFoundation && !state.HasResearch(plan.SurfaceDrawing))
                return $"Для строительства без выемки нужен чертёж «{GetResearch(plan.SurfaceDrawing).Name}».";
            if (state.buildings.Count >= MaxBuildings)
                return "Достигнут предел построек сценария.";
            if (footprint.Overlaps(Landing) || state.buildings.Exists(building => footprint.Overlaps(building.Footprint)))
                return "Постройка перекрывает другое здание или место высадки.";
            if (!HasClearEntrance(state, footprint, terrain))
                return "Нет места перед входом. Нажмите R или сдвиньте постройку.";
            foreach (ColonyBuilding other in state.buildings)
            {
                if (other.kind == BuildingKind.Road && other.IsComplete)
                    continue;
                ColonyFootprint lot = other.Footprint;
                if (footprint.CoversCell(lot.EntranceX, lot.EntranceZ))
                    return $"Постройка перекрывает вход в «{GetBuilding(other.kind).Name}».";
            }
            if (state.raidArea.IsClosed && state.raidArea.tiles.Exists(tile =>
                footprint.HasEntranceAt(tile.x, tile.z) || footprint.Overlaps(new ColonyFootprint(tile.x, tile.z))))
                return "По перекрытому участку нельзя вести стройку.";
            if (state.materials < plan.Materials)
                return $"Для проекта «{plan.Name}» нужно {plan.Materials} ед. материалов.";
            if (state.metal < plan.Metal)
                return $"Для проекта «{plan.Name}» нужно {plan.Metal} ед. металла.";
            return kind == BuildingKind.Housing ? HousingError(state) : null;
        }
    }
}
