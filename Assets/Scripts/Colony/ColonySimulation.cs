using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyRole { Civilian, Military, Solo }
    public enum BuildingKind { Housing, Farm, Outpost, Road, MeatProcessor, Recreation }

    public enum CommandKind
    {
        Place, FarmWorkers, GarrisonWorkers, CityRations,
        Guard, Fortify, Counterattack, Recon, TogglePause, GarrisonRations, Research
    }

    [Serializable]
    public sealed class ColonyCommand
    {
        public CommandKind kind;
        public BuildingKind building;
        public int x;
        public int z;
        public bool freePlacement;
        public float positionX;
        public float positionZ;
        public int value;
    }

    [Serializable]
    public sealed class ColonyBuilding
    {
        public BuildingKind kind;
        public int x;
        public int z;
        public bool freePlacement;
        public float positionX;
        public float positionZ;
        public int foodStock;
        public int assignedWorkers;
        public float workLeft;
        public int builders;
        public int buildersPresent;

        public bool IsComplete => workLeft <= 0f;
        internal ColonyFootprint Footprint => freePlacement
            ? new ColonyFootprint(positionX, positionZ) : new ColonyFootprint(x, z);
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

    [Serializable]
    public sealed class ColonyState
    {
        public int tick;
        public bool paused = true;
        public int population = 6;
        public int housingCapacity = 6;
        public int food = 24;
        public int rawAlienMeat;
        public int preparedMeat;
        public int meatPreparedThisTick;
        public int basicFoodEaten;
        public int meatEaten;
        public int satisfaction = 70;
        public int restCapacity;
        public int restingColonists;
        public int completedRestVisits;
        public int materials = 48;
        public int freeColonists = 6;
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
        public int constructionWorkers;
        public int farmCapacity;
        public int processorCapacity;
        public int garrisonCapacity;
        public int cityRations = 8;
        public int garrisonRationLimit = 4;
        public int garrisonRations;
        public int foodProduced;
        public int farmStock;
        public int garrisonStock;
        public int garrisonReserveTicks;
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
        public int sortieKind;
        public int sortieEndsAt;
        public int nextRaidTick = 8;
        public int incomingSector;
        public int raidStrength = 4;
        public int raidsSurvived;
        public int raidBreaches;
        public bool ended;
        public bool won;
        public string eventText = "Экспедиция высадилась. Начните строительство и подготовьте гарнизон к первому налёту.";
        public string farmStatus;
        public string cityStatus;
        public string garrisonStatus;
        public List<ColonyBuilding> buildings = new List<ColonyBuilding>();
        public ColonyLogisticsState logistics = new ColonyLogisticsState();
        public ColonyRaidArea raidArea = new ColonyRaidArea();
        public ColonyBattleState battle = new ColonyBattleState();

        public int WorkPercent => satisfaction < 30 ? 50 : satisfaction < 60 ? 75 : 100;
        public bool GarrisonOnAlert => !ended && (battle.active ||
            (nextRaidTick > 0 && nextRaidTick - tick <= ColonySimulation.RaidWarningTicks));

        public bool HasResearch(ResearchKind research) => (researchMask & (1 << (int)research)) != 0;
    }

    public sealed class ColonySimulation
    {
        public const int MapSize = 100;
        public const int MaxRations = 60;
        internal const string FoodBrickName = "Низкокалорийные пищевые брикеты";
        internal const float TickDuration = 15f;
        internal const int RestPlacesPerModule = 3;

        private const int FarmStorageCapacity = 32;
        private const int RawMeatCapacity = 72;
        private const int PreparedMeatCapacity = 48;
        private const int MeatPerRaider = 8;
        private const int MeatPerWorker = 4;
        private const int GrowthProgressRequired = 300;
        private const int RestRecoveryPerVisit = 12;
        private const int WorkersPerSite = 4;
        private const int HarvestPerFarmer = 4;
        private const int RaidInterval = 8;
        private const int RaidCount = 3;
        internal const int RaidWarningTicks = 2;
        private const int RaidClosureTicks = 2;
        private const int Reserve = 3;
        private const int CounterattackSortie = 1;
        private const int BlueprintSortie = 2;
        private const int SupplySortie = 3;

        private static readonly string[] SectorNames = { "Север", "Восток", "Запад" };

        private readonly ColonyLogistics logistics;
        private readonly ColonyCombat combat;
        private int growthProgress;
        private int hungryTicks;
        private int disruptedHarvests;
        private int nextRaidNumber;
        private int nextFortificationTick;
        private string finalRaidReport;

        public ColonyState State { get; } = new ColonyState();

        public ColonySimulation() : this(null, null)
        {
        }

        internal ColonySimulation(IReadOnlyList<string> firstNames, IReadOnlyList<string> lastNames)
        {
            logistics = new ColonyLogistics(State, firstNames, lastNames);
            combat = new ColonyCombat(State, logistics);
            ReassignWorkers();
            UpdateStatus();
        }

        public bool Apply(ColonyRole role, ColonyCommand command, out string error)
        {
            if (command == null || !CanIssue(role, command.kind))
                return Reject("Эта команда недоступна вашей роли.", out error);

            if (State.ended)
                return Reject("Сессия завершена.", out error);

            bool applied;
            switch (command.kind)
            {
                case CommandKind.Place:
                    applied = Place(command, out error);
                    break;
                case CommandKind.FarmWorkers:
                case CommandKind.GarrisonWorkers:
                    return Reject("Работники фермы и бойцы гарнизона назначаются автоматически.", out error);
                case CommandKind.CityRations:
                    applied = ChangeRations(ref State.cityRations, command.value, out error);
                    break;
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
                case CommandKind.Research:
                    applied = BeginResearch((ResearchKind)command.value, out error);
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

            bool moved = logistics.Advance(seconds);
            bool built = AdvanceConstruction(seconds);
            bool fighting = State.battle.active;
            if (fighting)
                AdvanceBattle(seconds);
            if (moved || built || fighting)
                UpdateStatus();
            return moved || built || fighting;
        }

        public bool Advance()
        {
            if (State.paused || State.ended)
                return false;

            State.tick++;
            if (State.GarrisonOnAlert)
                logistics.RecallGarrisonRest();
            HarvestAndFeed();
            UpdatePopulation();
            if (State.population == 0)
            {
                End(false, "Колония потеряла всех жителей.");
            }
            else
            {
                if (State.sortieKind != 0 && State.tick >= State.sortieEndsAt)
                    FinishSortie();
                if (State.activeResearch >= 0 && State.tick >= State.researchEndsAtTick)
                    FinishResearch();
                if (State.raidArea.IsClosed && State.tick >= State.raidArea.opensAtTick)
                    OpenRaidArea();
                if (!State.ended && !State.battle.active && State.nextRaidTick > 0 && State.tick >= State.nextRaidTick)
                    BeginRaid();
                UpdateRaidWarning();
                if (!State.ended)
                    logistics.ScheduleRest();
            }

            UpdateStatus();
            return true;
        }

        private static bool CanIssue(ColonyRole role, CommandKind kind)
        {
            switch (kind)
            {
                case CommandKind.Place:
                case CommandKind.FarmWorkers:
                case CommandKind.GarrisonWorkers:
                case CommandKind.CityRations:
                case CommandKind.GarrisonRations:
                    return role == ColonyRole.Civilian || role == ColonyRole.Solo;
                case CommandKind.Guard:
                case CommandKind.Fortify:
                case CommandKind.Counterattack:
                case CommandKind.Recon:
                case CommandKind.Research:
                    return role == ColonyRole.Military || role == ColonyRole.Solo;
                case CommandKind.TogglePause:
                    return role == ColonyRole.Civilian || role == ColonyRole.Military || role == ColonyRole.Solo;
                default:
                    return false;
            }
        }

        private bool Place(ColonyCommand command, out string error)
        {
            var footprint = command.freePlacement ? new ColonyFootprint(command.positionX, command.positionZ)
                : new ColonyFootprint(command.x, command.z);
            error = ColonyDevelopment.PlacementError(State, command.building, footprint);
            if (error != null)
                return false;
            BuildingPlan plan = ColonyDevelopment.GetBuilding(command.building);

            State.materials -= plan.Materials;
            State.buildings.Add(new ColonyBuilding
            {
                kind = command.building,
                x = (int)Math.Floor(footprint.X + 0.5f),
                z = (int)Math.Floor(footprint.Z + 0.5f),
                freePlacement = command.freePlacement,
                positionX = footprint.X,
                positionZ = footprint.Z,
                workLeft = plan.TotalWork
            });
            ReassignWorkers();
            return Accept(out error);
        }

        private bool AdvanceConstruction(float seconds)
        {
            bool changed = false;
            bool completed = false;
            float workRate = State.HasResearch(ResearchKind.ModularAssembly) ? 1.5f : 1f;
            workRate *= State.WorkPercent / 100f;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.IsComplete)
                    continue;

                int present = logistics.WorkersAt(building, ColonyJob.Builder);
                changed |= building.buildersPresent != present;
                building.buildersPresent = present;
                if (present == 0)
                    continue;

                building.workLeft = Math.Max(0f, building.workLeft - present * seconds * workRate);
                changed = true;
                if (!building.IsComplete)
                    continue;

                building.builders = 0;
                building.buildersPresent = 0;
                CompleteBuilding(building);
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

        private void CompleteBuilding(ColonyBuilding building)
        {
            switch (building.kind)
            {
                case BuildingKind.Housing:
                    State.housingCapacity += 6;
                    break;
                case BuildingKind.Farm:
                    State.farmCapacity += WorkersPerSite;
                    break;
                case BuildingKind.Outpost:
                    State.garrisonCapacity += WorkersPerSite;
                    break;
                case BuildingKind.MeatProcessor:
                    State.processorCapacity++;
                    break;
                case BuildingKind.Recreation:
                    State.restCapacity += RestPlacesPerModule;
                    break;
            }

            State.eventText = $"Строительство завершено — «{ColonyDevelopment.GetBuilding(building.kind).Name}».";
        }

        private void ReassignWorkers()
        {
            bool needsCourier = State.farmCapacity > 0 || State.garrisonCapacity > 0;
            int deployed = logistics.DeployedGarrison;
            State.courierWorkers = State.population > deployed && needsCourier ? 1 : 0;
            int available = State.population - State.courierWorkers - deployed;
            int postCapacity = State.garrisonCapacity - deployed;
            // Staff enough farmers for the colony and the first outpost before filling remaining jobs.
            int foodDemand = State.population + Math.Min(State.garrisonCapacity, WorkersPerSite);
            int preferredFarmCrew = Math.Max(3, (foodDemand + HarvestPerFarmer - 1) / HarvestPerFarmer);
            int reserveForBuilders = State.buildings.Exists(building => !building.IsComplete) && available > 0 ? 1 : 0;
            int reserveForPost = postCapacity > 0 && deployed == 0 && available - reserveForBuilders >= 2 ? 1 : 0;
            int farmCrew = Math.Min(State.farmCapacity, Math.Min(preferredFarmCrew, available - reserveForPost - reserveForBuilders));
            available -= farmCrew;
            State.constructionWorkers = AssignBuilders(available - reserveForPost);
            available -= State.constructionWorkers;
            State.processorWorkers = Math.Min(State.processorCapacity, available - reserveForPost);
            available -= State.processorWorkers;
            int postCrew = Math.Min(postCapacity, available);
            available -= postCrew;
            farmCrew += Math.Min(State.farmCapacity - farmCrew, available);

            State.farmWorkers = farmCrew;
            State.garrisonWorkers = postCrew + deployed;
            State.freeColonists = State.population - State.courierWorkers - State.farmWorkers
                - State.garrisonWorkers - State.constructionWorkers - State.processorWorkers;

            int farmersLeft = State.farmWorkers;
            int processorsLeft = State.processorWorkers;
            int defendersLeft = postCrew;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm)
                {
                    building.assignedWorkers = Math.Min(WorkersPerSite, farmersLeft);
                    farmersLeft -= building.assignedWorkers;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    int committed = logistics.DeployedAt(building);
                    int assigned = Math.Min(WorkersPerSite - committed, defendersLeft);
                    building.assignedWorkers = committed + assigned;
                    defendersLeft -= assigned;
                }
                else if (building.kind == BuildingKind.MeatProcessor)
                {
                    building.assignedWorkers = Math.Min(1, processorsLeft);
                    processorsLeft -= building.assignedWorkers;
                }
            }

            logistics.Reassign();
        }

        private int AssignBuilders(int available)
        {
            int assigned = 0;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.IsComplete)
                    continue;

                building.builders = Math.Min(available, ColonyDevelopment.GetBuilding(building.kind).CrewLimit);
                available -= building.builders;
                assigned += building.builders;
            }

            return assigned;
        }

        private static bool ChangeRations(ref int limit, int delta, out string error)
        {
            if (delta != 1 && delta != -1)
                return Reject("Изменяйте норму на один паёк за команду.", out error);

            int rations = limit + delta;
            if (rations < 0 || rations > MaxRations)
                return Reject("Достигнут предел нормы пайков.", out error);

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
                return Reject("Для вылазки нужны два бойца на блокпосту, получившие брикеты.", out error);
            if (kind == CounterattackSortie && State.raidStrength <= 2)
                return Reject("Угроза ближайшего налёта уже минимальна.", out error);
            if (State.tick + 2 > RaidInterval * RaidCount)
                return Reject("Отряд не успеет вернуться до окончания сценария.", out error);

            if (!logistics.TrySendOnSortie(2))
                return Reject("Дождитесь возвращения смены, чтобы оставить дежурных на блокпосту.", out error);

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
                    State.eventText = "Разведчики доставили чертёж. Его можно потратить в дереве исследований.";
                    break;
                case SupplySortie:
                    State.food = Math.Min(ColonyLogistics.WarehouseCapacity, State.food + 12);
                    State.materials += 12;
                    State.eventText = "Разведчики доставили на склад корабля до 12 ед. пищевых брикетов и 12 ед. материалов.";
                    break;
            }

            State.sortieKind = 0;
            State.sortieEndsAt = 0;
            logistics.ReturnFromSortie();
            ReassignWorkers();
        }

        private bool BeginResearch(ResearchKind research, out string error)
        {
            ResearchPlan plan = ColonyDevelopment.GetResearch(research);
            if (plan == null)
                return Reject("Неизвестное исследование.", out error);
            if (State.HasResearch(research) || State.activeResearch >= 0)
                return Reject("Исследование уже завершено или колония изучает другую технологию.", out error);
            string requirement = ColonyDevelopment.ResearchRequirement(State, plan);
            if (requirement != null)
                return Reject(requirement + ".", out error);
            if (State.blueprints < ResearchPlan.BlueprintCost)
                return Reject("Для исследования нужен чертёж из разведки.", out error);

            State.blueprints -= ResearchPlan.BlueprintCost;
            State.activeResearch = (int)research;
            State.researchEndsAtTick = State.tick + plan.Duration;
            State.eventText = $"Начато исследование «{plan.Name}».";
            return Accept(out error);
        }

        private void FinishResearch()
        {
            ResearchKind research = (ResearchKind)State.activeResearch;
            State.researchMask |= 1 << (int)research;
            State.activeResearch = -1;
            State.researchEndsAtTick = 0;
            State.eventText = $"Исследование «{ColonyDevelopment.GetResearch(research).Name}» завершено.";
        }

        private void HarvestAndFeed()
        {
            State.foodProduced = 0;
            PrepareRations();
            State.garrisonFed = 0;
            int presentGarrison = 0;
            int remainingRations = State.garrisonRationLimit;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm)
                {
                    int harvest = GetNextHarvest(building, out _);
                    building.foodStock += harvest;
                    State.foodProduced += harvest;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    int present = logistics.WorkersAt(building, ColonyJob.Garrison);
                    presentGarrison += present;
                    int rations = Math.Min(present, remainingRations);
                    int fed = logistics.FeedGarrison(building, Math.Min(building.foodStock, rations));
                    remainingRations -= fed;
                    building.foodStock -= fed;
                    State.garrisonFed += fed;
                }
            }

            State.garrisonRations = State.garrisonFed;
            State.cityShortage = State.population - State.cityFed;
            State.garrisonShortage = presentGarrison - State.garrisonFed;
            if (disruptedHarvests > 0)
                disruptedHarvests--;
            UpdateSatisfaction();
        }

        private void PrepareRations()
        {
            State.meatPreparedThisTick = 0;
            if (State.HasResearch(ResearchKind.MeatProcessing) && State.rawAlienMeat > 0)
            {
                int workers = 0;
                foreach (ColonyBuilding building in State.buildings)
                {
                    if (building.kind == BuildingKind.MeatProcessor && building.IsComplete)
                        workers += logistics.WorkersAt(building, ColonyJob.Processor);
                }
                int capacity = workers * MeatPerWorker * State.WorkPercent / 100;
                int prepared = Math.Min(State.rawAlienMeat,
                    Math.Min(capacity, PreparedMeatCapacity - State.preparedMeat));
                State.rawAlienMeat -= prepared;
                State.preparedMeat += prepared;
                State.meatPreparedThisTick = prepared;
            }

            int limit = Math.Min(State.population, State.cityRations);
            State.meatEaten = Math.Min(State.preparedMeat, limit);
            State.basicFoodEaten = Math.Min(State.food, limit - State.meatEaten);
            State.cityFed = State.basicFoodEaten + State.meatEaten;
            State.preparedMeat -= State.meatEaten;
            State.food -= State.basicFoodEaten;
        }

        private void UpdateSatisfaction()
        {
            State.completedRestVisits = logistics.TakeCompletedRestVisits();
            int hungry = State.population - State.cityFed;
            int dietEffect = State.meatEaten * 6 - State.basicFoodEaten * 2 - hungry * 6;
            int restEffect = State.completedRestVisits * RestRecoveryPerVisit;
            int change = (int)Math.Round((dietEffect + restEffect) / (double)State.population, MidpointRounding.AwayFromZero);
            State.satisfaction = Math.Min(100, Math.Max(0, State.satisfaction + change));
        }

        private int GetNextHarvest(ColonyBuilding farm, out int workersPresent)
        {
            workersPresent = logistics.WorkersAt(farm, ColonyJob.Farm);
            int yieldPerWorker = disruptedHarvests > 0 ? HarvestPerFarmer / 2 : HarvestPerFarmer;
            int freeStorage = Math.Max(0, FarmStorageCapacity - farm.foodStock);
            return Math.Min(freeStorage, workersPresent * yieldPerWorker * State.WorkPercent / 100);
        }

        private void UpdatePopulation()
        {
            if (State.cityFed >= State.population)
            {
                hungryTicks = 0;
                growthProgress = Math.Min(GrowthProgressRequired, growthProgress + State.WorkPercent);
                if (growthProgress >= GrowthProgressRequired && State.population < State.housingCapacity)
                {
                    State.population++;
                    growthProgress = 0;
                    ReassignWorkers();
                    State.eventText = "Жильё и стабильное питание позволили колонии вырасти.";
                }

                return;
            }

            growthProgress = 0;
            if (++hungryTicks < 2)
                return;

            hungryTicks = 0;
            int lost = logistics.RemoveHungryPerson();
            State.population--;
            if (State.battle.active && lost > 0)
                combat.RemoveDefender(lost);
            ReassignWorkers();
            State.eventText = "Из-за двух периодов нехватки продовольствия колония потеряла одного жителя.";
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
                    State.food = Math.Max(0, State.food - 4);
                    disruptedHarvests = 2;
                    State.eventText = $"Прорыв в секторе «{sector}». Часть запасов потеряна, урожай снижен на два периода.";
                }
            }
            State.eventText += $" Потери гарнизона — {State.battle.defenderLosses}, нападающих — {State.battle.attackerLosses}.";
            int recovered = Math.Min(RawMeatCapacity - State.rawAlienMeat, State.battle.attackerLosses * MeatPerRaider);
            if (recovered > 0)
            {
                State.rawAlienMeat += recovered;
                State.eventText += $" После боя на склад собрано {recovered} ед. сырого мяса.";
            }

            nextRaidNumber++;
            if (nextRaidNumber == RaidCount)
            {
                State.nextRaidTick = 0;
                finalRaidReport = State.eventText;
                if (!State.raidArea.IsClosed)
                    FinishScenario();
                return;
            }

            State.incomingSector = nextRaidNumber;
            State.nextRaidTick += RaidInterval;
            State.raidStrength = 4 + nextRaidNumber * 2;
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
            if (State.nextRaidTick == 0)
                FinishScenario();
            else
                State.eventText = "Участок снова проходим. Носильщик может вернуться на тропу.";
        }

        private void FinishScenario()
        {
            bool hasDefense = logistics.ReadyGarrison > 0 ||
                (State.battle.defendersAlive > 0 && State.garrisonWorkers > 0);
            bool won = State.raidBreaches < 2 && hasDefense && State.housingCapacity > 6;
            string result = won
                ? "Экспедиция удержала плацдарм."
                : "Плацдарм не удержан. Нужны жилой модуль, снабжённый пост и не более одного прорыва.";
            End(won, finalRaidReport + " " + result);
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
            State.restingColonists = logistics.RestingColonists;
            State.farmStock = 0;
            State.farmWorkersPresent = 0;
            State.processorWorkersPresent = 0;
            State.garrisonStock = 0;
            State.garrisonWorkersPresent = 0;
            State.garrisonReady = logistics.ReadyGarrison;
            State.garrisonOnBreak = logistics.GarrisonOnBreak;
            State.garrisonReturning = logistics.GarrisonReturning;
            int potentialHarvest = 0;
            int outpostRations = 0;
            int remainingRations = State.garrisonRationLimit;
            int reserveTicks = int.MaxValue;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (!building.IsComplete)
                    continue;
                if (building.kind == BuildingKind.Farm)
                {
                    State.farmStock += building.foodStock;
                    potentialHarvest += GetNextHarvest(building, out int present);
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
                        reserveTicks = Math.Min(reserveTicks, building.foodStock / rations);
                }
                else if (building.kind == BuildingKind.MeatProcessor)
                    State.processorWorkersPresent += logistics.WorkersAt(building, ColonyJob.Processor);
            }
            State.garrisonReserveTicks = reserveTicks == int.MaxValue ? 0 : reserveTicks;

            if (State.farmCapacity == 0)
                State.farmStatus = "Ферму ещё предстоит построить.";
            else if (State.farmWorkers == 0)
                State.farmStatus = "Ферма простаивает. Не хватает свободных колонистов.";
            else if (State.farmWorkersPresent == 0)
                State.farmStatus = "Ферма ждёт прибытия рабочих.";
            else
                State.farmStatus = $"При текущей явке фермы дадут {potentialHarvest} ед. пищевых брикетов за такт.";
            if (disruptedHarvests > 0 && State.farmWorkersPresent > 0)
                State.farmStatus += " После налёта урожай снижен вдвое.";

            int citySupply = Math.Min(State.cityRations, State.population);
            if (State.cityRations < State.population)
                State.cityStatus = $"Городская норма ниже потребности. Дефицит пайков — {State.population - State.cityRations}.";
            else if (State.food + State.preparedMeat < citySupply)
                State.cityStatus = $"Городу не хватает еды на складе. Дефицит пайков — {citySupply - State.food - State.preparedMeat}.";
            else if (State.housingCapacity <= State.population)
                State.cityStatus = "Жильё занято. Новый модуль позволит населению расти.";
            else
                State.cityStatus = "В городе есть место для роста населения.";
            if (State.cityShortage > 0)
                State.cityStatus += $" Дефицит пайков за прошлый период — {State.cityShortage}.";

            int garrisonSupply = Math.Min(State.garrisonWorkersPresent, State.garrisonRationLimit);
            if (State.garrisonCapacity == 0)
                State.garrisonStatus = "Блокпост ещё предстоит построить.";
            else if (State.garrisonWorkers == 0)
                State.garrisonStatus = "На блокпосте нет бойцов. Назначению мешает нехватка жителей.";
            else if (State.battle.active)
                State.garrisonStatus = State.battle.defendersAlive > 0
                    ? "Снабжённые бойцы вышли к месту боя."
                    : "Нападающие продвигаются к цели. Боеспособных защитников в секторе нет.";
            else if (State.garrisonWorkersPresent == 0)
                State.garrisonStatus = State.sortieKind != 0 ? "Отряд находится на вылазке." : "Блокпост ждёт прибытия бойцов.";
            else if (State.garrisonRationLimit < State.garrisonWorkersPresent)
                State.garrisonStatus = $"Норма ниже потребности бойцов на месте. Дефицит брикетов — {State.garrisonWorkersPresent - State.garrisonRationLimit}.";
            else if (outpostRations < garrisonSupply)
                State.garrisonStatus = $"Гарнизон ждёт доставку. Дефицит брикетов на блокпостах — {garrisonSupply - outpostRations}.";
            else
                State.garrisonStatus = $"Запас брикетов — {State.garrisonStock}. Выдача идёт по тактам.";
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
