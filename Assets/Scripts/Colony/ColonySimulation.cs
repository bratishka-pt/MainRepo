using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyRole { Civilian, Military, Solo }
    public enum BuildingKind
    {
        Housing, Farm, Outpost, Road, BrickPress, Recreation,
        Quarry, ClayPit, Foundry, WindGenerator, DesignOffice, BrickFactory, Workshop, Hospital, Stronghold,
        Pump, Treatment, HeatingPlant, AirPlant, Exchange, Recycling, Depot, Junction,
        Warehouse, Preserve, PrecisionShop, ElectronicsPlant, AssemblyHall
    }

    public enum CommandKind
    {
        Place, FarmWorkers, GarrisonWorkers,
        Guard, Fortify, Counterattack, Recon, TogglePause, GarrisonRations, Research, Demolish, Terraform, AssignDesigner,
        EnlistReserve, Mobilize, Discharge, SendToPit,
        FieldOrder, SetSquad, AutoDefense, RequestSupport, AnswerSupport, PackMedicine,
        LayLine, RemoveLine, MaintainLine, SwitchLine, ChangeLaw, Negotiate, SetPriority,
        ManageHabitat, SetProduction, SetDepotPolicy, CouncilProposal, CouncilResponse, DepartmentFund,
        CouncilSeat, SetInitiative, SetArmyPolicy, CancelSupport, SetExpress, SetCargoRule, SetCommander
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
        public bool append;
        public bool spread;
        public int endX, endZ;
        public int targetId;
        public int pathSignature;
        public bool buried;
        public bool urgent;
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
        public int services, demandMask, connectionMask, refuse, effluent;
        public bool priority;
        public bool Served(ServiceKind kind) => (services & (1 << (int)kind)) != 0;
        public bool waterCourierAssigned;
        public string waterStatus;
        public int productStock;
        public int[] bins = new int[CargoStock.Count];
        public int species, captive, husbandry, trained, lostFeedDays, productionMode, warehouseMode;
        public int subsidedUntil, wearCycles, lastAnimalYield;
        public const int ToolLife = 24;
        public int toolWear, repairedTools;
        public bool retrofitted;
        internal bool ToolReady => retrofitted && toolWear < ToolLife;
        public string supplyNote;
        public float fractionalOutput;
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
        public FrontierState frontier = new FrontierState();
        public ArmyState army = new ArmyState();
        public CityState city = new CityState();
        public SocietyState society = new SocietyState();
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
        public int TotalFood
        {
            get
            {
                int total = food + enrichedFood + farmStock + garrisonStock + inTransit;
                foreach (ColonyFighter f in battle.fighters) total += f.meals;
                return total;
            }
        }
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
        public int doctors;
        public int medicine = 6;
        public int fieldMeals;
        public BorderState border = new BorderState();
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

        public int WorkPercent => (satisfaction < 30 ? 50 : satisfaction < 60 ? 75 : 100)
            * (society?.WorkRate ?? 100) / 100;
        internal bool CanGrow => population >= 2 && population < housingCapacity && food + enrichedFood > population &&
            society.crisisUntil <= tick;
        private float GrowthFactor => (satisfaction < 30 ? 0.50f : satisfaction < 60 ? 0.75f : 1f) *
            (society.meals == 0 ? 0.6f : 1f);
        internal float MeanGrowthSeconds => ColonySimulation.SecondsPerDay * ColonySimulation.InitialResidents
            / (ColonySimulation.GrowthPerDay * Math.Max(1, population) * GrowthFactor);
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
        internal const int RaidWarningTicks = 2;
        private const int RaidClosureTicks = 2;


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
            State.army.seed = growthRandom.Next(1, int.MaxValue);
            logistics = new ColonyLogistics(State, firstNames, lastNames, terrain);
            combat = new ColonyCombat(State, logistics);
            combat.Initialize();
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
            SilverDust cloud = State.soil.clouds[State.soil.clouds.Count - 1];
            if (logistics.ByRiver(cloud.x, cloud.z, cloud.radius + 1f))
                State.border.riverPollution = Math.Min(50, State.border.riverPollution + 6);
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
            State.army ??= new ArmyState();
            if (State.army.seed == 0) State.army.seed = growthRandom.Next(1, int.MaxValue);
            State.frontier ??= new FrontierState();
            State.frontier.Restore(State);
            State.city ??= new CityState();
            State.society ??= new SocietyState();
            State.city.Recover();
            State.society.Recover();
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
            combat.Initialize();
            logistics.RefreshDustObstacles();
            // Saves from before wet mining have no carrier slots yet.
            if (State.freeColonists > 0 && State.buildings.Exists(b => b.IsComplete &&
                ((State.waterCouriers == 0 && b.kind == BuildingKind.Quarry && b.assignedWorkers > 0) ||
                 (State.frontier.suppliers == 0 && ColonyLogistics.UsesSupplies(b.kind)))))
                ReassignWorkers();
            AssignHomes();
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
                case CommandKind.SetArmyPolicy:
                    applied = SetArmyPolicy(command.targetId, command.value, out error);
                    break;
                case CommandKind.ManageHabitat:
                case CommandKind.SetProduction:
                case CommandKind.SetDepotPolicy:
                case CommandKind.CouncilProposal:
                case CommandKind.CouncilResponse:
                case CommandKind.DepartmentFund:
                    applied = FrontierCommand(role, command, out error);
                    break;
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
                case CommandKind.LayLine:
                case CommandKind.RemoveLine:
                case CommandKind.MaintainLine:
                case CommandKind.SwitchLine:
                case CommandKind.SetExpress:
                case CommandKind.SetCargoRule:
                case CommandKind.SetPriority:
                    applied = ChangeNetwork(command, out error);
                    break;
                case CommandKind.CouncilSeat:
                case CommandKind.ChangeLaw:
                case CommandKind.Negotiate:
                    applied = Govern(command, out error);
                    break;
                case CommandKind.FieldOrder:
                case CommandKind.SetInitiative:
                case CommandKind.SetSquad:
                case CommandKind.SetCommander:
                case CommandKind.AutoDefense:
                    applied = combat.Command(command, out error);
                    break;
                case CommandKind.RequestSupport:
                case CommandKind.CancelSupport:
                case CommandKind.AnswerSupport:
                case CommandKind.PackMedicine:
                    applied = Support(command, out error);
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
            if (dusty && State.soil.Advance(seconds * (1f + 0.25f * State.frontier.dustBonus)))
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
            built |= InstallLines(seconds);
            bool fighting = AdvanceOperations(seconds);
            bool changed = moved || built || drafted || fighting || dusty || production || grew;
            if (changed) UpdateStatus();
            return changed;
        }

        public bool Advance()
        {
            if (State.paused || State.ended)
                return false;

            State.tick++;
            ExpireSupport();
            if (State.frontier.proposal != 0 && State.tick >= State.frontier.expires) ExpireDecision();
            AdvanceWeather();
            combat.EconomyTick();
            if (State.GarrisonOnAlert || State.frontier.emergencyUntil > State.tick)
                logistics.RecallGarrisonRest();
            RefreshIndustryPresence();
            RefreshGrid(true);
            HarvestAndFeed();
            combat.SecureVeins();
            RefreshIndustryPresence();
            ProduceIndustry();
            AdvanceFrontier();
            if (State.tick % TicksPerDay == 0)
            {
                UpdateHunger();
                if (State.population > 0)
                {
                    CivicDay();
                    ArmyDay();
                    CouncilDay();
                }
            }
            if (State.population == 0)
            {
                End(false, "Колония потеряла всех жителей.");
            }
            else
            {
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
            role == ColonyRole.Solo || role == (IsMilitarySite(kind) ? ColonyRole.Military : ColonyRole.Civilian);

        internal static bool IsMilitarySite(BuildingKind kind) =>
            kind == BuildingKind.Outpost || kind == BuildingKind.Stronghold;

        private static bool CanIssue(ColonyRole role, ColonyCommand command)
        {
            switch (command.kind)
            {
                case CommandKind.ManageHabitat:
                case CommandKind.SetProduction:
                case CommandKind.SetDepotPolicy:
                    return role == ColonyRole.Solo || role == ColonyRole.Civilian;
                case CommandKind.CouncilProposal:
                case CommandKind.CouncilResponse:
                case CommandKind.DepartmentFund:
                    return role == ColonyRole.Solo || role == ColonyRole.Civilian || role == ColonyRole.Military;
                case CommandKind.Place:
                    return CanBuild(role, command.building);
                case CommandKind.LayLine:
                case CommandKind.RemoveLine:
                case CommandKind.MaintainLine:
                case CommandKind.SwitchLine:
                case CommandKind.SetExpress:
                case CommandKind.SetCargoRule:
                case CommandKind.CouncilSeat:
                case CommandKind.ChangeLaw:
                case CommandKind.Negotiate:
                case CommandKind.SetPriority:
                case CommandKind.AnswerSupport:
                case CommandKind.PackMedicine:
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
                case CommandKind.SetArmyPolicy:
                case CommandKind.FieldOrder:
                case CommandKind.SetInitiative:
                case CommandKind.SetSquad:
                case CommandKind.SetCommander:
                case CommandKind.AutoDefense:
                case CommandKind.RequestSupport:
                case CommandKind.CancelSupport:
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
            if (site.kind == BuildingKind.Hospital && State.battle.fighters.Exists(f => f.hospital == site.id))
                return Reject("Сначала завершите эвакуацию и лечение.", out error);
            if (site.kind == BuildingKind.Outpost && logistics.DeployedAt(site) > 0)
                return Reject("Дождитесь возвращения отряда в эту воинскую часть.", out error);

            BuildingPlan plan = ColonyDevelopment.GetBuilding(site.kind);
            if (site.IsBlueprint)
            {
                logistics.ReceiveShipment(ColonyCargo.Bricks, site.reservedBricks);
                State.today.bricksIn += site.reservedBricks;
                logistics.ReceiveShipment(ColonyCargo.Materials, site.reservedMaterials);
                State.today.materialsIn += site.reservedMaterials;
                logistics.ReceiveShipment(ColonyCargo.Metal, site.reservedMetal);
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
            if (site.kind == BuildingKind.Preserve) ReleaseHerd(site);
            RemoveConnections(site.id);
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
            if (State.society.charter == 1) workRate *= 0.9f;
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
                if (!selected.Contains(person.id) || person.pitId != 0 || State.border.civilian == person.id) continue;
                if (enlist && person.service == ServiceStatus.Civilian)
                {
                    person.civilianJob = person.job;
                    person.service = ServiceStatus.Reserve;
                }
                else if (command.kind == CommandKind.Mobilize && person.service == ServiceStatus.Reserve)
                    person.service = ServiceStatus.Active;
                else if (command.kind == CommandKind.Discharge && person.Serving)
                {
                    if (person.detached || person.wound > 0) continue;
                    person.squad = 0;
                    person.commander = false;
                    person.ready = false;
                    person.militiaVolunteer = false;
                    person.service = ServiceStatus.Reserve;
                }
                else continue;
                changed = true;
            }
            if (!changed) return Reject("Нет доступных жителей. Дождитесь возвращения и лечения.", out error);
            if (!enlist) ReassignWorkers();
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
            int routes = State.farmCapacity / WorkersPerSite;
            State.courierWorkers = needsCourier ? Math.Min(Math.Max(0, available),
                Math.Min(4, 1 + Math.Min(routes / 3, State.population / 20))) : 0;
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
            int vitalCarrier = available > 1 && (State.farmCapacity > 0 ||
                State.buildings.Exists(b => b.IsComplete && b.kind == BuildingKind.Hospital)) ? 1 : 0;
            available -= vitalCarrier;
            State.doctors = 0;
            foreach (ColonyBuilding clinic in State.buildings)
            {
                if (clinic.kind != BuildingKind.Hospital || !clinic.IsComplete) continue;
                clinic.assignedWorkers = Math.Min(1, available);
                State.doctors += clinic.assignedWorkers;
                available -= clinic.assignedWorkers;
            }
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
            // Dedicated runs keep the new plants and district stores independent of construction.
            int requests = State.buildings.FindAll(b => b.IsComplete && ColonyLogistics.UsesSupplies(b.kind) &&
                (!ColonyDevelopment.IsFactory(b.kind) || State.HasResearch(ResearchKind.Husbandry) ||
                 State.HasResearch(ResearchKind.LocalMachinery))).Count;
            State.frontier.suppliers = vitalCarrier + Math.Min(Math.Max(0, available),
                Math.Max(0, Math.Min(6, (requests + 1) / 2) - vitalCarrier));
            available -= State.frontier.suppliers - vitalCarrier;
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
            State.freeColonists = State.population - State.courierWorkers - State.industryCourierWorkers - State.waterCouriers - State.frontier.suppliers
                - State.farmWorkers - serving - State.constructionWorkers
                - State.processorWorkers - State.industryWorkers - designers - miners - State.doctors;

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
            AssignHomes();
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
                    State.drawingRatePercent += designer.DrawingSpeedPercent * State.society.WorkRate *
                        (office.Served(ServiceKind.Comms) ? 125 : 100) / 10000;
            }
        }

        private bool AdvanceDrawing(float seconds)
        {
            if (!State.DrawingInProgress || State.drawingRatePercent == 0)
                return false;

            ResearchPlan plan = ColonyDevelopment.GetResearch((ResearchKind)State.activeResearch);
            float worked = Math.Min(seconds, Math.Max(0f, plan.WorkSeconds - State.drawingProgress) *
                100f / State.drawingRatePercent);
            foreach (ColonyBuilding office in State.buildings)
            {
                if (office.kind != BuildingKind.DesignOffice || !office.IsComplete || !office.designerPresent) continue;
                ColonyPerson designer = logistics.DesignerAt(office);
                if (designer != null) designer.PracticeDrawing(worked);
            }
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
            if (State.activeResearch == (int)ResearchKind.Husbandry || State.activeResearch == (int)ResearchKind.LocalMachinery)
                ReassignWorkers();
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

        private int ShiftYield(ColonyBuilding b, int units, float scale = 1f)
        {
            float amount = b.fractionalOutput + units * State.society.WorkRate * scale / 100f;
            int whole = (int)Math.Floor(amount + 0.00001f);
            b.fractionalOutput = Math.Max(0f, amount - whole);
            return whole;
        }

        private void ProduceIndustry()
        {
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind != BuildingKind.Quarry || building.industryWorkersPresent == 0 ||
                    building.rawStock >= CargoStock.OreLimit || building.subsidedUntil > State.tick ||
                    State.soil.DustAt(building.Footprint) > 0f)
                    continue;

                int output = ShiftYield(building, ColonyDevelopment.QuarryOutput(State),
                    State.society.charter == 1 ? 0.9f : 1f);
                output = Math.Min(output, CargoStock.OreLimit - building.rawStock);
                Settlement vein = State.border.VeinAt(building.Footprint);
                if (output > 0 && vein != null && vein.ActiveVein)
                {
                    int bonus = Math.Min(2, Math.Min(vein.oreLeft, CargoStock.OreLimit - building.rawStock - output));
                    output += bonus;
                    vein.oreLeft -= bonus;
                    if (vein.oreLeft == 0)
                    {
                        vein.secured = false;
                        vein.hold = 0;
                        State.eventText = $"Богатая жила у {vein.veinX}, {vein.veinZ} исчерпана. Шахта работает в обычном режиме.";
                    }
                }
                building.rawStock += output;
                State.frontier.emissions += building.waterStock == 0 ? 3 : 1;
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

            bool automation = State.HasResearch(ResearchKind.Automation);
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!ColonyDevelopment.IsFactory(building.kind) || building.industryWorkersPresent == 0 ||
                    building.rawStock < ColonyDevelopment.FactoryRawCost)
                    continue;
                bool workshop = building.kind == BuildingKind.Workshop;
                bool powered = building.Served(ServiceKind.Power);
                bool machining = powered && building.ToolReady;
                int extra = machining ? 1 : 0;
                if (automation && powered)
                    extra += workshop ? ColonyDevelopment.AutomationWorkshopBonus : ColonyDevelopment.AutomationFoundryBonus;
                int units = workshop ? ColonyDevelopment.WorkshopOutput(State) : 1;
                float scale = State.frontier.path == 5 ? 1.25f : 1f;
                int expected = (int)Math.Floor(building.fractionalOutput + units * State.society.WorkRate * scale / 100f + 0.00001f);
                if (building.productStock + expected + extra > CargoStock.ProductLimit) continue;
                building.rawStock -= ColonyDevelopment.FactoryRawCost;
                State.today.rawOreOut += ColonyDevelopment.FactoryRawCost;
                int before = building.productStock;
                building.productStock += ShiftYield(building, units, scale) + extra;
                if (machining) building.toolWear++;
                State.frontier.emissions += workshop ? 1 : 2;
                if (workshop) State.today.materialsIn += building.productStock - before;
                else State.today.metalIn += building.productStock - before;
            }
        }

        private void HarvestAndFeed()
        {
            int organic = (int)ColonyCargo.Organics;
            int shipWaste = Math.Min(State.landingResidents, CargoStock.Room(State, ColonyCargo.Organics));
            State.wasteFifths += shipWaste;
            State.today.wasteInFifths += shipWaste;
            if (shipWaste < State.landingResidents) State.city.ship.refuse = Math.Min(40, State.city.ship.refuse + 1);
            foreach (ColonyBuilding home in State.buildings)
            {
                if (home.kind != BuildingKind.Housing || !home.IsComplete) continue;
                int generated = Math.Min(home.residents, Math.Max(0, 100 - home.bins[organic]));
                home.bins[organic] += generated;
                State.today.wasteInFifths += generated;
                if (generated < home.residents) home.refuse = Math.Min(40, home.refuse + 1);
            }
            State.garrisonFed = 0;
            State.fieldMeals = 0;
            int presentGarrison = 0;
            int remainingRations = State.garrisonRationLimit;
            bool endOfDay = State.tick % TicksPerDay == 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm && building.foodStock < CargoStock.FarmLimit &&
                    building.bins[organic] >= WastePerFarm &&
                    logistics.WorkersAt(building, ColonyJob.Farm) > 0)
                {
                    building.bins[organic] -= WastePerFarm;
                    State.today.wasteOutFifths += WastePerFarm;
                    int harvest = disruptedHarvests > 0 ? FarmYield / 2 : FarmYield;
                    harvest = ShiftYield(building, harvest + (building.Served(ServiceKind.Water) ? 1 : 0),
                        State.frontier.HarvestFactor(State, building));
                    harvest = Math.Min(harvest, CargoStock.FarmLimit - building.foodStock);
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
            if (endOfDay)
                State.fieldMeals = combat.ConsumeFieldMeals();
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
                    int amount = Math.Min(press.bins[(int)ColonyCargo.Food], PressBatch * logistics.WorkersAt(press, ColonyJob.Processor));
                    amount = Math.Min(amount, Math.Max(0, 24 - press.bins[(int)ColonyCargo.Enriched]));
                    press.bins[(int)ColonyCargo.Food] -= amount;
                    press.bins[(int)ColonyCargo.Enriched] += amount;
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
                State.productionToday = 0;
                int civilians = Math.Max(0, State.population - State.garrisonFed - State.fieldMeals);
                int demand = CivilianMeals(civilians);
                State.dailyBalance = State.foodProduced - demand - State.garrisonFed - State.fieldMeals;
                State.enrichedEaten = Math.Min(State.enrichedFood, demand);
                State.enrichedFood -= State.enrichedEaten;
                // Extra portions are optional and may only come from the colony's own stock.
                int baseNeed = Math.Min(civilians, demand);
                int basic = Math.Max(0, baseNeed - State.enrichedEaten);
                State.cityShortage = logistics.ConsumeFood(basic);
                int extra = Math.Min(State.food, Math.Max(0, demand - Math.Max(baseNeed, State.enrichedEaten)));
                State.food -= extra;
                State.society.extraServed = demand > baseNeed && basic + extra + State.enrichedEaten >= demand && State.cityShortage == 0;
                State.cityFed = Math.Max(0, State.population - State.cityShortage);
                State.basicFoodEaten = basic - State.cityShortage + extra + State.garrisonFed;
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
            combat.RemoveDefender(lost);
            ReassignWorkers();
            State.eventText = "Из-за двух суток нехватки продовольствия колония потеряла одного жителя.";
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
            RefreshIndustryPresence();
            RefreshGrid(false);
            RefreshDesigners();
            RefreshSociety();
            State.restingColonists = logistics.RestingColonists;
            State.farmStock = 0;
            State.farmWorkersPresent = 0;
            State.processorWorkersPresent = 0;
            State.garrisonStock = 0;
            State.garrisonWorkersPresent = 0;
            logistics.UpdateReadiness();
            State.garrisonReady = 0;
            foreach (ColonyPerson person in State.logistics.people)
                if (person.ready) State.garrisonReady++;
            State.garrisonOnBreak = logistics.GarrisonOnBreak;
            State.garrisonReturning = logistics.GarrisonReturning;
            State.inTransit = logistics.FoodInTransit;
            logistics.ReportSalvage();
            State.rawInTransit = logistics.RawBeingCarried;
            State.localRawStock = logistics.RawAwaitingPickup;
            int activeFarms = 0, suppliedFarms = 0;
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
                    {
                        activeFarms++;
                        if (building.bins[(int)ColonyCargo.Organics] >= WastePerFarm) suppliedFarms++;
                    }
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
                State.farmStatus = State.buildings.Exists(b => b.kind == BuildingKind.Farm && b.foodStock >= CargoStock.FarmLimit)
                    ? "Заполнен склад фермы. Нужен вывоз брикетов." : suppliedFarms == 0 ?
                    "Фермам нужна доставка органики. Проверьте снабженцев и путь от корабля." :
                    $"Следующий такт · {suppliedFarms} из {activeFarms} ферм обеспечены органикой.";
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
                    ? "Бойцы вне части. Проверьте назначенные приказы."
                    : "Нападающие продвигаются к цели. Боеспособных защитников в секторе нет.";
            else if (State.garrisonWorkersPresent == 0)
                State.garrisonStatus = logistics.DeployedGarrison > 0 ? "Отделения вне части или в госпитале." : "Воинская часть ждёт прибытия бойцов.";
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
