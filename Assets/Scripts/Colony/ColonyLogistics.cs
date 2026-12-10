using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyJob { Idle, Farm, Garrison, Courier, Builder, Processor, Industry, IndustryCourier }
    public enum ColonyCargo { Food, Raw, Materials, Metal }

    [Serializable]
    public sealed class ColonyPerson
    {
        public int id;
        public string firstName;
        public string lastName;
        public int age;
        public string workplace;
        public float x;
        public float z;
        public ColonyJob job;
        public int cargo;
        public ColonyCargo cargoKind;
        public bool detached;
        public bool resting;
    }

    [Serializable]
    public sealed class ColonyTrail
    {
        public int x;
        public int z;
    }

    [Serializable]
    public sealed class ColonyLogisticsState
    {
        public List<ColonyPerson> people = new List<ColonyPerson>();
        public List<ColonyTrail> trails = new List<ColonyTrail>();
        public string courierStatus = "Работа для носильщика появится после постройки фермы или блокпоста.";
        public string industryCourierStatus = "Промышленных грузов пока нет.";
    }

    public sealed class ColonyLogistics
    {
        public const int LandingX = 50;
        public const int LandingZ = 51;

        private const int MapSize = ColonySimulation.MapSize;
        private const int CellCount = MapSize * MapSize;
        private const int Landing = LandingX + LandingZ * MapSize;
        private const int BagCapacity = 14;
        private const int ExpandedBagCapacity = 20;
        private const int FactoryRawBuffer = 8;
        private const byte TrailThreshold = 3;
        private const float GroundSpeed = 2.7f;
        private const float TrailSpeed = 4.5f;
        private const float RestDuration = 3f;
        private const float RestReturnMargin = 1.5f;
        // Three lanes per tile leave a gap between 0.27-wide residents.
        private const int Lanes = 3;
        private const int Width = MapSize * Lanes;
        private const int Nodes = Width * Width;
        private readonly bool[] occupied = new bool[Nodes];
        private readonly int[] pathParent = new int[Nodes];
        private readonly int[] frontier = new int[Nodes];
        private static readonly int[] LandingNeighbors = { Landing - 1, Landing + 1, Landing - MapSize, Landing + MapSize };

        private enum Delivery
        {
            Idle, CollectHarvest, ReturnToWarehouse, CollectRations, SupplyOutpost,
            CollectRaw, CollectStoredRaw, SupplyIndustry, CollectProduct, RecoverIndustryCargo,
            CollectConstruction, SupplyConstruction
        }
        private enum Deployment { None, Sortie, Battle }

        private sealed class CargoPile
        {
            public int Cell;
            public ColonyCargo Kind;
            public int Amount;
            public ColonyBuilding ConstructionOrder;
        }

        private sealed class Walker
        {
            public ColonyPerson Person;
            public ColonyBuilding JobSite;
            public ColonyBuilding RestSite;
            public ColonyBuilding DeliverySite;
            public ColonyBuilding RawDestination;
            public CargoPile CargoToRecover;
            public ColonyBuilding ConstructionCargoSite;
            public int PickupCell;
            public int LastRawDestination;
            public int LastProductSource;
            public bool PreferProducts;
            public int Cell;
            public Delivery Delivery;
            public float Delay;
            public float DeliveryRetry;
            public float RestTime;
            public int Goal = -1;
            public ColonyBuilding GoalSite;
            public int RouteRevision = -1;
            public bool HasRoute;
            public bool AtAssignment;
            public bool Rationed;
            public bool ReturningFromRest;
            public int LastGuardRestTick = -1;
            public Deployment Deployment;
            public int Node;
            public float DistanceCredit;
            public readonly Stack<int> Steps = new Stack<int>();
            public readonly List<int> Route = new List<int>();
        }

        private readonly ColonyState state;
        private readonly int startingPopulation;
        private readonly IReadOnlyList<string> firstNames;
        private readonly IReadOnlyList<string> lastNames;
        private readonly Random identityRandom = new Random();
        // Residents spent on housing keep their identity when food allows their return.
        private readonly Queue<ColonyPerson> returningResidents = new Queue<ColonyPerson>();
        private readonly List<Walker> walkers = new List<Walker>();
        private readonly List<CargoPile> industrySalvage = new List<CargoPile>();
        private readonly bool[] blocked = new bool[CellCount];
        private readonly bool[] raidBlocked = new bool[CellCount];
        private readonly byte[] visits = new byte[CellCount];
        private readonly int[] previous = new int[CellCount];
        private readonly int[] searchQueue = new int[CellCount];
        private int buildingCount = -1;
        private int routeRevision;
        private int nextPersonId;
        private int recoveredCargo;
        private int completedRestVisits;
        private bool suppliedConstruction;

        public ColonyLogistics(ColonyState state) : this(state, null, null)
        {
        }

        internal ColonyLogistics(ColonyState state, IReadOnlyList<string> firstNames, IReadOnlyList<string> lastNames)
        {
            this.state = state;
            this.firstNames = firstNames;
            this.lastNames = lastNames;
            startingPopulation = state.population;
        }

        public void Reassign()
        {
            RefreshObstacles();
            var slots = new List<(ColonyJob job, ColonyBuilding site)>(state.population);
            if (state.courierWorkers > 0 && state.population > 0)
                slots.Add((ColonyJob.Courier, null));
            if (state.industryCourierWorkers > 0)
                slots.Add((ColonyJob.IndustryCourier, null));

            var homes = new List<ColonyBuilding>();
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete)
                {
                    for (int count = 0; count < building.builders && slots.Count < state.population; count++)
                        slots.Add((ColonyJob.Builder, building));
                    continue;
                }

                if (building.kind == BuildingKind.Housing)
                    homes.Add(building);

                ColonyJob job;
                switch (building.kind)
                {
                    case BuildingKind.Farm: job = ColonyJob.Farm; break;
                    case BuildingKind.Outpost: job = ColonyJob.Garrison; break;
                    case BuildingKind.BrickPress: job = ColonyJob.Processor; break;
                    case BuildingKind.Quarry:
                    case BuildingKind.Workshop:
                    case BuildingKind.Foundry:
                    case BuildingKind.WindGenerator: job = ColonyJob.Industry; break;
                    default: continue;
                }
                int deployed = job == ColonyJob.Garrison ? DeployedAt(building) : 0;
                for (int count = deployed; count < building.assignedWorkers; count++)
                    slots.Add((job, building));
            }

            for (int index = 0; index < state.freeColonists; index++)
                slots.Add((ColonyJob.Idle, homes.Count == 0 ? null : homes[index % homes.Count]));

            // Reserve existing assignments before filling vacancies, so growth and new buildings
            // do not send established workers or a carrier with cargo back to the ship.
            var available = new List<Walker>(walkers);
            List<Walker> deployedWalkers = available.FindAll(walker => walker.Deployment != Deployment.None);
            available.RemoveAll(walker => walker.Deployment != Deployment.None);
            var assigned = new Walker[slots.Count];
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                int match = job == ColonyJob.Garrison
                    ? available.FindIndex(walker => walker.Person.job == job && walker.JobSite == site && walker.AtAssignment)
                    : -1;
                if (match < 0)
                    match = available.FindIndex(walker => walker.Person.job == job && walker.JobSite == site);
                if (match < 0)
                    continue;

                assigned[index] = available[match];
                available.RemoveAt(match);
            }

            walkers.Clear();
            state.logistics.people.Clear();
            foreach (Walker detached in deployedWalkers)
            {
                walkers.Add(detached);
                state.logistics.people.Add(detached.Person);
            }
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                Walker walker = assigned[index] ?? TakeWalker(available, homes);
                if (walker.Person.job != job || walker.JobSite != site)
                {
                    RecoverBag(walker);
                    walker.Person.job = job;
                    walker.JobSite = site;
                    walker.Person.workplace = Workplace(job, site);
                    walker.Goal = -1;
                    walker.AtAssignment = false;
                    walker.Rationed = false;
                    CancelRest(walker);
                    walker.ReturningFromRest = false;
                }

                walkers.Add(walker);
                state.logistics.people.Add(walker.Person);
            }

            foreach (Walker walker in available)
            {
                RecoverBag(walker);
                walker.Person.job = ColonyJob.Idle;
                walker.Person.workplace = null;
                walker.Person.resting = false;
                returningResidents.Enqueue(walker.Person);
            }
            RebuildOccupancy();
            foreach (Walker walker in walkers)
            {
                if (IsGuardOnBreak(walker) && WorkersAt(walker.JobSite, ColonyJob.Garrison) < DutyMinimum(walker.JobSite))
                    EndRest(walker);
            }

            if (state.courierWorkers == 0)
                state.logistics.courierStatus = "Для доставки нужна ферма или блокпост и свободный колонист.";
            if (state.industryCourierWorkers == 0)
                state.logistics.industryCourierStatus = HasIndustryCargo || state.buildings.Exists(building =>
                    (building.IsComplete && HandlesIndustryCargo(building.kind)) ||
                    (!building.IsComplete && !building.HasConstructionSupplies))
                    ? "Нужен носильщик для стройки или производства." : "Грузов для стройки и производства пока нет.";
        }

        private Walker TakeWalker(List<Walker> available, List<ColonyBuilding> homes)
        {
            if (available.Count > 0)
            {
                Walker existing = available[0];
                available.RemoveAt(0);
                return existing;
            }

            if (returningResidents.Count > 0)
            {
                ColonyPerson resident = returningResidents.Dequeue();
                resident.x = LandingX;
                resident.z = LandingZ;
                return new Walker { Person = resident, Cell = Landing };
            }

            int id = ++nextPersonId;
            int spawn = id > startingPopulation && homes.Count > 0
                ? FindHousingEntrance(homes[(id - 1) % homes.Count]) : Landing;
            if (id <= startingPopulation)
            {
                // Spread the initial group across nearby cells, leaving the depot accessible.
                int side = (int)Math.Ceiling(Math.Sqrt(startingPopulation + 1));
                int center = side / 2;
                int index = id - 1;
                if (index >= center * side + center)
                    index++;
                spawn += index % side - center + (index / side - center) * MapSize;
            }
            return new Walker
            {
                Person = new ColonyPerson
                {
                    id = id,
                    firstName = PickName(firstNames, "Колонист"),
                    lastName = PickName(lastNames, $"№{id}"),
                    age = identityRandom.Next(20, 56),
                    x = spawn % MapSize,
                    z = spawn / MapSize
                },
                Cell = spawn,
                Delay = Math.Min(0.65f, id * 0.08f)
            };
        }

        private string PickName(IReadOnlyList<string> names, string fallback) =>
            names != null && names.Count > 0 ? names[identityRandom.Next(names.Count)] : fallback;

        private static string Workplace(ColonyJob job, ColonyBuilding site)
        {
            if (job == ColonyJob.Courier)
                return "Продовольственный склад";
            if (job == ColonyJob.IndustryCourier)
                return "Строительные и промышленные перевозки";
            if (job == ColonyJob.Idle || site == null)
                return null;

            string building = ColonyDevelopment.GetBuilding(site.kind).Name;
            return job == ColonyJob.Builder ? $"Стройплощадка · {building}" : building;
        }

        private int FindHousingEntrance(ColonyBuilding housing)
        {
            var resident = new Walker { Cell = Landing };
            return PrepareRoute(resident, Index(housing), housing) ? resident.Route[resident.Route.Count - 1] : Landing;
        }

        public bool Advance(float seconds)
        {
            if (state.paused || state.ended || seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return false;

            string previousStatus = state.logistics.courierStatus;
            string previousIndustryStatus = state.logistics.industryCourierStatus;
            bool changed = false;
            if (recoveredCargo > 0)
            {
                state.food += recoveredCargo;
                recoveredCargo = 0;
                changed = true;
            }

            RebuildOccupancy();
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment != Deployment.None)
                    continue;
                if (walker.Delay > 0f)
                {
                    walker.Delay -= seconds;
                    continue;
                }

                if (walker.RestSite != null)
                    changed |= AdvanceRest(walker, seconds);
                else if (IsCourier(walker.Person.job))
                    changed |= AdvanceCourier(walker, seconds);
                else
                {
                    bool wasAtAssignment = walker.AtAssignment;
                    changed |= Move(walker, WorkDestination(walker), seconds, out walker.AtAssignment, walker.JobSite);
                    changed |= wasAtAssignment != walker.AtAssignment;
                    if (walker.AtAssignment)
                        walker.ReturningFromRest = false;
                }
            }

            return changed || previousStatus != state.logistics.courierStatus ||
                previousIndustryStatus != state.logistics.industryCourierStatus;
        }

        internal int RestingColonists => CountWalkers(walker => walker.Person.resting);
        internal int GarrisonOnBreak => CountWalkers(IsGuardOnBreak);
        internal int GarrisonReturning => CountWalkers(walker => walker.ReturningFromRest);

        internal void RecallGarrisonRest()
        {
            foreach (Walker walker in walkers)
            {
                if (IsGuardOnBreak(walker))
                    EndRest(walker);
            }
        }

        internal int TakeCompletedRestVisits()
        {
            int visitsCompleted = completedRestVisits;
            completedRestVisits = 0;
            return visitsCompleted;
        }

        internal void ScheduleRest()
        {
            if (state.restCapacity == 0 || walkers.Count == 0)
                return;

            var survey = new Walker();
            int start = state.tick % walkers.Count;
            foreach (ColonyBuilding room in state.buildings)
            {
                if (!room.IsComplete || room.kind != BuildingKind.Recreation)
                    continue;

                int seats = ColonySimulation.RestPlacesPerModule - CountWalkers(walker => walker.RestSite == room);
                while (!state.GarrisonOnAlert && seats > 0)
                {
                    Walker guard = FindGuardForRest(room, survey);
                    if (guard == null)
                        break;

                    BeginRest(guard, room);
                    guard.LastGuardRestTick = state.tick;
                    seats--;
                }

                for (int pass = 0; pass < 2 && seats > 0; pass++)
                {
                    for (int offset = 0; offset < walkers.Count && seats > 0; offset++)
                    {
                        Walker walker = walkers[(start + offset) % walkers.Count];
                        bool idle = walker.Person.job == ColonyJob.Idle;
                        bool betweenShifts = walker.AtAssignment &&
                            (walker.Person.job == ColonyJob.Farm || walker.Person.job == ColonyJob.Processor ||
                                walker.Person.job == ColonyJob.Industry);
                        if (walker.RestSite != null || (pass == 0 ? !idle : !betweenShifts) ||
                            !CanTakeBreak(walker, room, survey, idle))
                            continue;

                        BeginRest(walker, room);
                        seats--;
                    }
                }
            }
        }

        private Walker FindGuardForRest(ColonyBuilding room, Walker survey)
        {
            Walker next = null;
            foreach (Walker walker in walkers)
            {
                if (walker.Person.job != ColonyJob.Garrison || !walker.AtAssignment || walker.RestSite != null ||
                    (next != null && walker.LastGuardRestTick >= next.LastGuardRestTick))
                    continue;

                ColonyBuilding post = walker.JobSite;
                if (WorkersAt(post, ColonyJob.Garrison) > DutyMinimum(post) && CanTakeBreak(walker, room, survey, false))
                    next = walker;
            }
            return next;
        }

        private static bool IsGuardOnBreak(Walker walker) =>
            walker.Person.job == ColonyJob.Garrison && walker.RestSite != null;

        private static int DutyMinimum(ColonyBuilding post) => Math.Max(1, (post.assignedWorkers + 1) / 2);

        private static void BeginRest(Walker walker, ColonyBuilding room)
        {
            walker.RestSite = room;
            walker.RestTime = RestDuration;
            walker.AtAssignment = false;
        }

        private bool CanTakeBreak(Walker walker, ColonyBuilding room, Walker survey, bool idle)
        {
            survey.Cell = walker.Cell;
            survey.Goal = -1;
            if (!PrepareRoute(survey, Index(room), room))
                return false;
            if (idle)
                return true;

            int outward = survey.Route.Count - 1;
            survey.Cell = survey.Route[outward];
            survey.Goal = -1;
            ColonyBuilding work = walker.JobSite;
            if (!PrepareRoute(survey, Index(work), work))
                return false;

            // Only schedule a working colonist when there is time to walk back before the next work tick.
            int roundTrip = outward + survey.Route.Count - 1;
            float breakWindow = ColonySimulation.TickDuration - RestDuration - RestReturnMargin;
            return roundTrip / GroundSpeed <= breakWindow;
        }

        private bool AdvanceRest(Walker walker, float seconds)
        {
            ColonyBuilding room = walker.RestSite;
            int goal = Index(room);
            if (!PrepareRoute(walker, goal, room))
            {
                EndRest(walker);
                return true;
            }

            bool moved = Move(walker, goal, seconds, out bool arrived, room);
            if (!arrived)
            {
                if (!walker.Person.resting)
                    return moved;
                walker.Person.resting = false;
                walker.RestTime = RestDuration;
                return true;
            }
            if (!walker.Person.resting)
            {
                walker.Person.resting = true;
                return true;
            }

            walker.RestTime -= seconds;
            if (walker.RestTime > 0f)
                return moved;

            completedRestVisits++;
            EndRest(walker);
            return true;
        }

        private static void EndRest(Walker walker)
        {
            walker.ReturningFromRest = IsGuardOnBreak(walker);
            CancelRest(walker);
        }

        private static void CancelRest(Walker walker)
        {
            walker.RestSite = null;
            walker.Person.resting = false;
        }

        private int WorkDestination(Walker walker)
        {
            if (walker.JobSite != null)
                return Index(walker.JobSite);

            int neighbor = LandingNeighbors[(walker.Person.id - 1) % LandingNeighbors.Length];
            return IsBlocked(neighbor) ? Landing : neighbor;
        }

        internal int WorkersAt(ColonyBuilding site, ColonyJob job)
        {
            int present = 0;
            foreach (Walker walker in walkers)
            {
                if (walker.Person.job == job && walker.JobSite == site && walker.AtAssignment &&
                    walker.Deployment == Deployment.None)
                    present++;
            }

            return present;
        }

        internal int ReadyGarrison => CountWalkers(IsReadyGarrison);
        internal int DeployedGarrison => CountWalkers(walker => walker.Deployment != Deployment.None);
        internal int SortieCrew => CountWalkers(walker => walker.Deployment == Deployment.Sortie);
        internal int DeployedAt(ColonyBuilding post) =>
            CountWalkers(walker => walker.Deployment != Deployment.None && walker.JobSite == post);

        private int CountWalkers(Predicate<Walker> predicate)
        {
            int count = 0;
            foreach (Walker walker in walkers)
            {
                if (predicate(walker))
                    count++;
            }
            return count;
        }

        internal int FeedGarrison(ColonyBuilding post, int rations)
        {
            int used = 0;
            foreach (Walker walker in walkers)
            {
                if (walker.Person.job != ColonyJob.Garrison || walker.JobSite != post ||
                    walker.Deployment != Deployment.None)
                    continue;

                walker.Rationed = walker.AtAssignment && used < rations;
                if (walker.Rationed)
                    used++;
            }
            return used;
        }

        internal bool TrySendOnSortie(int count)
        {
            var crew = new List<Walker>(count);
            foreach (Walker walker in walkers)
            {
                if (!IsReadyGarrison(walker))
                    continue;

                ColonyBuilding post = walker.JobSite;
                bool shiftAway = walkers.Exists(guard => guard.JobSite == post &&
                    (IsGuardOnBreak(guard) || guard.ReturningFromRest));
                if (shiftAway)
                {
                    int leaving = 1;
                    foreach (Walker chosen in crew)
                    {
                        if (chosen.JobSite == post)
                            leaving++;
                    }
                    if (WorkersAt(post, ColonyJob.Garrison) - leaving < DutyMinimum(post))
                        continue;
                }

                crew.Add(walker);
                if (crew.Count == count)
                {
                    foreach (Walker chosen in crew)
                        Detach(chosen, Deployment.Sortie);
                    return true;
                }
            }
            return false;
        }

        internal void ReturnFromSortie()
        {
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment == Deployment.Sortie)
                    ReturnToPost(walker);
            }
        }

        internal List<ColonyPerson> SendToBattle()
        {
            var defenders = new List<ColonyPerson>();
            foreach (Walker walker in walkers)
            {
                if (!IsReadyGarrison(walker))
                    continue;

                defenders.Add(walker.Person);
                Detach(walker, Deployment.Battle);
            }
            return defenders;
        }

        internal void ReturnFromBattle(List<ColonyFighter> fighters)
        {
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment != Deployment.Battle)
                    continue;
                ColonyFighter fighter = fighters.Find(unit => !unit.attacker && unit.id == walker.Person.id);
                if (fighter != null && fighter.health > 0)
                {
                    walker.Person.x = fighter.x;
                    walker.Person.z = fighter.z;
                    walker.Cell = (int)Math.Round(fighter.x) + (int)Math.Round(fighter.z) * MapSize;
                }
                ReturnToPost(walker);
            }
        }

        internal bool RemovePerson(int id)
        {
            int index = walkers.FindIndex(walker => walker.Person.id == id);
            if (index < 0)
                return false;
            RemoveWalker(index);
            return true;
        }

        internal int RemoveHungryPerson()
        {
            int index = walkers.FindIndex(walker => walker.Person.job == ColonyJob.Idle);
            if (index < 0)
                index = walkers.FindIndex(walker => walker.Deployment == Deployment.None);
            return walkers.Count > 0 ? RemoveWalker(Math.Max(0, index)) : 0;
        }

        private int RemoveWalker(int index)
        {
            Walker walker = walkers[index];
            RecoverBag(walker);
            walkers.RemoveAt(index);
            state.logistics.people.Remove(walker.Person);
            return walker.Person.id;
        }

        private static bool IsReadyGarrison(Walker walker) =>
            walker.Person.job == ColonyJob.Garrison && walker.AtAssignment && walker.Rationed
            && walker.Deployment == Deployment.None;

        private static void Detach(Walker walker, Deployment deployment)
        {
            walker.Deployment = deployment;
            walker.Person.detached = true;
            walker.AtAssignment = false;
            walker.ReturningFromRest = false;
        }

        private static void ReturnToPost(Walker walker)
        {
            walker.Deployment = Deployment.None;
            walker.Person.detached = false;
            walker.Rationed = false;
            walker.Goal = -1;
            walker.Delay = 0f;
        }

        internal bool IsCombatCellOpen(int x, int z) =>
            x >= 0 && x < MapSize && z >= 0 && z < MapSize && !IsBlocked(x + z * MapSize);

        private static bool IsCourier(ColonyJob job) =>
            job == ColonyJob.Courier || job == ColonyJob.IndustryCourier;

        internal static bool IsFactory(BuildingKind kind) =>
            kind == BuildingKind.Workshop || kind == BuildingKind.Foundry;

        internal static bool HandlesIndustryCargo(BuildingKind kind) =>
            kind == BuildingKind.Quarry || IsFactory(kind);

        internal static ColonyCargo ProductKind(BuildingKind kind) =>
            kind == BuildingKind.Workshop ? ColonyCargo.Materials : ColonyCargo.Metal;

        internal static string CargoName(ColonyCargo kind)
        {
            switch (kind)
            {
                case ColonyCargo.Raw: return "Сырьё";
                case ColonyCargo.Materials: return "Стройматериалы";
                case ColonyCargo.Metal: return "Металл";
                default: return "Брикеты";
            }
        }

        private void SetCourierStatus(Walker walker, string message)
        {
            if (walker.Person.job == ColonyJob.IndustryCourier)
                state.logistics.industryCourierStatus = message;
            else
                state.logistics.courierStatus = message;
        }

        private bool AdvanceCourier(Walker walker, float seconds)
        {
            walker.DeliveryRetry -= seconds;
            bool industrial = walker.Person.job == ColonyJob.IndustryCourier;
            if (walker.Delivery == Delivery.Idle && (walker.DeliveryRetry > 0f ||
                !(industrial ? ChooseIndustryDelivery(walker) : ChooseDelivery(walker))))
            {
                if (walker.DeliveryRetry <= 0f)
                {
                    walker.DeliveryRetry = 0.5f;
                    SetCourierStatus(walker, industrial
                        ? "Ожидает доступный груз для стройки или производства."
                        : "Носильщик ждёт доступного груза.");
                }

                return Move(walker, Landing, seconds, out _);
            }

            ColonyBuilding site = null;
            int goal = Landing;
            switch (walker.Delivery)
            {
                case Delivery.CollectHarvest:
                case Delivery.SupplyOutpost:
                case Delivery.CollectRaw:
                case Delivery.CollectProduct:
                case Delivery.SupplyIndustry:
                case Delivery.SupplyConstruction:
                    site = walker.DeliverySite;
                    goal = Index(site);
                    break;
                case Delivery.RecoverIndustryCargo:
                    goal = walker.PickupCell;
                    break;
            }
            if (!PrepareRoute(walker, goal, site))
            {
                // Keep loaded cargo if a raid or new building blocks a route.
                ResetDelivery(walker);
                walker.Delay = 0.5f;
                SetCourierStatus(walker, state.raidArea.IsClosed
                    ? "Носильщик не нашёл обход перекрытого участка."
                    : "Носильщик не нашёл проход к цели.");
                return false;
            }

            bool changed = Move(walker, goal, seconds, out bool arrived, site);
            return arrived ? FinishLeg(walker) || changed : changed;
        }

        private static void ResetDelivery(Walker walker)
        {
            walker.DeliverySite = null;
            walker.RawDestination = null;
            walker.CargoToRecover = null;
            walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
            walker.DeliveryRetry = 0f;
        }

        private bool ChooseIndustryDelivery(Walker walker)
        {
            if (walker.Person.cargo > 0)
            {
                walker.Delivery = Delivery.ReturnToWarehouse;
                SetCourierStatus(walker, $"На склад · {CargoName(walker.Person.cargoKind)}.");
                return true;
            }

            if (TryPlanSalvage(walker) || TryPlanConstruction(walker))
                return true;
            if (walker.PreferProducts && TryPlanProducts(walker))
                return true;
            return TryPlanRaw(walker) || TryPlanProducts(walker);
        }

        private bool TryPlanConstruction(Walker walker)
        {
            var survey = new Walker { Cell = Landing };
            foreach (ColonyBuilding site in state.buildings)
            {
                if (!site.IsBlueprint || (site.reservedMaterials == 0 && site.reservedMetal == 0) ||
                    !PrepareRoute(survey, Index(site), site) || !PrepareRoute(walker, Landing))
                    continue;

                walker.DeliverySite = site;
                walker.Delivery = Delivery.CollectConstruction;
                SetCourierStatus(walker, $"На склад за грузом для стройки · {ColonyDevelopment.GetBuilding(site.kind).Name}.");
                return true;
            }
            return false;
        }

        private int RawResearchReserve =>
            state.HasResearch(ResearchKind.Metallurgy) || state.activeResearch == (int)ResearchKind.Metallurgy
                ? 0 : ColonyDevelopment.GetResearch(ResearchKind.Metallurgy).RawMaterials;

        private int MissingSamples => Math.Max(0, RawResearchReserve - state.rawMaterials);

        private bool TryPlanRaw(Walker walker)
        {
            foreach (ColonyBuilding quarry in state.buildings)
            {
                if (!quarry.IsComplete || quarry.kind != BuildingKind.Quarry || quarry.rawStock == 0 ||
                    !PrepareRoute(walker, Index(quarry), quarry))
                    continue;

                var survey = new Walker { Cell = walker.Route[walker.Route.Count - 1] };
                // Research pays for samples at the depot; factory deliveries bypass it.
                bool needsSamples = MissingSamples > 0 && PrepareRoute(survey, Landing);
                ColonyBuilding factory = needsSamples ? null : ChooseRawDestination(survey, walker.LastRawDestination);
                if (!needsSamples && factory == null)
                    continue;

                walker.DeliverySite = quarry;
                walker.RawDestination = factory;
                walker.Delivery = Delivery.CollectRaw;
                SetCourierStatus(walker, needsSamples ? "На добычу за пробами для склада." : "На добычу за сырьём.");
                return true;
            }

            if (state.rawMaterials <= RawResearchReserve || !PrepareRoute(walker, Landing))
                return false;

            ColonyBuilding destination = ChooseRawDestination(new Walker { Cell = Landing }, walker.LastRawDestination);
            if (destination == null)
                return false;
            walker.DeliverySite = destination;
            walker.Delivery = Delivery.CollectStoredRaw;
            SetCourierStatus(walker, "На склад за резервным сырьём.");
            return true;
        }

        private ColonyBuilding ChooseRawDestination(Walker survey, int lastId)
        {
            ColonyBuilding best = null;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || !IsFactory(building.kind) ||
                    building.rawStock >= FactoryRawBuffer || building.assignedWorkers == 0)
                    continue;
                if (best != null && (building.rawStock > best.rawStock ||
                    (building.rawStock == best.rawStock && !EarlierInRotation(building, best, lastId))))
                    continue;
                if (PrepareRoute(survey, Index(building), building))
                    best = building;
            }
            return best;
        }

        private bool TryPlanProducts(Walker walker)
        {
            ColonyBuilding source = null;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || !IsFactory(building.kind) || building.productStock == 0 ||
                    !EarlierInRotation(building, source, walker.LastProductSource) ||
                    !PrepareRoute(walker, Index(building), building))
                    continue;

                if (PrepareRoute(new Walker { Cell = walker.Route[walker.Route.Count - 1] }, Landing))
                    source = building;
            }
            if (source == null)
                return false;
            walker.DeliverySite = source;
            walker.Delivery = Delivery.CollectProduct;
            SetCourierStatus(walker, $"За продукцией · {CargoName(ProductKind(source.kind))}.");
            return true;
        }

        private static bool EarlierInRotation(ColonyBuilding candidate, ColonyBuilding current, int lastId)
        {
            if (current == null)
                return true;

            bool candidateWrapped = candidate.id <= lastId;
            bool currentWrapped = current.id <= lastId;
            return candidateWrapped == currentWrapped ? candidate.id < current.id : !candidateWrapped;
        }

        private bool TryPlanSalvage(Walker walker)
        {
            foreach (CargoPile pile in industrySalvage)
            {
                int cell = pile.Cell;
                if (raidBlocked[cell])
                    continue;
                if (blocked[cell])
                {
                    // A building placed over a pile leaves it accessible from its edge.
                    if (!PrepareSalvageEntrance(walker, pile.Cell, out cell))
                        continue;
                }
                else if (!PrepareRoute(walker, cell))
                    continue;

                if (!PrepareRoute(new Walker { Cell = cell }, Landing))
                    continue;
                walker.CargoToRecover = pile;
                walker.PickupCell = cell;
                walker.Delivery = Delivery.RecoverIndustryCargo;
                SetCourierStatus(walker, "За грузом, оставленным на земле.");
                return true;
            }
            return false;
        }

        private bool PrepareSalvageEntrance(Walker walker, int center, out int cell)
        {
            int x = center % MapSize;
            int z = center / MapSize;
            if (x > 0 && PrepareRoute(walker, cell = center - 1))
                return true;
            if (x < MapSize - 1 && PrepareRoute(walker, cell = center + 1))
                return true;
            if (z > 0 && PrepareRoute(walker, cell = center - MapSize))
                return true;
            if (z < MapSize - 1 && PrepareRoute(walker, cell = center + MapSize))
                return true;
            cell = -1;
            return false;
        }

        private bool ChooseDelivery(Walker walker)
        {
            if (walker.Person.cargo > 0)
            {
                walker.Delivery = Delivery.ReturnToWarehouse;
                state.logistics.courierStatus = "Носильщик возвращает брикеты на склад.";
                return true;
            }

            int remainingRations = state.garrisonRationLimit;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || building.kind != BuildingKind.Outpost)
                    continue;

                int portion = Math.Min(remainingRations, building.assignedWorkers);
                remainingRations -= portion;
                if (state.food <= 0 || building.foodStock >= portion ||
                    !PrepareRoute(walker, Index(building), building))
                    continue;

                walker.DeliverySite = building;
                walker.Delivery = Delivery.CollectRations;
                state.logistics.courierStatus = "Носильщик идёт на склад за брикетами.";
                return true;
            }

            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || building.kind != BuildingKind.Farm || building.foodStock <= 0 ||
                    !PrepareRoute(walker, Index(building), building))
                    continue;

                walker.DeliverySite = building;
                walker.Delivery = Delivery.CollectHarvest;
                state.logistics.courierStatus = "Носильщик идёт на ферму за брикетами.";
                return true;
            }

            return false;
        }

        private bool FinishLeg(Walker walker)
        {
            int amount;
            int capacity = state.HasResearch(ResearchKind.FieldPacks) ? ExpandedBagCapacity : BagCapacity;
            switch (walker.Delivery)
            {
                case Delivery.CollectHarvest:
                    amount = Math.Min(capacity, walker.DeliverySite.foodStock);
                    walker.DeliverySite.foodStock -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = amount > 0 ? "Носильщик несёт брикеты на склад." : "Носильщик ждёт урожая.";
                    return amount > 0;
                case Delivery.ReturnToWarehouse:
                    return StoreBag(walker);
                case Delivery.CollectRations:
                    amount = Math.Min(capacity, Math.Min(state.food, MissingRations(walker.DeliverySite)));
                    state.food -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.SupplyOutpost : Delivery.Idle;
                    if (amount > 0)
                        state.logistics.courierStatus = "Носильщик несёт пищевые брикеты на блокпост.";
                    return amount > 0;
                case Delivery.SupplyOutpost:
                    amount = Math.Min(walker.Person.cargo, MissingRations(walker.DeliverySite));
                    walker.Person.cargo -= amount;
                    walker.DeliverySite.foodStock += amount;
                    walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = walker.Person.cargo > 0
                        ? "Носильщик возвращает лишние брикеты на склад." : "Брикеты доставлены на блокпост.";
                    return amount > 0;
                case Delivery.CollectRaw:
                    int wanted = walker.RawDestination == null ? MissingSamples : FactoryRawBuffer - walker.RawDestination.rawStock;
                    amount = Math.Min(capacity, Math.Min(walker.DeliverySite.rawStock, Math.Max(0, wanted)));
                    walker.DeliverySite.rawStock -= amount;
                    return CarryRaw(walker, amount, walker.RawDestination);
                case Delivery.CollectStoredRaw:
                    amount = Math.Min(capacity, Math.Min(state.rawMaterials - RawResearchReserve,
                        FactoryRawBuffer - walker.DeliverySite.rawStock));
                    amount = Math.Max(0, amount);
                    state.rawMaterials -= amount;
                    return CarryRaw(walker, amount, walker.DeliverySite);
                case Delivery.SupplyIndustry:
                    amount = walker.Person.cargo;
                    walker.DeliverySite.rawStock += amount;
                    walker.LastRawDestination = walker.DeliverySite.id;
                    walker.Person.cargo = 0;
                    walker.PreferProducts = true;
                    SetCourierStatus(walker, $"Сырьё доставлено · {ColonyDevelopment.GetBuilding(walker.DeliverySite.kind).Name}.");
                    ResetDelivery(walker);
                    return true;
                case Delivery.CollectProduct:
                    amount = Math.Min(capacity, walker.DeliverySite.productStock);
                    walker.DeliverySite.productStock -= amount;
                    walker.LastProductSource = walker.DeliverySite.id;
                    return LoadForWarehouse(walker, ProductKind(walker.DeliverySite.kind), amount);
                case Delivery.CollectConstruction:
                    return LoadConstructionCargo(walker, capacity);
                case Delivery.SupplyConstruction:
                    return UnloadConstructionCargo(walker);
                case Delivery.RecoverIndustryCargo:
                    CargoPile pile = walker.CargoToRecover;
                    walker.ConstructionCargoSite = pile.ConstructionOrder;
                    amount = Math.Min(capacity, pile.Amount);
                    pile.Amount -= amount;
                    if (pile.Amount == 0)
                        industrySalvage.Remove(pile);
                    return LoadForWarehouse(walker, pile.Kind, amount);
                default:
                    return false;
            }
        }

        private bool LoadConstructionCargo(Walker walker, int capacity)
        {
            ColonyBuilding site = walker.DeliverySite;
            bool materials = site.reservedMaterials > 0;
            int amount = Math.Min(capacity, materials ? site.reservedMaterials : site.reservedMetal);
            if (amount == 0)
            {
                ResetDelivery(walker);
                return false;
            }

            if (materials)
                site.reservedMaterials -= amount;
            else
                site.reservedMetal -= amount;

            walker.Person.cargoKind = materials ? ColonyCargo.Materials : ColonyCargo.Metal;
            walker.Person.cargo = amount;
            walker.ConstructionCargoSite = site;
            walker.Delivery = Delivery.SupplyConstruction;
            SetCourierStatus(walker, $"На стройку · {CargoName(walker.Person.cargoKind)} ({amount} ед.).");
            return true;
        }

        private bool UnloadConstructionCargo(Walker walker)
        {
            ColonyBuilding site = walker.DeliverySite;
            if (walker.Person.cargoKind == ColonyCargo.Materials)
                site.deliveredMaterials += walker.Person.cargo;
            else
                site.deliveredMetal += walker.Person.cargo;

            ClearBag(walker);
            suppliedConstruction |= site.HasConstructionSupplies;
            SetCourierStatus(walker, $"Груз доставлен · {ColonyDevelopment.GetBuilding(site.kind).Name}.");
            return true;
        }

        internal bool TakeSuppliedConstruction()
        {
            bool supplied = suppliedConstruction;
            suppliedConstruction = false;
            return supplied;
        }

        private bool CarryRaw(Walker walker, int amount, ColonyBuilding destination)
        {
            if (destination == null || amount == 0)
                return LoadForWarehouse(walker, ColonyCargo.Raw, amount);

            walker.Person.cargoKind = ColonyCargo.Raw;
            walker.Person.cargo = amount;
            walker.DeliverySite = destination;
            walker.RawDestination = null;
            walker.Delivery = Delivery.SupplyIndustry;
            SetCourierStatus(walker, $"Везёт сырьё · {ColonyDevelopment.GetBuilding(destination.kind).Name}.");
            return true;
        }

        private bool LoadForWarehouse(Walker walker, ColonyCargo kind, int amount)
        {
            walker.Person.cargoKind = kind;
            walker.Person.cargo = amount;
            ResetDelivery(walker);
            if (amount > 0)
                SetCourierStatus(walker, $"На склад · {CargoName(kind)}.");
            return amount > 0;
        }

        private bool StoreBag(Walker walker)
        {
            int amount = walker.Person.cargo;
            ColonyCargo kind = walker.Person.cargoKind;
            ColonyBuilding order = walker.ConstructionCargoSite;
            if (order != null)
            {
                if (kind == ColonyCargo.Materials)
                    order.reservedMaterials += amount;
                else
                    order.reservedMetal += amount;

                ClearBag(walker);
                SetCourierStatus(walker, $"Груз возвращён в резерв стройки · {CargoName(kind)} ({amount} ед.).");
                return amount > 0;
            }

            switch (kind)
            {
                case ColonyCargo.Raw:
                    state.rawMaterials += amount;
                    break;
                case ColonyCargo.Materials:
                    state.materials += amount;
                    state.today.materialsIn += amount;
                    walker.PreferProducts = false;
                    break;
                case ColonyCargo.Metal:
                    state.metal += amount;
                    state.today.metalIn += amount;
                    walker.PreferProducts = false;
                    break;
                default:
                    state.food += amount;
                    break;
            }

            ClearBag(walker);
            SetCourierStatus(walker, $"На складе принято · {CargoName(kind)} ({amount} ед.).");
            return amount > 0;
        }

        private static void ClearBag(Walker walker)
        {
            walker.Person.cargo = 0;
            walker.Person.cargoKind = ColonyCargo.Food;
            walker.ConstructionCargoSite = null;
            ResetDelivery(walker);
        }

        internal bool HasIndustryCargo => industrySalvage.Count > 0 ||
            walkers.Exists(walker => walker.Person.cargo > 0 && walker.Person.cargoKind != ColonyCargo.Food);

        internal int RawBeingCarried
        {
            get
            {
                int total = 0;
                foreach (Walker walker in walkers)
                    if (walker.Person.cargoKind == ColonyCargo.Raw)
                        total += walker.Person.cargo;
                return total;
            }
        }

        internal int RawAwaitingPickup
        {
            get
            {
                int total = 0;
                foreach (CargoPile pile in industrySalvage)
                    if (pile.Kind == ColonyCargo.Raw)
                        total += pile.Amount;
                return total;
            }
        }

        internal int FoodInTransit
        {
            get
            {
                int total = recoveredCargo;
                foreach (Walker walker in walkers)
                    if (walker.Person.cargoKind == ColonyCargo.Food)
                        total += walker.Person.cargo;
                return total;
            }
        }

        // All edible stocks count at day end, including a delivery still on the road.
        internal int ConsumeFood(int demand)
        {
            Take(ref state.food, ref demand);
            foreach (ColonyBuilding building in state.buildings)
                if (building.kind == BuildingKind.Farm)
                    Take(ref building.foodStock, ref demand);
            Take(ref recoveredCargo, ref demand);
            foreach (Walker walker in walkers)
                if (walker.Person.cargoKind == ColonyCargo.Food)
                    Take(ref walker.Person.cargo, ref demand);
            foreach (ColonyBuilding building in state.buildings)
                if (building.kind == BuildingKind.Outpost)
                    Take(ref building.foodStock, ref demand);
            return demand;
        }

        private static void Take(ref int stock, ref int demand)
        {
            int amount = Math.Min(stock, demand);
            stock -= amount;
            demand -= amount;
        }

        private int MissingRations(ColonyBuilding destination)
        {
            int remainingRations = state.garrisonRationLimit;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || building.kind != BuildingKind.Outpost)
                    continue;

                int portion = Math.Min(remainingRations, building.assignedWorkers);
                if (building == destination)
                    return Math.Max(0, portion * 2 - building.foodStock);
                remainingRations -= portion;
            }

            return 0;
        }

        private void RecoverBag(Walker walker)
        {
            if (walker.Person.cargoKind == ColonyCargo.Food)
                recoveredCargo += walker.Person.cargo;
            else
                DropIndustryCargo(walker.Cell, walker.Person.cargoKind, walker.Person.cargo, walker.ConstructionCargoSite);
            ClearBag(walker);
        }

        private void DropIndustryCargo(int cell, ColonyCargo kind, int amount, ColonyBuilding constructionOrder = null)
        {
            if (amount == 0)
                return;
            CargoPile pile = industrySalvage.Find(item =>
                item.Cell == cell && item.Kind == kind && item.ConstructionOrder == constructionOrder);
            if (pile != null)
                pile.Amount += amount;
            else
                industrySalvage.Add(new CargoPile
                {
                    Cell = cell, Kind = kind, Amount = amount, ConstructionOrder = constructionOrder
                });
        }

        internal void ReleaseSite(ColonyBuilding site)
        {
            DropIndustryCargo(Index(site), ColonyCargo.Raw, site.rawStock);
            if (IsFactory(site.kind))
                DropIndustryCargo(Index(site), ProductKind(site.kind), site.productStock);
            if (site.IsBlueprint)
            {
                DropIndustryCargo(Index(site), ColonyCargo.Materials, site.deliveredMaterials);
                DropIndustryCargo(Index(site), ColonyCargo.Metal, site.deliveredMetal);
            }
            foreach (CargoPile pile in industrySalvage)
                if (pile.ConstructionOrder == site)
                    pile.ConstructionOrder = null;
            foreach (Walker walker in walkers)
            {
                if (walker.RestSite == site)
                    EndRest(walker);
                bool hasConstructionCargo = walker.ConstructionCargoSite == site;
                if (hasConstructionCargo)
                    walker.ConstructionCargoSite = null;
                if (hasConstructionCargo || walker.DeliverySite == site || walker.RawDestination == site)
                    ResetDelivery(walker);
                if (walker.GoalSite == site)
                {
                    walker.GoalSite = null;
                    walker.Goal = -1;
                    walker.Steps.Clear();
                }
            }
        }

        internal void RefreshBuildingObstacles() => RefreshObstacles(true);

        private void RefreshObstacles(bool force = false)
        {
            if (!force && buildingCount == state.buildings.Count)
                return;

            buildingCount = state.buildings.Count;
            routeRevision++;
            Array.Clear(blocked, 0, blocked.Length);
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind == BuildingKind.Road && building.IsComplete)
                    continue;
                ColonyFootprint footprint = building.Footprint;
                for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
                {
                    for (int x = footprint.MinX; x <= footprint.MaxX; x++)
                        blocked[x + z * MapSize] = true;
                }
            }

            // A building replaces the track on its own tile.
            state.logistics.trails.RemoveAll(trail =>
            {
                int tile = trail.x + trail.z * MapSize;
                if (!blocked[tile])
                    return false;
                visits[tile] = 0;
                return true;
            });
        }

        internal bool TryMarkRaidArea(int preferredSector, out int sector)
        {
            sector = preferredSector;
            int center = -1;
            int bestScore = int.MinValue;
            var survey = new Walker { Cell = Landing };
            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || building.assignedWorkers == 0 ||
                    (building.kind != BuildingKind.Farm && building.kind != BuildingKind.Outpost) ||
                    !PrepareRoute(survey, Index(building), building) || survey.Route.Count < 2)
                    continue;

                int middle = survey.Route.Count / 2;
                for (int index = 1; index < survey.Route.Count; index++)
                {
                    int cell = survey.Route[index];
                    int targetSector = SectorOf(cell);
                    // Prefer well-used supply routes, especially the approach to a staffed outpost.
                    int score = visits[cell] * 8 + (building.kind == BuildingKind.Outpost ? 18 : 0)
                        + (targetSector == preferredSector ? 10 : 0) - Math.Abs(index - middle);
                    if (score <= bestScore)
                        continue;

                    center = cell;
                    sector = targetSector;
                    bestScore = score;
                }
            }

            if (center < 0)
                return false;

            int centerX = center % MapSize;
            int centerZ = center / MapSize;
            for (int z = Math.Max(0, centerZ - 1); z <= Math.Min(MapSize - 1, centerZ + 1); z++)
            {
                for (int x = Math.Max(0, centerX - 1); x <= Math.Min(MapSize - 1, centerX + 1); x++)
                {
                    int cell = x + z * MapSize;
                    if (cell != Landing && !blocked[cell])
                        state.raidArea.tiles.Add(new ColonyTrail { x = x, z = z });
                }
            }

            return state.raidArea.tiles.Count > 0;
        }

        internal void RefreshRaidObstacles()
        {
            Array.Clear(raidBlocked, 0, raidBlocked.Length);
            if (state.raidArea.IsClosed)
            {
                foreach (ColonyTrail tile in state.raidArea.tiles)
                    raidBlocked[tile.x + tile.z * MapSize] = true;

                foreach (Walker walker in walkers)
                {
                    if (!IsCourier(walker.Person.job))
                        continue;

                    foreach (int step in walker.Steps)
                    {
                        if (!raidBlocked[CellOf(step)])
                            continue;

                        SetCourierStatus(walker, "Носильщик ищет обход перекрытого участка.");
                        break;
                    }
                }
            }

            routeRevision++;
        }

        private static int SectorOf(int cell)
        {
            int x = cell % MapSize - LandingX;
            int z = cell / MapSize - LandingZ;
            if (z >= Math.Abs(x))
                return 0;
            return x >= 0 ? 1 : 2;
        }

        private static int CellOf(int node) => node % Width / Lanes + node / Width / Lanes * MapSize;

        private static void SetNode(Walker walker, int node)
        {
            walker.Node = node;
            walker.Cell = CellOf(node);
            walker.Person.x = (node % Width - 1) / (float)Lanes;
            walker.Person.z = (node / Width - 1) / (float)Lanes;
        }

        private void RebuildOccupancy()
        {
            Array.Clear(occupied, 0, occupied.Length);
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment != Deployment.None)
                    continue;
                int x = Math.Clamp((int)Math.Round(walker.Person.x * Lanes) + 1, 0, Width - 1);
                int z = Math.Clamp((int)Math.Round(walker.Person.z * Lanes) + 1, 0, Width - 1);
                int node = x + z * Width;
                if (occupied[node] || blocked[CellOf(node)])
                {
                    node = FindSpace(x, z);
                    walker.Goal = -1;
                }
                SetNode(walker, node);
                occupied[node] = true;
            }
        }

        private int FindSpace(int x, int z)
        {
            for (int r = 1; r < Width; r++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r)
                            continue;
                        if (x + dx < 0 || x + dx >= Width || z + dz < 0 || z + dz >= Width)
                            continue;
                        int node = x + dx + (z + dz) * Width;
                        if (!occupied[node] && !IsBlocked(CellOf(node)))
                            return node;
                    }
                }
            }
            throw new InvalidOperationException("На карте нет свободного места.");
        }

        private static bool AtGoal(Walker walker, int cell)
        {
            if (walker.Person.job == ColonyJob.Idle && walker.RestSite == null)
            {
                // Leave entrances and the depot free for workers and deliveries.
                int distance = Math.Abs(cell % MapSize - walker.Goal % MapSize)
                    + Math.Abs(cell / MapSize - walker.Goal / MapSize);
                return distance >= 2 && distance <= 4 && cell != Landing;
            }
            return walker.GoalSite == null ? cell == walker.Goal :
                walker.GoalSite.Footprint.HasEntranceAt(cell % MapSize, cell / MapSize);
        }

        private bool Move(Walker walker, int goal, float seconds, out bool arrived, ColonyBuilding site = null)
        {
            arrived = false;
            if (!PrepareRoute(walker, goal, site))
                return false;

            float rate = IsCourier(walker.Person.job) ? state.WorkPercent / 100f : 1f;
            float speed = visits[walker.Cell] >= TrailThreshold ? TrailSpeed : GroundSpeed;
            walker.DistanceCredit += seconds * speed * rate * Lanes;
            bool moved = false;
            while (true)
            {
                arrived = !IsBlocked(walker.Cell) && AtGoal(walker, walker.Cell);
                if (arrived)
                    break;
                if (walker.DistanceCredit < 1f)
                    break;
                if (walker.Steps.Count == 0 || occupied[walker.Steps.Peek()])
                {
                    if (!FindWalkablePath(walker))
                    {
                        walker.DistanceCredit = 0;
                        break;
                    }
                }
                int next = walker.Steps.Pop();
                // Reserve traversed nodes until the next update. No swaps through another person.
                occupied[next] = true;
                if (CellOf(next) != walker.Cell)
                    StepOn(CellOf(next));
                SetNode(walker, next);
                walker.DistanceCredit -= 1f;
                moved = true;
            }
            if (arrived)
                walker.DistanceCredit = 0;
            return moved;
        }

        private bool FindWalkablePath(Walker walker)
        {
            walker.Steps.Clear();
            Array.Fill(pathParent, -1);
            int start = walker.Node;
            pathParent[start] = start;
            frontier[0] = start;
            int count = 1;
            for (int head = 0; head < count; head++)
            {
                int node = frontier[head];
                int cell = CellOf(node);
                if (!IsBlocked(cell) && AtGoal(walker, cell))
                {
                    while (node != start)
                    {
                        walker.Steps.Push(node);
                        node = pathParent[node];
                    }
                    return true;
                }

                if (node % Width > 0) QueueNode(node - 1, node, ref count);
                if (node % Width < Width - 1) QueueNode(node + 1, node, ref count);
                if (node >= Width) QueueNode(node - Width, node, ref count);
                if (node < Nodes - Width) QueueNode(node + Width, node, ref count);
            }
            return false;
        }

        private void QueueNode(int next, int from, ref int count)
        {
            if (occupied[next] || pathParent[next] >= 0)
                return;
            int cell = CellOf(next);
            if (blocked[cell] || (raidBlocked[cell] && !raidBlocked[CellOf(from)]))
                return;
            pathParent[next] = from;
            frontier[count++] = next;
        }

        private void StepOn(int cell)
        {
            if (cell == Landing || IsBlocked(cell) || visits[cell] >= TrailThreshold)
                return;

            visits[cell]++;
            if (visits[cell] == TrailThreshold)
                state.logistics.trails.Add(new ColonyTrail { x = cell % MapSize, z = cell / MapSize });
        }

        private bool PrepareRoute(Walker walker, int goal, ColonyBuilding site = null)
        {
            if (walker.Goal == goal && walker.GoalSite == site && walker.RouteRevision == routeRevision)
                return walker.HasRoute;

            walker.Goal = goal;
            walker.GoalSite = site;
            walker.RouteRevision = routeRevision;
            walker.Route.Clear();
            walker.Steps.Clear();
            walker.HasRoute = false;
            int start = walker.Cell;
            Array.Fill(previous, -1);
            int head = 0;
            int count = 1;
            searchQueue[0] = start;
            previous[start] = start;
            ColonyFootprint footprint = site != null ? site.Footprint : default;
            while (head < count)
            {
                int current = searchQueue[head++];
                if (!IsBlocked(current) && (site == null ? current == goal :
                    footprint.HasEntranceAt(current % MapSize, current / MapSize)))
                {
                    while (current != start)
                    {
                        walker.Route.Add(current);
                        current = previous[current];
                    }

                    // The coarse route is also used to estimate travel time and mark supply trails.
                    walker.Route.Add(start);
                    walker.Route.Reverse();
                    walker.HasRoute = true;
                    return true;
                }

                int x = current % MapSize;
                int z = current / MapSize;
                if (x > 0) Visit(current - 1, current, ref count);
                if (x < MapSize - 1) Visit(current + 1, current, ref count);
                if (z > 0) Visit(current - MapSize, current, ref count);
                if (z < MapSize - 1) Visit(current + MapSize, current, ref count);
            }

            return false;
        }

        private void Visit(int cell, int from, ref int count)
        {
            // Travellers inside a newly closed area can leave it, after which routes cannot re-enter it.
            if (blocked[cell] || (raidBlocked[cell] && !raidBlocked[from]) || previous[cell] >= 0)
                return;

            previous[cell] = from;
            searchQueue[count++] = cell;
        }

        private bool IsBlocked(int cell) => blocked[cell] || raidBlocked[cell];

        private static int Index(ColonyBuilding building) => building.x + building.z * MapSize;
    }
}
