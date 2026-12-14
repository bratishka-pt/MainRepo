using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyRole { Civilian, Military, Solo }
    public enum BuildingKind
    {
        Housing, Farm, Outpost, Road, BrickPress, Recreation,
        Quarry, ClayPit, Foundry, WindGenerator, DesignOffice, BrickFactory, Workshop
    }

    public enum CommandKind
    {
        Place, FarmWorkers, GarrisonWorkers,
        Guard, Fortify, Counterattack, Recon, TogglePause, GarrisonRations, Research, Demolish, Terraform, AssignDesigner,
        EnlistReserve, Mobilize, Discharge, SendToPit
    }

    [Serializable]
    public sealed class ColonySimulationSnapshot
    {
        public int nextBuildingId;
        public float growthProgress;
        public int growthTarget;
        public int hungryDays;
        public int disruptedHarvests;
        public int nextFortificationTick;
        public ColonyLogisticsSnapshot logistics;
        public ColonyCombatSnapshot combat;
    }

    [Serializable]
    public sealed class ColonyCommand
    {
        public CommandKind kind;
        public BuildingKind building;
        public bool surfaceFoundation;
        public int x;
        public int z;
        public bool freePlacement;
        public float positionX;
        public float positionZ;
        public int value;
        public int quarterTurns;
        public int quotedCost;
        public int buildingId;
        public int[] personIds;
    }

    [Serializable]
    public sealed class ColonyBuilding
    {
        public int id;
        public BuildingKind kind;
        public int x;
        public int z;
        public bool freePlacement;
        public float positionX;
        public float positionZ;
        public int foodStock;
        public int rawStock;
        public int waterStock;
        public bool waterCourierAssigned;
        public string waterStatus;
        public int productStock;
        public int assignedWorkers;
        public int residents;
        public float workLeft;
        public int builders;
        public int buildersPresent;
        // The build order fixes the foundation. Later drawings never change existing projects.
        public bool surfaceFoundation;
        public bool silverRisk;
        // Reserved stock stays at the ship until a carrier loads it.
        public int brickCost;
        public int materialCost;
        public int clayBatch;
        public float kilnSeconds;
        public int reservedBricks;
        public int reservedMaterials;
        public int reservedMetal;
        public int deliveredBricks;
        public int deliveredMaterials;
        public int deliveredMetal;
        public int industryWorkersPresent;
        public int designerId;
        public bool designerPresent;
        public bool legacyFootprint;
        public int quarterTurns;
        // Pre-door saves keep the occupied rectangle even when a side entrance is needed.
        public int legacyDoorTurns;

        internal int TotalWork => ColonyDevelopment.GetBuilding(kind).WorkRequired(surfaceFoundation);
        internal int ExcavationCm => ColonyDevelopment.GetBuilding(kind).CutDepthCm(surfaceFoundation);
        public bool IsBlueprint => workLeft >= TotalWork;
        // Use the original payment even for sites built with bricks in version 7.
        public int DemolitionCost => IsBlueprint ? 0 : (materialCost + brickCost) / 2;
        internal string DemolitionUnit => materialCost > 0 ? "строймат." : "кирп.";
        internal bool CanAffordDemolition(ColonyState state) =>
            (materialCost > 0 ? state.materials : state.bricks) >= DemolitionCost;
        public bool IsComplete => workLeft <= 0f;
        public bool HasConstructionSupplies
        {
            get
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(kind);
                return !IsBlueprint ||
                    (deliveredBricks >= brickCost && deliveredMaterials >= materialCost && deliveredMetal >= plan.Metal);
            }
        }

        internal ColonyFootprint Footprint
        {
            get
            {
                float cx = freePlacement ? positionX : x;
                float cz = freePlacement ? positionZ : z;
                ColonyFootprint lot = legacyFootprint ? new ColonyFootprint(cx, cz)
                    : ColonyFootprint.At(ColonyDevelopment.GetBuilding(kind), cx, cz, !freePlacement, quarterTurns);
                return legacyDoorTurns > 0
                    ? new ColonyFootprint(lot.X, lot.Z, lot.Width, lot.Depth, legacyDoorTurns) : lot;
            }
        }
    }

    [Serializable]
    public sealed class ColonyRaidArea
    {
        public List<ColonyTrail> tiles = new List<ColonyTrail>();
        public int opensAtTick;
        public bool IsClosed => opensAtTick > 0;

        public bool Contains(int x, int z)
        {
            foreach (ColonyTrail tile in tiles)
            {
                if (tile.x == x && tile.z == z)
                    return true;
            }

            return false;
        }
    }

    // Transport between the warehouse, farms and outposts is not production or use.
    [Serializable]
    public sealed class DailyResources
    {
        public int bricksIn, bricksOut;
        public int materialsIn, materialsOut;
        public int clayIn, clayOut;
        public int rawOreIn, rawOreOut;
        public int waterIn, waterOut;
        public int metalIn, metalOut;
        public int blueprintsIn, blueprintsOut;
        public int wasteInFifths, wasteOutFifths;
        public int basicIn, basicOut;
        public int enrichedIn, enrichedOut;
        public int residentsIn, residentsOut;
    }

    [Serializable]
    public sealed class ColonyState
    {
        public int tick;
        public bool paused = true;
        public int population = ColonySimulation.InitialResidents;
        public int housingCapacity = ColonySimulation.InitialResidents;
        public int food = 24;
        // Fifths keep the 0.20 per resident exact across ticks and LAN snapshots.
        public int landingResidents;
        public int wasteFifths;
        public int enrichedFood;
        public int enrichedMade;
        public int basicFoodEaten;
        public int enrichedEaten;
        public DailyResources today = new DailyResources();
        public DailyResources lastDay = new DailyResources();
        public int productionToday;
        public int dailyBalance;
        public int TotalFood => food + enrichedFood + farmStock + garrisonStock + inTransit;
        public int inTransit;
        public int satisfaction = 70;
        public int restCapacity;
        public int restingColonists;
        public int completedRestVisits;
        public int bricks = 500;
        internal const int StartingMaterials = 48;
        public int materials = StartingMaterials;
        public int clay;
        public int deaths;
        public bool pitBuilt, factoryBuilt;
        public int rawOre;
        public int localRawStock;
        public int rawInTransit;
        public int metal;
        public int industryPower;
        public int industryWorkers;
        public int freeColonists = ColonySimulation.InitialResidents;
        public int farmWorkers;
        public int farmWorkersPresent;
        public int processorWorkers;
        public int processorWorkersPresent;
        public int garrisonWorkers;
        public int garrisonWorkersPresent;
        public int garrisonReady;
        public int garrisonOnBreak;
        public int garrisonReturning;
        public int courierWorkers;
        public int industryCourierWorkers;
        public int waterCouriers;
        public int constructionWorkers;
        public int farmCapacity;
        public int processorCapacity;
        public int garrisonCapacity;
        public int garrisonRationLimit = 4;
        public int foodProduced;
        public int farmStock;
        public int garrisonStock;
        public int garrisonReserveDays;
        public int cityFed;
        public int garrisonFed;
        public int cityShortage;
        public int garrisonShortage;
        public int protectedSector = 3;
        public int fortification;
        public int[] fortifications = new int[3];
        public int blueprints;
        public int researchMask;
        public int activeResearch = -1;
        public int researchEndsAtTick;
        public float drawingProgress;
        public int drawingRatePercent;
        // A pre-office save may have a paid project with its original tick deadline.
        internal bool DrawingInProgress => activeResearch >= 0 && researchEndsAtTick == 0 &&
            ColonyDevelopment.GetResearch((ResearchKind)activeResearch).IsDrawing;
        public int sortieKind;
        public int sortieEndsAt;
        public int nextRaidTick = 8;
        public int incomingSector;
        public int raidStrength = 4;
        public int raidsSurvived;
        public int raidBreaches;
        public bool ended;
        public bool won;
        public string eventText = "Обеспечьте колонию едой и защитой. Первый глиняный карьер и первый кирпичный завод бесплатны. Оставьте 8 стройматериалов на бюро, шахту и мастерскую.";
        public string farmStatus;
        public string cityStatus;
        public string garrisonStatus;
        public List<ColonyBuilding> buildings = new List<ColonyBuilding>();
        public ColonyLogisticsState logistics = new ColonyLogisticsState();
        public ColonyRaidArea raidArea = new ColonyRaidArea();
        public ColonySoilState soil = new ColonySoilState();
        public ColonyBattleState battle = new ColonyBattleState();

        public int WorkPercent => satisfaction < 30 ? 50 : satisfaction < 60 ? 75 : 100;
        internal bool CanGrow => population >= 2 && population < housingCapacity && TotalFood > population;
        internal float MeanGrowthSeconds => ColonySimulation.SecondsPerDay * ColonySimulation.InitialResidents
            / (ColonySimulation.GrowthPerDay * Math.Max(1, population) * (WorkPercent / 100f));
        public bool GarrisonOnAlert => !ended && (battle.active ||
            (nextRaidTick > 0 && nextRaidTick - tick <= ColonySimulation.RaidWarningTicks));

        public bool HasResearch(ResearchKind research) => (researchMask & (1 << (int)research)) != 0;
    }

    public sealed partial class ColonySimulation
    {
        public const int MapSize = 100;
        public const int MaxRations = 60;
        internal const string FoodBrickName = "Низкокалорийные пищевые брикеты";
        internal const string EnrichedName = "Высококалорийные пищевые брикеты";
        internal const string WasteName = "Отходы жизнедеятельности";
        internal const int InitialResidents = 20;
        internal const int TicksPerDay = 3;
        internal const int WastePerFarm = 5; // measured in fifths
        internal const int FarmYield = 4;
        internal const int PressBatch = 4;
        internal const int HousingPlaces = 10;
        internal const float TickDuration = 15f;
        internal const int RestPlacesPerModule = 3;

        internal const float SecondsPerDay = TickDuration * TicksPerDay;
        internal const float GrowthPerDay = 5f; // At the initial population and full work rate.
        private const int MeanGrowthTarget = 300; // Keep the progress scale of existing saves.
        private const int GrowthVariation = MeanGrowthTarget / 5;
        private const int RestRecoveryPerVisit = 12;
        private const int WorkersPerSite = 4;
        private const int RaidInterval = 8;
        private const int InitialRaids = 3;
        internal const int RaidWarningTicks = 2;
        private const int RaidClosureTicks = 2;
        private const int Reserve = 3;
        private const int CounterattackSortie = 1;
        private const int BlueprintSortie = 2;
        private const int SupplySortie = 3;

        private static readonly string[] SectorNames = { "Север", "Восток", "Запад" };

        private readonly IColonyTerrainQuery terrain;
        private readonly ColonyLogistics logistics;
        private readonly ColonyCombat combat;
        private readonly SoilSurvey foundation = new SoilSurvey();
        private const string DryMiningWarning = "Сухая добыча подняла серебряную пыль. Доставьте воду с реки.";
        private const string DustWarning = "Вскрыта серебряная корка. Жители обходят опасное облако пыли.";
        private int nextBuildingId;
        private readonly Random growthRandom = new Random();
        private float growthProgress;
        private int growthTarget;
        private int hungryDays;
        private int disruptedHarvests;
        private int nextFortificationTick;

        public ColonyState State { get; private set; } = new ColonyState();

        public ColonySimulation() : this(null, null, null)
        {
        }

        internal ColonySimulation(IReadOnlyList<string> firstNames, IReadOnlyList<string> lastNames,
            IColonyTerrainQuery terrain = null)
        {
            this.terrain = terrain;
            logistics = new ColonyLogistics(State, firstNames, lastNames, terrain);
            combat = new ColonyCombat(State, logistics);
            ReassignWorkers();
            UpdateStatus();
        }

        internal void NotifyTerrainChanged(SoilSurvey survey)
        {
            State.soil.terrainRevision++;
            logistics.NotifyTerrainChanged();
            ReleaseDust(survey);
            RefreshPlannedCuts();
            UpdateStatus();
        }

        private void RefreshPlannedCuts()
        {
            foreach (ColonyBuilding site in State.buildings)
            {
                if (!site.IsBlueprint) continue;
                foundation.Foundation(State.soil, terrain, site.Footprint, site.ExcavationCm);
                site.silverRisk = foundation.Hazard;
            }
        }

        private void ReleaseDust(SoilSurvey survey)
        {
            if (!State.soil.Fracture(survey))
                return;
            NotifyDust(DustWarning);
        }

        private void NotifyDust(string message)
        {
            logistics.RefreshDustObstacles();
            logistics.ExposeToDust();
            State.eventText = message;
        }

        internal ColonySimulationSnapshot CaptureRuntimeSnapshot() => new ColonySimulationSnapshot
        {
            nextBuildingId = nextBuildingId,
            growthProgress = growthProgress,
            growthTarget = growthTarget,
            hungryDays = hungryDays,
            disruptedHarvests = disruptedHarvests,
            nextFortificationTick = nextFortificationTick,
            logistics = logistics.CaptureSnapshot(),
            combat = combat.CaptureSnapshot()
        };

        internal static ColonySimulation RestoreFromSave(
            ColonyState savedState,
            ColonySimulationSnapshot snapshot,
            IReadOnlyList<string> firstNames,
            IReadOnlyList<string> lastNames,
            IColonyTerrainQuery terrain)
        {
            var sim = new ColonySimulation(savedState, snapshot, firstNames, lastNames, terrain);
            return sim;
        }

        private ColonySimulation(
            ColonyState restoredState,
            ColonySimulationSnapshot snapshot,
            IReadOnlyList<string> firstNames,
            IReadOnlyList<string> lastNames,
            IColonyTerrainQuery terrain)
        {
            this.terrain = terrain;
            State = restoredState;
            if (State.soil == null)
                State.soil = new ColonySoilState();
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.legacyDoorTurns >= 0)
                    continue;
                building.legacyDoorTurns = 0;
                for (int turn = 1; turn < 4 && !ColonyDevelopment.HasClearEntrance(State, building.Footprint, terrain); turn++)
                    building.legacyDoorTurns = turn;
                if (!ColonyDevelopment.HasClearEntrance(State, building.Footprint, terrain))
                    building.legacyDoorTurns = 0;
            }
            logistics = new ColonyLogistics(State, firstNames, lastNames, terrain);
            combat = new ColonyCombat(State, logistics);
            if (snapshot != null)
            {
                nextBuildingId = snapshot.nextBuildingId;
                growthProgress = snapshot.growthProgress;
                growthTarget = snapshot.growthTarget;
                hungryDays = snapshot.hungryDays;
                disruptedHarvests = snapshot.disruptedHarvests;
                nextFortificationTick = snapshot.nextFortificationTick;
                logistics.RestoreSnapshot(snapshot.logistics);
                combat.RestoreSnapshot(snapshot.combat);
            }
            else
            {
                int maxId = 0;
                foreach (ColonyBuilding b in State.buildings)
                    if (b.id > maxId) maxId = b.id;
                nextBuildingId = maxId;
                logistics.RestoreSnapshot(null);
            }
            logistics.RefreshDustObstacles();
            // Saves from before wet mining have no carrier slots yet.
            if (State.waterCouriers == 0 && State.freeColonists > 0 && State.buildings.Exists(b =>
                b.kind == BuildingKind.Quarry && b.IsComplete && b.assignedWorkers > 0))
                ReassignWorkers();
            RefreshPlannedCuts();
            UpdateStatus();
        }

        public bool Apply(ColonyRole role, ColonyCommand command, out string error)
        {
            if (command == null || !CanIssue(role, command))
                return Reject("Эта команда недоступна вашей роли.", out error);

            if (State.ended)
                return Reject("Сессия завершена.", out error);

            bool applied;
            switch (command.kind)
            {
                case CommandKind.Place:
                    applied = Place(command, out error);
                    break;
                case CommandKind.Demolish:
                    applied = Demolish(command, out error);
                    break;
                case CommandKind.FarmWorkers:
                case CommandKind.GarrisonWorkers:
                    return Reject("Работники фермы назначаются автоматически. Гарнизон пополняется через мобилизацию.", out error);
                case CommandKind.GarrisonRations:
                    applied = ChangeRations(ref State.garrisonRationLimit, command.value, out error);
                    break;
                case CommandKind.Guard:
                    if (command.value < 0 || command.value > Reserve)
                        return Reject("Неизвестный сектор обороны.", out error);
                    State.protectedSector = command.value;
                    return Accept(out error);
                case CommandKind.Fortify:
                    applied = Fortify(command.value, out error);
                    break;
                case CommandKind.Counterattack:
                    applied = BeginSortie(CounterattackSortie, out error);
                    break;
                case CommandKind.Recon:
                    if (command.value != 0 && command.value != 1)
                        return Reject("Неизвестная цель разведки.", out error);
                    int objective = command.value == 0 ? BlueprintSortie : SupplySortie;
                    applied = BeginSortie(objective, out error);
                    break;
                case CommandKind.EnlistReserve:
                case CommandKind.Mobilize:
                case CommandKind.Discharge:
                    applied = ChangeService(command, out error);
                    break;
                case CommandKind.SendToPit:
                    applied = SendToPit(command, out error);
                    break;
                case CommandKind.AssignDesigner:
                    applied = AssignDesigner(command.buildingId, command.value, out error);
                    break;
                case CommandKind.Research:
                    applied = BeginResearch(role, (ResearchKind)command.value, out error);
                    break;
                case CommandKind.TogglePause:
                    State.paused = !State.paused;
                    return Accept(out error);
                default:
                    return Reject("Неизвестная команда.", out error);
            }

            if (applied)
                UpdateStatus();
            return applied;
        }

        public bool AdvanceLogistics(float seconds)
        {
            if (State.paused || State.ended || seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return false;

            bool grew = AdvanceGrowth(seconds);
            bool dusty = State.soil.clouds.Count > 0;
            if (dusty && State.soil.Advance(seconds))
            {
                logistics.RefreshDustObstacles();
                if (State.soil.clouds.Count == 0 && (State.eventText == DustWarning || State.eventText == DryMiningWarning))
                    State.eventText = "Серебряная пыль рассеялась. Открытые работы можно продолжать.";
            }
            // Credit only staff already at their desks at the start of this movement step.
            bool drafted = AdvanceDrawing(seconds);
            bool production = AdvanceClay(seconds);
            if (State.ended)
            {
                UpdateStatus();
                return true;
            }
            bool moved = logistics.Advance(seconds);
            if (logistics.TakeSuppliedConstruction())
                ReassignWorkers();
            bool built = AdvanceConstruction(seconds);
            bool fighting = State.battle.active;
            if (fighting)
                AdvanceBattle(seconds);
            bool changed = moved || built || drafted || fighting || dusty || production || grew;
            if (changed) UpdateStatus();
            return changed;
        }

        public bool Advance()
        {
            if (State.paused || State.ended)
                return false;

            State.tick++;
            if (State.GarrisonOnAlert)
                logistics.RecallGarrisonRest();
            HarvestAndFeed();
            RefreshIndustryPresence();
            ProduceIndustry();
            if (State.tick % TicksPerDay == 0)
                UpdateHunger();
            if (State.population == 0)
            {
                End(false, "Колония потеряла всех жителей.");
            }
            else
            {
                if (State.sortieKind != 0 && State.tick >= State.sortieEndsAt)
                    FinishSortie();
                if (State.activeResearch >= 0 && !State.DrawingInProgress)
                {
                    RefreshIndustryPresence();
                    AdvanceResearch();
                }
                if (State.raidArea.IsClosed && State.tick >= State.raidArea.opensAtTick)
                    OpenRaidArea();
                if (!State.ended && !State.battle.active && State.nextRaidTick > 0 && State.tick >= State.nextRaidTick)
                    BeginRaid();
                UpdateRaidWarning();
                if (!State.ended)
                    logistics.ScheduleRest();
            }

            if (State.tick % TicksPerDay == 0)
            {
                State.lastDay = State.today;
                State.today = new DailyResources();
            }
            UpdateStatus();
            return true;
        }

        public static bool CanBuild(ColonyRole role, BuildingKind kind) =>
            role == ColonyRole.Solo || role == (kind == BuildingKind.Outpost ? ColonyRole.Military : ColonyRole.Civilian);

        private static bool CanIssue(ColonyRole role, ColonyCommand command)
        {
            switch (command.kind)
            {
                case CommandKind.Place:
                    return CanBuild(role, command.building);
                case CommandKind.EnlistReserve:
                case CommandKind.Demolish:
                case CommandKind.Terraform:
                case CommandKind.AssignDesigner:
                case CommandKind.SendToPit:
                case CommandKind.FarmWorkers:
                case CommandKind.GarrisonWorkers:
                case CommandKind.GarrisonRations:
                    return role == ColonyRole.Civilian || role == ColonyRole.Solo;
                case CommandKind.Mobilize:
                case CommandKind.Discharge:
                case CommandKind.Guard:
                case CommandKind.Fortify:
                case CommandKind.Counterattack:
                case CommandKind.Recon:
                    return role == ColonyRole.Military || role == ColonyRole.Solo;
                case CommandKind.Research:
                case CommandKind.TogglePause:
                    return role == ColonyRole.Civilian || role == ColonyRole.Military || role == ColonyRole.Solo;
                default:
                    return false;
            }
        }

        private bool Place(ColonyCommand command, out string error)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(command.building);
            if (plan == null)
                return Reject("Неизвестный тип постройки.", out error);
            if (command.quarterTurns < 0 || command.quarterTurns > 3)
                return Reject("Неверный угол поворота постройки.", out error);
            ColonyFootprint footprint = ColonyFootprint.At(plan,
                command.freePlacement ? command.positionX : command.x,
                command.freePlacement ? command.positionZ : command.z, !command.freePlacement, command.quarterTurns);
            error = ColonyDevelopment.PlacementError(State, command.building, footprint, command.surfaceFoundation, terrain);
            if (error != null)
                return false;

            int price = ColonyDevelopment.BrickPrice(State, command.building);
            State.bricks -= price;
            State.today.bricksOut += price;
            State.materials -= plan.Materials;
            State.today.materialsOut += plan.Materials;
            State.metal -= plan.Metal;
            State.today.metalOut += plan.Metal;
            foundation.Foundation(State.soil, terrain, footprint, plan.CutDepthCm(command.surfaceFoundation));
            State.buildings.Add(new ColonyBuilding
            {
                id = ++nextBuildingId,
                kind = command.building,
                x = (int)Math.Floor(footprint.X + (command.freePlacement ? 0.5f : 0f)),
                z = (int)Math.Floor(footprint.Z + (command.freePlacement ? 0.5f : 0f)),
                freePlacement = command.freePlacement,
                quarterTurns = command.quarterTurns,
                positionX = footprint.X,
                positionZ = footprint.Z,
                brickCost = price,
                reservedBricks = price,
                materialCost = plan.Materials,
                reservedMaterials = plan.Materials,
                reservedMetal = plan.Metal,
                surfaceFoundation = command.surfaceFoundation,
                silverRisk = foundation.Hazard,
                workLeft = plan.WorkRequired(command.surfaceFoundation)
            });
            ReassignWorkers();
            return Accept(out error);
        }

        private bool Demolish(ColonyCommand command, out string error)
        {
            // Validate the stable ID and price on the host. A blueprint can start while
            // the order is in flight, and another demolition can shift list indices.
            ColonyBuilding site = State.buildings.Find(b => b.id == command.value);
            if (site == null || command.value <= 0)
                return Reject("Этой постройки уже нет.", out error);
            if (site.kind == BuildingKind.ClayPit && site.assignedWorkers > 0)
                return Reject("Дождитесь окончания работы в карьере.", out error);
            int cost = site.DemolitionCost;
            if (cost != command.quotedCost)
                return Reject("Стадия строительства изменилась. Проверьте стоимость сноса.", out error);
            if (!site.CanAffordDemolition(State))
                return Reject($"Для сноса нужно {cost} {site.DemolitionUnit}", out error);
            if (site.IsComplete && site.kind == BuildingKind.Housing &&
                State.population > State.housingCapacity - HousingPlaces)
                return Reject("После сноса не хватит жилых мест. Сначала постройте ещё один модуль.", out error);
            if (site.kind == BuildingKind.Outpost && logistics.DeployedAt(site) > 0)
                return Reject("Дождитесь возвращения отряда в эту воинскую часть.", out error);

            BuildingPlan plan = ColonyDevelopment.GetBuilding(site.kind);
            if (site.IsBlueprint)
            {
                State.bricks += site.reservedBricks;
                State.today.bricksIn += site.reservedBricks;
                State.materials += site.reservedMaterials;
                State.today.materialsIn += site.reservedMaterials;
                State.metal += site.reservedMetal;
                State.today.metalIn += site.reservedMetal;
                State.eventText = $"Стройка «{plan.Name}» отменена. Резерв на складе освобождён.";
            }
            else
            {
                if (site.materialCost > 0)
                {
                    State.materials -= cost;
                    State.today.materialsOut += cost;
                }
                else
                {
                    State.bricks -= cost;
                    State.today.bricksOut += cost;
                }
                State.eventText = $"Снесено «{plan.Name}». Расход · {cost} {site.DemolitionUnit}";
            }

            if (site.IsComplete)
                ChangeCapacity(site.kind, -1);
            State.clay += site.clayBatch;
            State.today.clayIn += site.clayBatch;
            State.food += site.foodStock;
            logistics.ReleaseSite(site);
            State.buildings.Remove(site);
            ReassignWorkers();
            return Accept(out error);
        }

        private bool AdvanceConstruction(float seconds)
        {
            bool changed = false;
            bool completed = false;
            float workRate = State.HasResearch(ResearchKind.ModularAssembly) ? 1.5f : 1f;
            if (State.HasResearch(ResearchKind.MachineTools))
                workRate *= 1.25f;
            workRate *= State.WorkPercent / 100f;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.IsComplete)
                    continue;

                int present = logistics.WorkersAt(building, ColonyJob.Builder);
                changed |= building.buildersPresent != present;
                building.buildersPresent = present;
                if (present == 0 || !building.HasConstructionSupplies)
                    continue;

                // A surface foundation is assembled on top of the crust, even on a previously thinned lot.
                // An untouched blueprint can be cancelled without consuming the free build.
                if (building.kind == BuildingKind.ClayPit) State.pitBuilt = true;
                if (building.kind == BuildingKind.BrickFactory) State.factoryBuilt = true;
                bool firstCut = building.IsBlueprint && building.ExcavationCm > 0;
                building.workLeft = Math.Max(0f, building.workLeft - present * seconds * workRate);
                changed = true;
                if (firstCut)
                {
                    foundation.Foundation(State.soil, terrain, building.Footprint, building.ExcavationCm);
                    building.silverRisk = false;
                    if (foundation.Hazard)
                    {
                        ReleaseDust(foundation);
                        building.buildersPresent = 0;
                        RefreshPlannedCuts();
                    }
                }
                if (!building.IsComplete)
                    continue;

                building.builders = 0;
                building.buildersPresent = 0;
                ChangeCapacity(building.kind, 1);
                State.eventText = $"Строительство завершено — «{ColonyDevelopment.GetBuilding(building.kind).Name}».";
                completed = true;
            }

            if (completed)
            {
                logistics.RefreshBuildingObstacles();
                ReassignWorkers();
                UpdateRaidWarning();
            }

            return changed;
        }

        private void ChangeCapacity(BuildingKind kind, int delta)
        {
            switch (kind)
            {
                case BuildingKind.Housing:
                    State.housingCapacity += delta * HousingPlaces;
                    break;
                case BuildingKind.Farm:
                    State.farmCapacity += delta * WorkersPerSite;
                    break;
                case BuildingKind.Outpost:
                    State.garrisonCapacity += delta * WorkersPerSite;
                    break;
                case BuildingKind.BrickPress:
                    State.processorCapacity += delta;
                    break;
                case BuildingKind.Recreation:
                    State.restCapacity += delta * RestPlacesPerModule;
                    break;
            }
        }

        private bool ChangeService(ColonyCommand command, out string error)
        {
            bool enlist = command.kind == CommandKind.EnlistReserve;
            if (!enlist && !State.buildings.Exists(b => b.id == command.buildingId &&
                b.kind == BuildingKind.Outpost && b.IsComplete))
                return Reject("Выберите готовую воинскую часть.", out error);
            if (command.personIds == null || command.personIds.Length == 0)
                return Reject("Выберите жителей.", out error);

            // Match stable IDs against the host snapshot. Ignore stale rows and duplicate IDs.
            var selected = new HashSet<int>(command.personIds);
            bool changed = false;
            foreach (ColonyPerson person in State.logistics.people)
            {
                if (!selected.Contains(person.id) || person.pitId != 0) continue;
                if (enlist && person.service == ServiceStatus.Civilian)
                {
                    person.civilianJob = person.job;
                    person.service = ServiceStatus.Reserve;
                }
                else if (command.kind == CommandKind.Mobilize && person.service == ServiceStatus.Reserve)
                    person.service = ServiceStatus.Active;
                else if (command.kind == CommandKind.Discharge && person.Serving)
                {
                    if (person.detached)
                    {
                        if (State.battle.active) combat.WithdrawDefender(person);
                        logistics.ReleaseFromDuty(person);
                    }
                    person.service = ServiceStatus.Reserve;
                }
                else continue;
                changed = true;
            }
            if (changed && !enlist)
            {
                if (State.sortieKind != 0 && logistics.SortieCrew < 2)
                {
                    State.sortieKind = State.sortieEndsAt = 0;
                    logistics.ReturnFromSortie();
                    State.eventText = "Вылазка отменена после списания участника отряда.";
                }
                ReassignWorkers();
            }
            return Accept(out error);
        }

        private bool AssignDesigner(int officeId, int personId, out string error)
        {
            ColonyBuilding office = State.buildings.Find(b => b.id == officeId);
            if (office == null || office.kind != BuildingKind.DesignOffice || !office.IsComplete)
                return Reject("Выберите готовое проектное бюро.", out error);
            if (personId != 0)
            {
                ColonyPerson person = State.logistics.people.Find(p => p.id == personId);
                if (person == null || person.detached || person.Serving || person.pitId != 0)
                    return Reject("Житель недоступен для назначения.", out error);
                if (person.cargo > 0)
                    return Reject("Сначала дождитесь разгрузки носильщика.", out error);
                if (State.buildings.Exists(b => b != office && b.designerId == personId))
                    return Reject("Житель уже назначен в другое бюро.", out error);
            }

            office.designerId = personId;
            ReassignWorkers();
            return Accept(out error);
        }

        private int ReserveDesigners(int available)
        {
            int assigned = 0;
            foreach (ColonyBuilding office in State.buildings)
            {
                if (office.kind != BuildingKind.DesignOffice || !office.IsComplete)
                    continue;
                if (office.designerId > 0 && (assigned >= available ||
                    !State.logistics.people.Exists(p => p.id == office.designerId && !p.detached && !p.Serving)))
                    office.designerId = 0;
                office.assignedWorkers = office.designerId > 0 ? 1 : 0;
                assigned += office.assignedWorkers;
            }
            return assigned;
        }

        private void ReassignWorkers()
        {
            // The landing ship supplies the initial beds. New modules fill in build order.
            State.landingResidents = Math.Min(InitialResidents, State.population);
            int unhoused = State.population - State.landingResidents;
            foreach (ColonyBuilding home in State.buildings)
            {
                if (home.kind != BuildingKind.Housing || !home.IsComplete)
                    continue;
                home.residents = Math.Min(HousingPlaces, unhoused);
                unhoused -= home.residents;
            }

            bool needsCourier = State.farmCapacity > 0 || State.garrisonCapacity > 0;
            int deployed = logistics.DeployedGarrison;
            logistics.RestoreReturningResidents();
            int serving = Math.Min(State.population, State.logistics.CountService(ServiceStatus.Active));
            int miners = 0;
            foreach (ColonyBuilding pit in State.buildings)
            {
                if (pit.kind != BuildingKind.ClayPit) continue;
                pit.assignedWorkers = 0;
                foreach (ColonyPerson person in State.logistics.people)
                    if (person.pitId == pit.id) pit.assignedWorkers++;
                miners += pit.assignedWorkers;
            }
            int designers = ReserveDesigners(State.population - serving - miners);
            int available = State.population - serving - designers - miners;
            State.courierWorkers = available > 0 && needsCourier ? 1 : 0;
            available -= State.courierWorkers;
            int postCrew = Math.Min(State.garrisonCapacity, serving) - deployed;
            // Reserve one worker per productive site before assigning extra hands.
            int farms = State.farmCapacity / WorkersPerSite;
            int preferredFarmCrew = Math.Min(farms, (State.population + FarmYield * TicksPerDay - 1) / (FarmYield * TicksPerDay));
            bool needsConstructionDelivery = State.buildings.Exists(building =>
                !building.IsComplete && !building.HasConstructionSupplies);
            bool hasReadyProject = State.buildings.Exists(building =>
                !building.IsComplete && building.HasConstructionSupplies);
            int reserveForBuilders = (hasReadyProject || needsConstructionDelivery) && available > 0 ? 1 : 0;
            int farmCrew = Math.Min(State.farmCapacity, Math.Min(preferredFarmCrew, available - reserveForBuilders));
            available -= farmCrew;
            // Keep a carrier available before crews take the remaining workers.
            int readyCrew = hasReadyProject ? 1 : 0;
            State.industryCourierWorkers = needsConstructionDelivery && available > readyCrew ? 1 : 0;
            available -= State.industryCourierWorkers;
            State.constructionWorkers = AssignBuilders(available);
            available -= State.constructionWorkers;
            State.processorWorkers = Math.Min(State.processorCapacity, available);
            available -= State.processorWorkers;
            State.industryWorkers = 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete || !ColonyDevelopment.IsIndustry(building.kind))
                    continue;

                building.assignedWorkers = Math.Min(1, available);
                available -= building.assignedWorkers;
                State.industryWorkers += building.assignedWorkers;
            }
            bool needsIndustryCourier = needsConstructionDelivery || logistics.HasIndustryCargo ||
                State.buildings.Exists(building => building.IsComplete && ColonyLogistics.HandlesIndustryCargo(building.kind));
            if (State.industryCourierWorkers == 0 && available > 0 && needsIndustryCourier)
            {
                State.industryCourierWorkers = 1;
                available--;
            }
            // Water runs use spare residents and cannot take the regular industrial carrier.
            State.waterCouriers = 0;
            foreach (ColonyBuilding site in State.buildings)
            {
                if (site.kind != BuildingKind.Quarry) continue;
                site.waterCourierAssigned = site.IsComplete && site.assignedWorkers > 0 && available > 0;
                if (!site.waterCourierAssigned)
                {
                    site.waterStatus = null;
                    continue;
                }
                available--;
                State.waterCouriers++;
            }
            farmCrew += Math.Min(State.farmCapacity - farmCrew, available);

            State.farmWorkers = farmCrew;
            State.garrisonWorkers = postCrew + deployed;
            State.freeColonists = State.population - State.courierWorkers - State.industryCourierWorkers - State.waterCouriers
                - State.farmWorkers - serving - State.constructionWorkers
                - State.processorWorkers - State.industryWorkers - designers - miners;

            // Staff complete crews only after all regular jobs have been filled.
            foreach (ColonyBuilding kiln in State.buildings)
            {
                if (kiln.kind != BuildingKind.BrickFactory || !kiln.IsComplete) continue;
                kiln.assignedWorkers = State.freeColonists >= FactoryCrew ? FactoryCrew : 0;
                State.freeColonists -= kiln.assignedWorkers;
                State.industryWorkers += kiln.assignedWorkers;
            }

            int farmersLeft = State.farmWorkers;
            int processorsLeft = State.processorWorkers;
            int defendersLeft = postCrew;
            int farmsLeft = farms;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm)
                {
                    farmsLeft--;
                    building.assignedWorkers = farmersLeft > 0
                        ? Math.Min(WorkersPerSite, Math.Max(1, farmersLeft - farmsLeft))
                        : 0;
                    farmersLeft -= building.assignedWorkers;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    int committed = logistics.DeployedAt(building);
                    int assigned = Math.Min(WorkersPerSite - committed, defendersLeft);
                    building.assignedWorkers = committed + assigned;
                    defendersLeft -= assigned;
                }
                else if (building.kind == BuildingKind.BrickPress)
                {
                    building.assignedWorkers = Math.Min(1, processorsLeft);
                    processorsLeft -= building.assignedWorkers;
                }
            }

            logistics.Reassign(serving - State.garrisonWorkers);
        }

        private int AssignBuilders(int available)
        {
            int assigned = 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.IsComplete)
                    continue;

                building.builders = building.HasConstructionSupplies
                    ? Math.Min(available, ColonyDevelopment.GetBuilding(building.kind).CrewLimit) : 0;
                available -= building.builders;
                assigned += building.builders;
            }

            return assigned;
        }

        private static bool ChangeRations(ref int limit, int delta, out string error)
        {
            if (delta != 1 && delta != -1)
                return Reject("Изменяйте норму на один брикет за команду.", out error);

            int rations = limit + delta;
            if (rations < 0 || rations > MaxRations)
                return Reject("Достигнут предел нормы брикетов.", out error);

            limit = rations;
            return Accept(out error);
        }

        private bool Fortify(int sector, out string error)
        {
            if (sector < 0 || sector >= SectorNames.Length)
                return Reject("Неизвестный сектор обороны.", out error);
            if (State.fortifications[sector] >= 3)
                return Reject("Сектор уже укреплён до предела.", out error);
            if (State.battle.active)
                return Reject("Сектор можно укрепить после текущего боя.", out error);
            if (logistics.ReadyGarrison < 1 || State.sortieKind != 0)
                return Reject("Для укрепления нужен снабжённый гарнизон на базе.", out error);
            if (State.tick < nextFortificationTick)
                return Reject("Предыдущее укрепление ещё строится.", out error);

            State.fortifications[sector]++;
            State.fortification++;
            nextFortificationTick = State.tick + 1;
            State.eventText = $"Гарнизон укрепил сектор «{SectorNames[sector]}».";
            return Accept(out error);
        }

        private bool BeginSortie(int kind, out string error)
        {
            if (State.battle.active)
                return Reject("Во время боя гарнизон занят обороной.", out error);
            if (State.sortieKind != 0)
                return Reject("Отряд уже находится на вылазке.", out error);
            if (logistics.ReadyGarrison < 2)
                return Reject("Для вылазки нужны два бойца в воинской части, получившие брикеты.", out error);
            if (kind == CounterattackSortie && State.raidStrength <= 2)
                return Reject("Угроза ближайшего налёта уже минимальна.", out error);

            if (!logistics.TrySendOnSortie(2))
                return Reject("Дождитесь возвращения смены, чтобы оставить дежурных в воинской части.", out error);

            State.sortieKind = kind;
            State.sortieEndsAt = State.tick + 2;
            ReassignWorkers();
            State.eventText = "Два бойца ушли с базы. До возвращения они не участвуют в обороне.";
            return Accept(out error);
        }

        private void FinishSortie()
        {
            switch (State.sortieKind)
            {
                case CounterattackSortie:
                    State.raidStrength = Math.Max(2, State.raidStrength - 2);
                    State.eventText = "Контратака удалась. Сила ближайшего налёта снижена.";
                    break;
                case BlueprintSortie:
                    State.blueprints++;
                    State.today.blueprintsIn++;
                    State.eventText = "Разведчики принесли чертёж местных укреплений. Данные помогут усилить позиции.";
                    break;
                case SupplySortie:
                    State.food += 12;
                    State.bricks += 12;
                    State.today.basicIn += 12;
                    State.today.bricksIn += 12;
                    State.materials += 12;
                    State.today.materialsIn += 12;
                    State.eventText = "Разведчики доставили на склад 12 пищевых брикетов, 12 кирпичей и 12 стройматериалов.";
                    break;
            }

            State.sortieKind = 0;
            State.sortieEndsAt = 0;
            logistics.ReturnFromSortie();
            ReassignWorkers();
        }

        private bool BeginResearch(ColonyRole role, ResearchKind research, out string error)
        {
            ResearchPlan plan = ColonyDevelopment.GetResearch(research);
            if (plan == null)
                return Reject("Неизвестный проект.", out error);
            if (!plan.CanStart(role))
                return Reject("Этот проект доступен другой роли.", out error);
            if (State.HasResearch(research) || State.activeResearch >= 0)
                return Reject("Проект уже готов или колония занята другим проектом.", out error);
            string requirement = ColonyDevelopment.ResearchRequirement(State, plan);
            if (requirement != null)
                return Reject(requirement + ".", out error);

            State.materials -= plan.Materials;
            State.today.materialsOut += plan.Materials;
            State.rawOre -= plan.RawOre;
            State.today.rawOreOut += plan.RawOre;
            State.metal -= plan.Metal;
            State.today.metalOut += plan.Metal;
            State.blueprints -= plan.BlueprintCost;
            State.today.blueprintsOut += plan.BlueprintCost;
            State.activeResearch = (int)research;
            State.drawingProgress = 0f;
            State.researchEndsAtTick = plan.IsDrawing ? 0 : State.tick + plan.Duration;
            State.eventText = plan.IsDrawing ? $"Заказан чертёж «{plan.Name}»."
                : $"Начато внедрение «{plan.Name}».";
            return Accept(out error);
        }

        private void RefreshDesigners()
        {
            State.drawingRatePercent = 0;
            foreach (ColonyBuilding office in State.buildings)
            {
                if (office.kind != BuildingKind.DesignOffice || !office.IsComplete)
                    continue;
                ColonyPerson designer = office.designerId == 0 ? null : logistics.DesignerAt(office);
                office.designerPresent = designer != null;
                if (designer != null)
                    State.drawingRatePercent += designer.DrawingSpeedPercent;
            }
        }

        private bool AdvanceDrawing(float seconds)
        {
            if (!State.DrawingInProgress || State.drawingRatePercent == 0)
                return false;

            ResearchPlan plan = ColonyDevelopment.GetResearch((ResearchKind)State.activeResearch);
            State.drawingProgress += seconds * State.drawingRatePercent / 100f;
            if (State.drawingProgress >= plan.WorkSeconds)
                FinishProject(plan);
            return true;
        }

        private void AdvanceResearch()
        {
            ResearchKind research = (ResearchKind)State.activeResearch;
            ResearchPlan plan = ColonyDevelopment.GetResearch(research);
            if (ColonyDevelopment.ResearchWorkBlocker(State, plan) != null)
            {
                State.researchEndsAtTick++;
                return;
            }
            if (State.tick < State.researchEndsAtTick)
                return;

            FinishProject(plan);
        }

        private void FinishProject(ResearchPlan plan)
        {
            State.researchMask |= 1 << State.activeResearch;
            State.activeResearch = -1;
            State.researchEndsAtTick = 0;
            State.drawingProgress = 0f;
            State.eventText = plan.IsDrawing ? $"Готов чертёж «{plan.Name}»."
                : $"Внедрена технология «{plan.Name}».";
        }

        private void RefreshIndustryPresence()
        {
            State.industryPower = 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind == BuildingKind.BrickFactory)
                {
                    building.industryWorkersPresent = logistics.WorkersAt(building, ColonyJob.KilnWorker);
                    continue;
                }
                if (!ColonyDevelopment.IsIndustry(building.kind))
                    continue;

                building.industryWorkersPresent = building.IsComplete ? logistics.WorkersAt(building, ColonyJob.Industry) : 0;
                if (building.kind == BuildingKind.WindGenerator && building.industryWorkersPresent > 0)
                    State.industryPower += ColonyDevelopment.PowerPerGenerator;
            }
        }

        private void ProduceIndustry()
        {
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind != BuildingKind.Quarry || building.industryWorkersPresent == 0 ||
                    State.soil.DustAt(building.Footprint) > 0f)
                    continue;

                int output = ColonyDevelopment.QuarryOutput(State);
                building.rawStock += output;
                State.today.rawOreIn += output;
                if (building.waterStock > 0)
                {
                    building.waterStock--;
                    State.today.waterOut++;
                }
                else
                {
                    State.soil.EmitMiningDust(building.Footprint);
                    NotifyDust(DryMiningWarning);
                }
            }

            int power = State.HasResearch(ResearchKind.Automation) ? State.industryPower : 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!ColonyDevelopment.IsFactory(building.kind) || building.industryWorkersPresent == 0 ||
                    building.rawStock < ColonyDevelopment.FactoryRawCost)
                    continue;
                building.rawStock -= ColonyDevelopment.FactoryRawCost;
                State.today.rawOreOut += ColonyDevelopment.FactoryRawCost;
                bool workshop = building.kind == BuildingKind.Workshop;
                building.productStock += workshop ? ColonyDevelopment.WorkshopOutput(State) : 1;
                if (power > 0)
                {
                    power--;
                    building.productStock += workshop ? ColonyDevelopment.AutomationWorkshopBonus
                        : ColonyDevelopment.AutomationFoundryBonus;
                }
            }
        }

        private void HarvestAndFeed()
        {
            int generated = State.landingResidents;
            foreach (ColonyBuilding home in State.buildings)
                if (home.kind == BuildingKind.Housing && home.IsComplete)
                    generated += home.residents;
            State.wasteFifths += generated;
            State.today.wasteInFifths += generated;
            State.garrisonFed = 0;
            int presentGarrison = 0;
            int remainingRations = State.garrisonRationLimit;
            bool endOfDay = State.tick % TicksPerDay == 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm && State.wasteFifths >= WastePerFarm &&
                    logistics.WorkersAt(building, ColonyJob.Farm) > 0)
                {
                    State.wasteFifths -= WastePerFarm;
                    State.today.wasteOutFifths += WastePerFarm;
                    int harvest = disruptedHarvests > 0 ? FarmYield / 2 : FarmYield;
                    building.foodStock += harvest;
                    State.productionToday += harvest;
                    State.today.basicIn += harvest;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    int present = logistics.WorkersAt(building, ColonyJob.Garrison);
                    presentGarrison += present;
                    int rations = Math.Min(present, remainingRations);
                    int fed = logistics.FeedGarrison(building, Math.Min(building.foodStock, rations));
                    remainingRations -= fed;
                    State.garrisonFed += fed;
                    // Supplies determine readiness each tick, but count as meals only once a day.
                    if (endOfDay)
                        building.foodStock -= fed;
                }
            }

            State.garrisonShortage = presentGarrison - State.garrisonFed;
            if (disruptedHarvests > 0)
                disruptedHarvests--;

            // Enrichment upgrades existing bricks, so it never inflates production.
            State.enrichedMade = 0;
            if (State.HasResearch(ResearchKind.EnrichedFood))
            {
                foreach (ColonyBuilding press in State.buildings)
                {
                    if (press.kind != BuildingKind.BrickPress || !press.IsComplete)
                        continue;
                    int amount = Math.Min(State.food, PressBatch * logistics.WorkersAt(press, ColonyJob.Processor));
                    State.food -= amount;
                    State.enrichedFood += amount;
                    State.enrichedMade += amount;
                    State.today.basicOut += amount;
                    State.today.enrichedIn += amount;
                }
            }

            State.completedRestVisits = logistics.TakeCompletedRestVisits();
            int effect = State.completedRestVisits * RestRecoveryPerVisit;
            if (endOfDay)
            {
                State.foodProduced = State.productionToday;
                State.dailyBalance = State.foodProduced - State.population;
                State.productionToday = 0;
                int demand = State.population - State.garrisonFed;
                State.enrichedEaten = Math.Min(State.enrichedFood, demand);
                State.enrichedFood -= State.enrichedEaten;
                State.cityShortage = logistics.ConsumeFood(demand - State.enrichedEaten);
                State.cityFed = State.population - State.cityShortage;
                State.basicFoodEaten = State.cityFed - State.enrichedEaten;
                State.today.basicOut += State.basicFoodEaten;
                State.today.enrichedOut += State.enrichedEaten;
                effect += State.enrichedEaten * 6 - State.basicFoodEaten * 2 - State.cityShortage * 6;
            }

            int change = (int)Math.Round(effect / (double)State.population, MidpointRounding.AwayFromZero);
            State.satisfaction = Math.Min(100, Math.Max(0, State.satisfaction + change));
        }

        private bool AdvanceGrowth(float seconds)
        {
            int before = State.population;
            while (State.CanGrow)
            {
                // Roll once per resident, independent of the number of simulation steps.
                if (growthTarget == 0)
                    growthTarget = growthRandom.Next(MeanGrowthTarget - GrowthVariation, MeanGrowthTarget + GrowthVariation + 1);
                float rate = MeanGrowthTarget / State.MeanGrowthSeconds;
                float remaining = Math.Max(0f, growthTarget - growthProgress) / rate;
                if (seconds < remaining)
                {
                    growthProgress += seconds * rate;
                    break;
                }

                seconds -= remaining;
                growthProgress = 0f;
                growthTarget = 0;
                State.population++;
                State.today.residentsIn++;
            }

            if (State.population == before) return false;
            ReassignWorkers();
            State.eventText = "Жильё и стабильное питание позволили колонии вырасти.";
            return true;
        }

        private void UpdateHunger()
        {
            if (State.cityShortage == 0)
            {
                hungryDays = 0;
                return;
            }

            growthProgress = 0;
            if (++hungryDays < 2)
                return;

            hungryDays = 0;
            int lost = logistics.RemoveHungryPerson();
            if (lost == 0) return;
            State.deaths++;
            State.population--;
            State.today.residentsOut++;
            if (State.battle.active && lost > 0)
                combat.RemoveDefender(lost);
            ReassignWorkers();
            State.eventText = "Из-за двух суток нехватки продовольствия колония потеряла одного жителя.";
            if (State.sortieKind != 0 && logistics.SortieCrew < 2)
            {
                State.sortieKind = 0;
                State.sortieEndsAt = 0;
                logistics.ReturnFromSortie();
                ReassignWorkers();
                State.eventText += " Вылазка отменена: в отряде осталось меньше двух бойцов.";
            }
        }

        private void BeginRaid()
        {
            combat.Begin(logistics.SendToBattle());
            string sector = SectorNames[State.incomingSector];
            State.eventText = $"Налёт на сектор «{sector}». В бой вышло {State.battle.defendersAlive} бойцов гарнизона.";
        }

        private void AdvanceBattle(float seconds)
        {
            BattleResult result = combat.Advance(seconds);
            int losses = 0;
            foreach (int id in combat.Casualties)
            {
                if (logistics.RemovePerson(id))
                    losses++;
            }
            if (losses > 0)
            {
                State.population -= losses;
                State.deaths += losses;
                State.today.residentsOut += losses;
                ReassignWorkers();
            }
            if (State.population == 0)
                End(false, "Последние колонисты погибли, плацдарм потерян.");
            else if (result != BattleResult.Fighting)
                FinishRaid(result == BattleResult.Repelled);
        }

        private void FinishRaid(bool repelled)
        {
            State.battle.active = false;
            logistics.ReturnFromBattle(State.battle.fighters);
            ReassignWorkers();
            string sector = SectorNames[State.incomingSector];
            if (repelled)
            {
                State.raidsSurvived++;
                State.raidArea.tiles.Clear();
                State.eventText = $"Налёт на сектор «{sector}» отражён.";
            }
            else
            {
                State.raidBreaches++;
                if (State.raidArea.tiles.Count > 0)
                {
                    State.raidArea.opensAtTick = State.tick + RaidClosureTicks;
                    logistics.RefreshRaidObstacles();
                    State.eventText = $"Прорыв в секторе «{sector}». Участок снабжения перекрыт на {RaidClosureTicks} такта.";
                }
                else
                {
                    State.today.basicOut += Math.Min(4, State.food);
                    State.food = Math.Max(0, State.food - 4);
                    disruptedHarvests = 2;
                    State.eventText = $"Прорыв в секторе «{sector}». Часть запасов потеряна, урожай снижен на два периода.";
                }
            }
            State.eventText += $" Потери гарнизона — {State.battle.defenderLosses}, нападающих — {State.battle.attackerLosses}.";
            int raids = State.raidsSurvived + State.raidBreaches;
            if (raids == InitialRaids)
            {
                bool hasDefense = logistics.ReadyGarrison > 0 ||
                    (State.battle.defendersAlive > 0 && State.garrisonWorkers > 0);
                bool secured = State.raidBreaches < 2 && hasDefense && State.housingCapacity > InitialResidents;
                State.eventText += secured
                    ? " Первый рубеж обороны пройден. Колония развивается дальше."
                    : " Первый рубеж обороны не удержан. Колония ещё может восстановиться.";
            }

            State.incomingSector = raids % SectorNames.Length;
            State.nextRaidTick = Math.Max(State.nextRaidTick + RaidInterval, State.tick + RaidWarningTicks + 1);
            State.raidStrength = 4 + Math.Min(raids, InitialRaids - 1) * 2;
        }

        private void UpdateRaidWarning()
        {
            if (State.ended || State.battle.active || State.nextRaidTick <= 0 || State.nextRaidTick - State.tick > RaidWarningTicks ||
                State.raidArea.tiles.Count > 0)
                return;

            if (logistics.TryMarkRaidArea(State.incomingSector, out int targetSector))
                State.incomingSector = targetSector;
        }

        private void OpenRaidArea()
        {
            State.raidArea.opensAtTick = 0;
            State.raidArea.tiles.Clear();
            logistics.RefreshRaidObstacles();
            State.eventText = "Участок снова проходим. Носильщик может вернуться на тропу.";
        }

        private void End(bool won, string message)
        {
            State.won = won;
            State.ended = true;
            State.paused = true;
            State.battle.active = false;
            State.eventText = message;
        }

        private void UpdateStatus()
        {
            RefreshDesigners();
            RefreshIndustryPresence();
            State.restingColonists = logistics.RestingColonists;
            State.farmStock = 0;
            State.farmWorkersPresent = 0;
            State.processorWorkersPresent = 0;
            State.garrisonStock = 0;
            State.garrisonWorkersPresent = 0;
            State.garrisonReady = logistics.ReadyGarrison;
            State.garrisonOnBreak = logistics.GarrisonOnBreak;
            State.garrisonReturning = logistics.GarrisonReturning;
            State.inTransit = logistics.FoodInTransit;
            State.rawInTransit = logistics.RawBeingCarried;
            State.localRawStock = logistics.RawAwaitingPickup;
            int activeFarms = 0;
            int outpostRations = 0;
            int remainingRations = State.garrisonRationLimit;
            int reserveDays = int.MaxValue;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                State.localRawStock += building.rawStock;
                if (building.kind == BuildingKind.Farm)
                {
                    State.farmStock += building.foodStock;
                    int present = logistics.WorkersAt(building, ColonyJob.Farm);
                    if (present > 0)
                        activeFarms++;
                    State.farmWorkersPresent += present;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    State.garrisonStock += building.foodStock;
                    int present = logistics.WorkersAt(building, ColonyJob.Garrison);
                    State.garrisonWorkersPresent += present;
                    int rations = Math.Min(present, remainingRations);
                    int delivered = Math.Min(building.foodStock, rations);
                    remainingRations -= delivered;
                    outpostRations += delivered;
                    if (rations > 0)
                        reserveDays = Math.Min(reserveDays, building.foodStock / rations);
                }
                else if (building.kind == BuildingKind.BrickPress)
                    State.processorWorkersPresent += logistics.WorkersAt(building, ColonyJob.Processor);
            }
            State.garrisonReserveDays = reserveDays == int.MaxValue ? 0 : reserveDays;

            if (State.farmWorkersPresent == 0 && State.buildings.Exists(b => b.kind == BuildingKind.Farm &&
                b.IsComplete && State.soil.DustAt(b.Footprint) > 0f))
                State.farmStatus = "Работа на ферме приостановлена из-за серебряной пыли.";
            else if (State.farmCapacity == 0)
                State.farmStatus = "Ферму ещё предстоит построить.";
            else if (State.farmWorkers == 0)
                State.farmStatus = "Ферма простаивает. Не хватает свободных колонистов.";
            else if (State.farmWorkersPresent == 0)
                State.farmStatus = "Ферма ждёт прибытия рабочих.";
            else
            {
                int supplied = Math.Min(activeFarms, (State.wasteFifths + State.population) / WastePerFarm);
                State.farmStatus = $"Следующий такт · {supplied} из {activeFarms} ферм обеспечены отходами.";
            }
            if (disruptedHarvests > 0 && State.farmWorkersPresent > 0)
                State.farmStatus += " После налёта урожай снижен вдвое.";

            State.cityStatus = State.cityShortage > 0
                ? $"Голод за прошлые сутки · не хватило {State.cityShortage} брикетов."
                : State.housingCapacity <= State.population ? "Жильё заполнено." : "Есть место для роста населения.";

            int garrisonSupply = Math.Min(State.garrisonWorkersPresent, State.garrisonRationLimit);
            if (State.garrisonCapacity == 0)
                State.garrisonStatus = "Воинскую часть ещё предстоит построить.";
            else if (State.garrisonWorkers == 0)
                State.garrisonStatus = "В воинской части нет бойцов. Мобилизуйте резерв.";
            else if (State.battle.active)
                State.garrisonStatus = State.battle.defendersAlive > 0
                    ? "Снабжённые бойцы вышли к месту боя."
                    : "Нападающие продвигаются к цели. Боеспособных защитников в секторе нет.";
            else if (State.garrisonWorkersPresent == 0)
                State.garrisonStatus = State.sortieKind != 0 ? "Отряд находится на вылазке." : "Воинская часть ждёт прибытия бойцов.";
            else if (State.garrisonRationLimit < State.garrisonWorkersPresent)
                State.garrisonStatus = $"Норма ниже потребности бойцов на месте. Дефицит брикетов — {State.garrisonWorkersPresent - State.garrisonRationLimit}.";
            else if (outpostRations < garrisonSupply)
                State.garrisonStatus = $"Гарнизон ждёт доставку. Дефицит брикетов в воинских частях — {garrisonSupply - outpostRations}.";
            else
                State.garrisonStatus = $"Запас брикетов — {State.garrisonStock}. Выдача раз в сутки.";
            if (!State.battle.active && State.garrisonShortage > 0)
                State.garrisonStatus += $" Дефицит брикетов за прошлый период — {State.garrisonShortage}.";
        }

        private static bool Accept(out string error)
        {
            error = null;
            return true;
        }

        private static bool Reject(string message, out string error)
        {
            error = message;
            return false;
        }
    }
}
