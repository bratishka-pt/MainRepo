using System;

namespace ColonyPrototype
{

    public enum ResearchKind
    {
        FortifiedPositions, FieldPacks, ModularAssembly, EnrichedFood,
        LocalMining, Metallurgy, MachineTools, Mechanization, Electrification, Automation,
        // Existing save files store the enum positions as bits in researchMask.
        SupportSlabs, ReinforcedPlatforms,
        Distribution, Waterworks, Sanitation, DistrictHeating, CleanAir, Communications, Recovery, Freight, Transit,
        Storage, FieldBiology, Husbandry, Precision, Circuits, LocalMachinery, MotorWorks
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
        internal readonly int Bricks;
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

        internal BuildingPlan(string name, int bricks, int crewLimit, int foundationWork, int assemblyWork,
            int width, int depth, float heightInPeople, int excavationCm, ResearchKind? requires = null, int metal = 0,
            ResearchKind surfaceDrawing = ResearchKind.SupportSlabs, int materials = 0)
        {
            Name = name;
            Bricks = bricks;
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
        internal readonly int RawOre;
        internal readonly int Metal;
        internal readonly bool RequiresPower;
        internal readonly bool IsDrawing;
        internal float WorkSeconds => Duration * ColonySimulation.TickDuration;
        internal readonly string CostText;

        internal ResearchPlan(string name, string effect, ResearchKind? requires, int duration,
            ColonyRole role = ColonyRole.Civilian, BuildingKind? site = null, int materials = 0,
            int rawOre = 0, int metal = 0, int blueprintCost = 0, bool requiresPower = false, bool isDrawing = false)
        {
            Name = name;
            Effect = effect;
            Requires = requires;
            Duration = duration;
            Role = role;
            Site = site;
            Materials = materials;
            RawOre = rawOre;
            Metal = metal;
            BlueprintCost = blueprintCost;
            RequiresPower = requiresPower;
            IsDrawing = isDrawing;

            var costs = new System.Collections.Generic.List<string>();
            if (materials > 0) costs.Add($"{materials} строймат.");
            if (rawOre > 0) costs.Add($"{rawOre} сырья");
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
            new BuildingPlan("Жилой модуль", 200, 2, 6, 12, 4, 3, 3.4f, 10),
            new BuildingPlan("Ферма", 120, 2, 4, 10, 6, 4, 0.32f, 5),
            new BuildingPlan("Воинская часть", 500, 2, 8, 16, 2, 2, 2.45f, 35),
            new BuildingPlan("Дорога", 0, 1, 2, 3, 1, 1, 0.13f, 5, materials: 2),
            new BuildingPlan("Пищевой пресс", 0, 2, 5, 11, 2, 2, 2.2f, 25, ResearchKind.EnrichedFood, materials: 10),
            new BuildingPlan("Модуль отдыха", 300, 2, 4, 8, 3, 2, 1.65f, 10),
            new BuildingPlan("Шахта", 0, 1, 3, 5, 5, 4, 0.4f, 75, ResearchKind.LocalMining,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms, materials: 3),
            new BuildingPlan("Глиняный карьер", 150, 2, 4, 8, 4, 3, 0.4f, 35),
            new BuildingPlan("Литейная", 0, 2, 5, 9, 4, 3, 3.8f, 60, ResearchKind.Metallurgy,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms, materials: 6),
            new BuildingPlan("Ветроустановка", 0, 2, 6, 10, 3, 2, 6.5f, 55, ResearchKind.Electrification, metal: 4,
                surfaceDrawing: ResearchKind.ReinforcedPlatforms, materials: 8),
            new BuildingPlan("Проектное бюро", 0, 1, 3, 5, 2, 2, 1.8f, 10, materials: 2),
            new BuildingPlan("Кирпичный завод", 400, 2, 6, 12, 4, 4, 2.6f, 30),
            new BuildingPlan("Мастерская", 0, 1, 4, 6, 3, 3, 2.4f, 30, ResearchKind.LocalMining, materials: 3),
            new BuildingPlan("Госпиталь", 70, 2, 5, 10, 4, 3, 2.2f, 15, materials: 4),
            new BuildingPlan("Укрепление", 45, 2, 4, 6, 2, 1, 1.15f, 15, materials: 2),
            new BuildingPlan("Речная насосная", 0, 2, 4, 6, 3, 2, 1.45f, 20, ResearchKind.Waterworks, materials: 4, metal: 1),
            new BuildingPlan("Очистные сооружения", 0, 2, 5, 9, 4, 3, 1.2f, 25, ResearchKind.Sanitation, materials: 5, metal: 2),
            new BuildingPlan("Электрокотельная", 0, 2, 5, 8, 3, 3, 2.4f, 15, ResearchKind.DistrictHeating, materials: 5, metal: 2),
            new BuildingPlan("Фильтровентиляция", 0, 2, 5, 8, 3, 2, 2.3f, 10, ResearchKind.CleanAir, materials: 4, metal: 2),
            new BuildingPlan("Узел связи", 0, 1, 3, 6, 2, 2, 2.3f, 10, ResearchKind.Communications, materials: 3, metal: 1),
            new BuildingPlan("Сортировочная станция", 0, 2, 5, 9, 4, 3, 2.2f, 20, ResearchKind.Recovery, materials: 5, metal: 2),
            new BuildingPlan("Транспортное депо", 0, 2, 6, 10, 4, 3, 2.1f, 15, ResearchKind.Freight, materials: 6, metal: 3),
            new BuildingPlan("Распределительный узел", 0, 1, 1, 2, 1, 1, 1.1f, 5, ResearchKind.Distribution, materials: 1),
            new BuildingPlan("Районный склад", 15, 2, 4, 6, 4, 3, 1.8f, 10, ResearchKind.Storage, materials: 2),
            new BuildingPlan("Питомник", 12, 2, 4, 6, 4, 4, 1.4f, 5, ResearchKind.Husbandry, materials: 3),
            new BuildingPlan("Цех точных деталей", 0, 2, 5, 9, 4, 3, 1.8f, 20, ResearchKind.Precision, metal: 2, materials: 6),
            new BuildingPlan("Завод электроники", 0, 3, 6, 10, 4, 4, 2f, 25, ResearchKind.Circuits, metal: 3, materials: 6),
            new BuildingPlan("Сборочный завод", 0, 3, 8, 12, 5, 4, 2.4f, 30, ResearchKind.LocalMachinery, metal: 4, materials: 8)
        };

        private static readonly ResearchPlan[] Research =
        {
            new ResearchPlan("Усиленные позиции", "Улучшает защиту возле построенных укреплений. Нужны данные разведки.",
                null, 1, ColonyRole.Military, blueprintCost: 1),
            new ResearchPlan("Полевые ранцы", "+6 ед. к вместимости носильщика.",
                ResearchKind.LocalMining, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 2),
            new ResearchPlan("Сборные конструкции", "+50% к скорости работы строителей.",
                ResearchKind.LocalMining, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 4),
            new ResearchPlan("Обогащение пищи", "Открывает пищевой пресс. Улучшает питание и довольство.",
                ResearchKind.LocalMining, 2, ColonyRole.Military, BuildingKind.Workshop, materials: 3),

            new ResearchPlan("Ремесленные мастерские", "Открывает шахту и мастерскую. Шахта добывает сырьё, мастерская превращает его в стройматериалы.",
                null, 1, isDrawing: true),
            new ResearchPlan("Литейное дело", "Открывает литейную. Она выплавляет металл из местного сырья.",
                ResearchKind.LocalMining, 2, rawOre: 4, isDrawing: true),
            new ResearchPlan("Станки и стандарты", "Мастерская выпускает 4 стройматериала за такт вместо 3. Строители работают на 25% быстрее.",
                ResearchKind.Metallurgy, 3, metal: 3, isDrawing: true),
            new ResearchPlan("Механизация добычи", "Шахта добывает 6 ед. сырья за такт вместо 4.",
                ResearchKind.MachineTools, 3, site: BuildingKind.Workshop, materials: 5, metal: 4),
            new ResearchPlan("Электрификация", "Открывает ветроустановку. С техником она даёт 6 ед. мощности. Проложите линию от неё к потребителям.",
                ResearchKind.Mechanization, 4, site: BuildingKind.Workshop, materials: 6, metal: 5),
            new ResearchPlan("Автоматизация", "С питанием мастерская даёт ещё 2 ед. стройматериалов за такт, литейная — 1 ед. металла. Без питания обе работают вручную.",
                ResearchKind.Electrification, 5, site: BuildingKind.Workshop, materials: 8, metal: 6, requiresPower: true),

            new ResearchPlan("Опорные плиты",
                $"Плиты подходят для воинской части, мастерской, глиняного карьера, кирпичного завода, пищевого пресса, жилья, фермы, бюро и модуля отдыха. Один строитель при 100% скорости тратит на монтаж ещё {SlabWork} с.",
                null, 1, isDrawing: true),
            new ResearchPlan("Усиленные платформы",
                $"Платформы подходят для шахты, литейной и ветроустановки. Один строитель при 100% скорости тратит на монтаж ещё {PlatformWork} с.",
                ResearchKind.SupportSlabs, 2, isDrawing: true),
            new ResearchPlan("Городские сети", "Распределительные узлы и подземная прокладка. Надземные линии обходятся без вскрытия корки.",
                ResearchKind.LocalMining, 1, isDrawing: true),
            new ResearchPlan("Водопровод", "Насосная у реки снабжает жильё, шахты, фермы и котельные. Для работы нужен ток.",
                ResearchKind.Distribution, 2, isDrawing: true),
            new ResearchPlan("Канализация", "Очистные сооружения принимают стоки домов и госпиталей. Нужен ток.",
                ResearchKind.Waterworks, 2, isDrawing: true),
            new ResearchPlan("Теплоснабжение", "Котельная расходует электричество и воду. Тепло защищает жильё от похолоданий.",
                ResearchKind.Waterworks, 2, isDrawing: true),
            new ResearchPlan("Чистый воздух", "Вентиляционные каналы снижают последствия пыли и ускоряют восстановление.",
                ResearchKind.DistrictHeating, 3, site: BuildingKind.Workshop, materials: 3, metal: 1, requiresPower: true),
            new ResearchPlan("Проводная связь", "Узел связи ускоряет проектирование на 25% и помогает сглаживать общественные конфликты.",
                ResearchKind.Electrification, 2, site: BuildingKind.Workshop, materials: 2, metal: 1),
            new ResearchPlan("Переработка мусора", "Сортировочная станция возвращает один стройматериал из 8 единиц твёрдых отходов.",
                ResearchKind.Sanitation, 3, site: BuildingKind.Workshop, materials: 3, metal: 1),
            new ResearchPlan("Грузовые маршруты", "Депо выпускает грузовики. Они перевозят носильщиков вместе с их грузами по проложенным дорогам.",
                ResearchKind.Mechanization, 3, site: BuildingKind.Workshop, materials: 4, metal: 2),
            new ResearchPlan("Пассажирские линии", "Открывает автобусы для поездок жителей между остановками.",
                ResearchKind.Freight, 2, site: BuildingKind.Workshop, materials: 3, metal: 2),
            new ResearchPlan("Складское дело", "Районные склады и автоматический вывоз избытков с корабля.",
                ResearchKind.LocalMining, 1, isDrawing: true),
            new ResearchPlan("Полевая биология", "Учёт стад по районам и восстановление мест обитания через бюджет администрации.",
                null, 2, isDrawing: true),
            new ResearchPlan("Приручение", "Питомники для четырёх местных видов. Стаду нужны корм и смотритель.",
                ResearchKind.FieldBiology, 2, isDrawing: true),
            new ResearchPlan("Точные детали", "Электрический цех выпускает компоненты из металла и стройматериалов.",
                ResearchKind.Electrification, 3, site: BuildingKind.Workshop, materials: 4, metal: 2, requiresPower: true),
            new ResearchPlan("Микроэлектроника", "Завод электроники собирает управляющие платы из деталей и металла.",
                ResearchKind.Precision, 3, site: BuildingKind.Workshop, materials: 4, metal: 2, requiresPower: true),
            new ResearchPlan("Свои станки", "Сборочный завод выпускает станки. Они заменяют земную оснастку мастерских и литейных.",
                ResearchKind.Circuits, 4, site: BuildingKind.Workshop, materials: 4, metal: 2, requiresPower: true),
            new ResearchPlan("Транспортное машиностроение", "Второй режим сборочного завода. Местные машины расширяют парк депо.",
                ResearchKind.LocalMachinery, 4, site: BuildingKind.Workshop, materials: 4, metal: 2, requiresPower: true)
        };

        internal const int WaterCapacity = 8;
        internal const int WaterReorder = 4;
        internal const int FactoryRawCost = 2;
        internal const int PowerPerGenerator = 6;
        internal const int AutomationWorkshopBonus = 2;
        internal const int AutomationFoundryBonus = 1;
        internal static int ResearchCount => Research.Length;

        internal static bool IsIndustry(BuildingKind kind) =>
            kind == BuildingKind.Quarry || IsFactory(kind) || kind == BuildingKind.WindGenerator ||
            CityGrid.Plant(kind) || CargoStock.Factory(kind) || kind == BuildingKind.Preserve;

        internal static bool IsFactory(BuildingKind kind) =>
            kind == BuildingKind.Workshop || kind == BuildingKind.Foundry;

        internal static int WorkshopOutput(ColonyState state) => state.HasResearch(ResearchKind.MachineTools) ? 4 : 3;

        internal static int QuarryOutput(ColonyState state) => state.HasResearch(ResearchKind.Mechanization) ? 6 : 4;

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
            for (int i = (int)ResearchKind.MotorWorks; i >= (int)ResearchKind.Precision; i--)
                if (state.HasResearch((ResearchKind)i))
                    return Research[i].Name;
            // The foundation drawings form a separate branch, independent of industry.
            for (int i = (int)ResearchKind.Automation; i >= (int)ResearchKind.LocalMining; i--)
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
                return $"Нужно стройматериалов: {plan.Materials}";
            if (state.rawOre < plan.RawOre)
                return $"Нужно местного сырья: {plan.RawOre}";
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
            return plan.RequiresPower && !state.buildings.Exists(b => b.kind == BuildingKind.Workshop &&
                b.IsComplete && b.industryWorkersPresent > 0 && b.Served(ServiceKind.Power))
                ? "Подключите работающую мастерскую к ветроустановке" : null;
        }

        internal static bool BuildingUnlocked(ColonyState state, BuildingPlan plan) =>
            !plan.Requires.HasValue || state.HasResearch(plan.Requires.Value);

        internal static int BrickPrice(ColonyState state, BuildingKind kind)
        {
            bool first = (kind == BuildingKind.ClayPit && !state.pitBuilt) ||
                         (kind == BuildingKind.BrickFactory && !state.factoryBuilt);
            return first && !state.buildings.Exists(b => b.kind == kind)
                ? 0 : GetBuilding(kind).Bricks;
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
            if (kind == BuildingKind.Pump && !CityGrid.RiverNear(terrain, footprint))
                return "Постройте насосную в пределах 6 клеток от берега.";
            if (kind != BuildingKind.Road && CityGrid.CrossesLine(state, footprint))
                return "Здесь проходит коммуникация. Сначала перенесите линию в разделе «Сети».";
            if (state.buildings.Count >= MaxBuildings)
                return "Достигнут предел построек сценария.";
            if (footprint.Overlaps(Landing) || state.buildings.Exists(building => footprint.Overlaps(building.Footprint)))
                return "Постройка перекрывает другое здание или место высадки.";
            if (state.border != null && state.border.settlements.Exists(s =>
                Math.Abs(footprint.X - s.x) < footprint.Width * 0.5f + 2 && Math.Abs(footprint.Z - s.z) < footprint.Depth * 0.5f + 2))
                return "Площадка занята местным поселением.";
            if (state.border != null && state.border.controlled < 0 &&
                Math.Abs(footprint.X - state.border.startX) < footprint.Width * 0.5f + 4 &&
                Math.Abs(footprint.Z - state.border.startZ) < footprint.Depth * 0.5f + 4)
                return "Спорный район под контролем местных. Верните контроль через оборону района.";
            if (state.battle.fighters.Exists(f => footprint.CoversCell((int)Math.Round(f.x), (int)Math.Round(f.z))))
                return "На площадке находятся участники экспедиции или боя.";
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
            int price = BrickPrice(state, kind);
            if (state.bricks < price)
                return $"Для проекта «{plan.Name}» нужно {price} ед. кирпичей.";
            if (state.materials < plan.Materials)
                return $"Для проекта «{plan.Name}» нужно {plan.Materials} ед. стройматериалов.";
            if (state.metal < plan.Metal)
                return $"Для проекта «{plan.Name}» нужно {plan.Metal} ед. металла.";
            return null;
        }
    }
}
