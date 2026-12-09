using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyRole { Civilian, Military, Solo }
    public enum BuildingKind { Housing, Farm, Outpost, Road }

    public enum CommandKind
    {
        Place, FarmWorkers, GarrisonWorkers, CityRations,
        Guard, Fortify, Counterattack, Recon, TogglePause, GarrisonRations
    }

    [Serializable]
    public sealed class ColonyCommand
    {
        public CommandKind kind;
        public BuildingKind building;
        public int x;
        public int z;
        public int value;
    }

    [Serializable]
    public sealed class ColonyBuilding
    {
        public BuildingKind kind;
        public int x;
        public int z;
        public int foodStock;
        public int assignedWorkers;
    }

    [Serializable]
    public sealed class ColonyState
    {
        public int tick;
        public bool paused = true;
        public int population = 6;
        public int housingCapacity = 6;
        public int food = 24;
        public int freeColonists = 6;
        public int farmWorkers;
        public int garrisonWorkers;
        public int courierWorkers;
        public int farmCapacity;
        public int garrisonCapacity;
        public int cityRations = 8;
        public int garrisonRationLimit = 4;
        public int garrisonRations;
        public int foodProduced;
        public int farmStock;
        public int garrisonStock;
        public int cityFed;
        public int garrisonFed;
        public int cityShortage;
        public int garrisonShortage;
        public int protectedSector = 3;
        public int fortification;
        public int[] fortifications = new int[3];
        public int blueprints;
        public bool technologyUnlocked;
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
    }

    public sealed class ColonySimulation
    {
        public const int MapSize = 100;
        public const int MaxRations = 60;

        private const int MaxBuildings = 160;
        private const int FarmStorageCapacity = 32;
        private const int WorkersPerSite = 4;
        private const int HarvestPerFarmer = 4;
        private const int RaidInterval = 8;
        private const int RaidCount = 3;
        private const int Reserve = 3;
        private const int CounterattackSortie = 1;
        private const int BlueprintSortie = 2;
        private const int SupplySortie = 3;

        private static readonly string[] SectorNames = { "Север", "Восток", "Запад" };

        private readonly bool[,] occupied = new bool[MapSize, MapSize];
        private readonly ColonyLogistics logistics;
        private int fedTicks;
        private int hungryTicks;
        private int disruptedHarvests;
        private int nextRaidNumber;
        private int nextFortificationTick;

        public ColonyState State { get; } = new ColonyState();

        public ColonySimulation()
        {
            occupied[ColonyLogistics.LandingX, ColonyLogistics.LandingZ] = true;
            logistics = new ColonyLogistics(State);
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
            if (State.paused || State.ended || seconds <= 0 || !logistics.Advance(seconds))
                return false;

            UpdateStatus();
            return true;
        }

        public bool Advance()
        {
            if (State.paused || State.ended)
                return false;

            State.tick++;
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
                if (State.tick >= State.nextRaidTick)
                    ResolveRaid();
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
                    return role == ColonyRole.Military || role == ColonyRole.Solo;
                case CommandKind.TogglePause:
                    return role == ColonyRole.Civilian || role == ColonyRole.Military || role == ColonyRole.Solo;
                default:
                    return false;
            }
        }

        private bool Place(ColonyCommand command, out string error)
        {
            if (command.x < 0 || command.x >= MapSize || command.z < 0 || command.z >= MapSize)
                return Reject("Постройка за пределами карты.", out error);
            if (occupied[command.x, command.z])
                return Reject("Клетка уже занята.", out error);
            if (State.buildings.Count >= MaxBuildings)
                return Reject("Достигнут предел построек сценария.", out error);

            switch (command.building)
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
                case BuildingKind.Road:
                    break;
                default:
                    return Reject("Неизвестный тип постройки.", out error);
            }

            occupied[command.x, command.z] = true;
            State.buildings.Add(new ColonyBuilding { kind = command.building, x = command.x, z = command.z });
            ReassignWorkers();
            return Accept(out error);
        }

        private void ReassignWorkers()
        {
            bool needsCourier = State.farmCapacity > 0 || State.garrisonCapacity > 0;
            State.courierWorkers = State.population > 0 && needsCourier ? 1 : 0;
            int available = State.population - State.courierWorkers;

            int sortieCrew = State.sortieKind == 0 ? 0 : Math.Min(2, Math.Min(available, State.garrisonCapacity));
            available -= sortieCrew;
            int postCapacity = State.garrisonCapacity - sortieCrew;
            // Staff enough farmers for the colony and the first outpost before filling remaining jobs.
            int foodDemand = State.population + Math.Min(State.garrisonCapacity, WorkersPerSite);
            int preferredFarmCrew = Math.Max(3, (foodDemand + HarvestPerFarmer - 1) / HarvestPerFarmer);
            int reserveForPost = postCapacity > 0 && sortieCrew == 0 && available >= 2 ? 1 : 0;
            int farmCrew = Math.Min(State.farmCapacity, Math.Min(preferredFarmCrew, available - reserveForPost));
            available -= farmCrew;
            int postCrew = Math.Min(postCapacity, available);
            available -= postCrew;
            farmCrew += Math.Min(State.farmCapacity - farmCrew, available);

            State.farmWorkers = farmCrew;
            State.garrisonWorkers = postCrew + sortieCrew;
            State.freeColonists = State.population - State.courierWorkers - State.farmWorkers - State.garrisonWorkers;

            int farmersLeft = State.farmWorkers;
            int defendersLeft = State.garrisonWorkers;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind == BuildingKind.Farm)
                {
                    building.assignedWorkers = Math.Min(WorkersPerSite, farmersLeft);
                    farmersLeft -= building.assignedWorkers;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    building.assignedWorkers = Math.Min(WorkersPerSite, defendersLeft);
                    defendersLeft -= building.assignedWorkers;
                }
            }

            logistics.Reassign();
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
            if (State.garrisonWorkers < 1 || State.garrisonFed < 1 || State.sortieKind != 0)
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
            if (State.sortieKind != 0)
                return Reject("Отряд уже находится на вылазке.", out error);
            if (Math.Min(State.garrisonWorkers, State.garrisonFed) < 2)
                return Reject("Для вылазки нужны два бойца, получивших пайки.", out error);
            if (kind == BlueprintSortie && State.technologyUnlocked)
                return Reject("Технология укреплений уже изучена. Разведка может искать припасы.", out error);
            if (kind == CounterattackSortie && State.raidStrength <= 2)
                return Reject("Угроза ближайшего налёта уже минимальна.", out error);
            if (State.tick + 2 > RaidInterval * RaidCount)
                return Reject("Отряд не успеет вернуться до окончания сценария.", out error);

            State.sortieKind = kind;
            State.sortieEndsAt = State.tick + 2;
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
                    State.technologyUnlocked = true;
                    State.eventText = "Разведчики принесли чертёж. Технология укреплений усилила оборону блокпоста.";
                    break;
                case SupplySortie:
                    State.food = Math.Min(ColonyLogistics.WarehouseCapacity, State.food + 12);
                    State.eventText = "Разведчики нашли вражеский склад. Припасы доставлены к месту высадки.";
                    break;
            }

            State.sortieKind = 0;
            State.sortieEndsAt = 0;
        }

        private void HarvestAndFeed()
        {
            State.foodProduced = 0;
            State.cityFed = Math.Min(State.food, Math.Min(State.population, State.cityRations));
            State.food -= State.cityFed;
            State.garrisonFed = 0;
            int remainingRations = State.garrisonRationLimit;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind == BuildingKind.Farm)
                {
                    int harvest = GetNextHarvest(building);
                    building.foodStock += harvest;
                    State.foodProduced += harvest;
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    int rations = Math.Min(building.assignedWorkers, remainingRations);
                    remainingRations -= rations;
                    int fed = Math.Min(building.foodStock, rations);
                    building.foodStock -= fed;
                    State.garrisonFed += fed;
                }
            }

            State.garrisonRations = State.garrisonFed;
            State.cityShortage = State.population - State.cityFed;
            State.garrisonShortage = State.garrisonWorkers - State.garrisonFed;
            if (disruptedHarvests > 0)
                disruptedHarvests--;
        }

        private int GetNextHarvest(ColonyBuilding farm)
        {
            int yieldPerWorker = disruptedHarvests > 0 ? HarvestPerFarmer / 2 : HarvestPerFarmer;
            int freeStorage = Math.Max(0, FarmStorageCapacity - farm.foodStock);
            return Math.Min(freeStorage, farm.assignedWorkers * yieldPerWorker);
        }

        private void UpdatePopulation()
        {
            if (State.cityFed >= State.population)
            {
                hungryTicks = 0;
                if (++fedTicks >= 3 && State.population < State.housingCapacity)
                {
                    State.population++;
                    fedTicks = 0;
                    ReassignWorkers();
                    State.eventText = "Жильё и стабильное питание позволили колонии вырасти.";
                }

                return;
            }

            fedTicks = 0;
            if (++hungryTicks < 2)
                return;

            hungryTicks = 0;
            State.population--;
            ReassignWorkers();
            State.eventText = "Из-за двух периодов нехватки продовольствия колония потеряла одного жителя.";
            if (State.sortieKind != 0 && State.garrisonWorkers < 2)
            {
                State.sortieKind = 0;
                State.sortieEndsAt = 0;
                ReassignWorkers();
                State.eventText += " Вылазка отменена: в отряде осталось меньше двух бойцов.";
            }
        }

        private void ResolveRaid()
        {
            int defenders = Math.Min(State.garrisonWorkers, State.garrisonFed);
            if (State.sortieKind != 0)
                defenders = Math.Max(0, defenders - 2);

            int defense = defenders / 2;
            if (State.protectedSector == State.incomingSector)
                defense = defenders * 2;
            else if (State.protectedSector == Reserve)
                defense = defenders;
            if (defenders > 0)
            {
                defense += State.fortifications[State.incomingSector];
                if (State.technologyUnlocked)
                    defense++;
            }

            string sector = SectorNames[State.incomingSector];
            if (defense >= State.raidStrength)
            {
                State.raidsSurvived++;
                State.eventText = $"Налёт на сектор «{sector}» отражён. Оборона: {defense}, сила налёта: {State.raidStrength}.";
            }
            else
            {
                State.raidBreaches++;
                State.food = Math.Max(0, State.food - 4);
                disruptedHarvests = 2;
                State.eventText = $"Прорыв в секторе «{sector}». Часть запасов потеряна, урожай снижен на два периода.";
            }

            nextRaidNumber++;
            if (nextRaidNumber == RaidCount)
            {
                bool won = State.raidBreaches < 2 && State.garrisonFed > 0 && State.housingCapacity > 6;
                string result = won
                    ? "Экспедиция удержала плацдарм."
                    : "Плацдарм не удержан. Нужны жилой модуль, снабжённый пост и не более одного прорыва.";
                End(won, State.eventText + " " + result);
                return;
            }

            State.incomingSector = nextRaidNumber;
            State.nextRaidTick += RaidInterval;
            State.raidStrength = 4 + nextRaidNumber * 2;
        }

        private void End(bool won, string message)
        {
            State.won = won;
            State.ended = true;
            State.paused = true;
            State.eventText = message;
        }

        private void UpdateStatus()
        {
            State.farmStock = 0;
            State.garrisonStock = 0;
            int potentialHarvest = 0;
            int outpostRations = 0;
            int remainingRations = State.garrisonRationLimit;
            foreach (ColonyBuilding building in State.buildings)
            {
                if (building.kind == BuildingKind.Farm)
                {
                    State.farmStock += building.foodStock;
                    potentialHarvest += GetNextHarvest(building);
                }
                else if (building.kind == BuildingKind.Outpost)
                {
                    State.garrisonStock += building.foodStock;
                    int rations = Math.Min(building.assignedWorkers, remainingRations);
                    remainingRations -= rations;
                    outpostRations += Math.Min(building.foodStock, rations);
                }
            }

            if (State.farmCapacity == 0)
                State.farmStatus = "Ферму ещё предстоит построить.";
            else if (State.farmWorkers == 0)
                State.farmStatus = "Ферма простаивает. Не хватает свободных колонистов.";
            else
                State.farmStatus = $"На фермах ждёт вывоза {State.farmStock} ед. еды. Следующий урожай — {potentialHarvest} ед.";
            if (disruptedHarvests > 0 && State.farmWorkers > 0)
                State.farmStatus += " После налёта урожай снижен вдвое.";

            int citySupply = Math.Min(State.cityRations, State.population);
            if (State.cityRations < State.population)
                State.cityStatus = $"Городская норма ниже потребности. Дефицит пайков — {State.population - State.cityRations}.";
            else if (State.food < citySupply)
                State.cityStatus = $"Городу не хватает еды на складе у места высадки. Дефицит пайков — {citySupply - State.food}.";
            else if (State.housingCapacity <= State.population)
                State.cityStatus = "Жильё занято. Новый модуль позволит населению расти.";
            else
                State.cityStatus = "В городе есть место для роста населения.";
            if (State.cityShortage > 0)
                State.cityStatus += $" Дефицит пайков за прошлый период — {State.cityShortage}.";

            int garrisonSupply = State.garrisonRationLimit - remainingRations;
            if (State.garrisonCapacity == 0)
                State.garrisonStatus = "Блокпост ещё предстоит построить.";
            else if (State.garrisonWorkers == 0)
                State.garrisonStatus = "На блокпосте нет бойцов. Назначению мешает нехватка жителей.";
            else if (State.garrisonRationLimit < State.garrisonWorkers)
                State.garrisonStatus = $"Норма для гарнизона ниже потребности. Дефицит пайков — {State.garrisonWorkers - State.garrisonRationLimit}.";
            else if (outpostRations < garrisonSupply)
                State.garrisonStatus = $"Гарнизон ждёт доставку. Дефицит пайков на блокпостах — {garrisonSupply - outpostRations}.";
            else
                State.garrisonStatus = $"Запас пайков на блокпостах — {State.garrisonStock}. Назначено бойцов — {State.garrisonWorkers}.";
            if (State.garrisonShortage > 0)
                State.garrisonStatus += $" Дефицит пайков за прошлый период — {State.garrisonShortage}.";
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
