using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyJob { Idle, Farm, Garrison, Courier, Builder, Processor, Industry, IndustryCourier, Designer, WaterCourier, ClayMiner, KilnWorker, Doctor, Supplier }
    public enum ServiceStatus { Civilian, Reserve, Active }
    public enum ColonyEducation { Unspecified, General, Engineer, Architect }
    public enum ColonyCargo { Food, Raw, Bricks, Metal, Water, Materials, Clay, Enriched, Fiber, Parts, Circuits, Machines, Vehicles, Organics, Medicine }

    [Serializable]
    public sealed class ColonyPerson
    {
        public int id;
        public string firstName;
        public string lastName;
        public int age;
        public int partnerId, settledDays, settledHome, mourningUntil, daysOfLife;
        public bool sharesHome;
        public int squad, experience, wound;
        public bool commander;
        public int initiative; // -1 holds the assigned spot, 0 normal, +1 independent
        public int home, civicGroup, approval, riding;
        public bool bornHere, refusing;
        public bool Striking => refusing && !Serving && job != ColonyJob.Doctor && pitId == 0;
        public float morale = 90f, fatigue;
        public bool ready;
        public string Condition => wound == 3 ? "Без сознания" : wound == 2 ? "Тяжёлое ранение" :
            wound == 1 ? "Лёгкое ранение" : "Здоров";
        public int pitId;
        public int clayYield;
        public float miningSeconds;
        public bool CanMine => service == ServiceStatus.Civilian && !detached && pitId == 0;
        public float dustRecovery;
        public ColonyEducation education;
        public float drawingPractice;
        public const int TrainingTime = 180;
        public bool QualifiedDesigner => education == ColonyEducation.Engineer || education == ColonyEducation.Architect;
        public int DrawingSpeedPercent => QualifiedDesigner ? 100 : drawingPractice >= TrainingTime ? 90 :
            drawingPractice >= TrainingTime / 2 ? 70 : 50;
        internal void PracticeDrawing(float seconds)
        {
            if (!QualifiedDesigner && seconds > 0) drawingPractice = Math.Min(TrainingTime, drawingPractice + seconds);
        }
        public string EducationName => education == ColonyEducation.Engineer ? "Инженер" :
            education == ColonyEducation.Architect ? "Архитектор" : "Без профильного образования";
        public string workplace;
        public float x;
        public float z;
        public ColonyJob job;
        public ServiceStatus service;
        public bool militiaVolunteer;
        public ColonyJob civilianJob;
        public bool Serving => service == ServiceStatus.Active;
        public string Profession => (service == ServiceStatus.Civilian ? job : civilianJob) switch
        {
            ColonyJob.Doctor => "врач",
            ColonyJob.ClayMiner => "рабочий карьера",
            ColonyJob.KilnWorker => "рабочий завода",
            ColonyJob.Farm => "фермер",
            ColonyJob.Courier => "носильщик продовольствия",
            ColonyJob.Supplier => "снабженец",
            ColonyJob.Builder => "строитель",
            ColonyJob.Processor => "оператор пресса",
            ColonyJob.Industry => "рабочий",
            ColonyJob.IndustryCourier => "промышленный носильщик",
            ColonyJob.Designer => "проектировщик",
            ColonyJob.WaterCourier => "носильщик воды",
            _ => "безработный"
        };
        public int cargo;
        public ColonyCargo cargoKind;
        public bool detached;
        public int thresholdId;
        public int insideBuildingId;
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
        public int CountService(ServiceStatus status)
        {
            int count = 0;
            foreach (ColonyPerson person in people)
                if (person.service == status) count++;
            return count;
        }

        public List<ColonyTrail> trails = new List<ColonyTrail>();
        public string courierStatus = "Работа для носильщика появится после постройки фермы или воинской части.";
        public string industryCourierStatus = "Промышленных грузов пока нет.";
    }

    [Serializable]
    public sealed class ColonyWalkerSnapshot
    {
        public int personId;
        public int jobSiteId;
        public int restSiteId;
        public int deliverySiteId;
        public int rawDestinationId;
        public int constructionCargoSiteId;
        public int lastRawDestination;
        public int lastProductSource, lastSupply;
        public ColonyCargo supplyKind;
        public bool preferProducts;
        public int delivery;
        public float delay;
        public float deliveryRetry;
        public float restTime;
        public bool atAssignment;
        public bool rationed;
        public bool returningFromRest;
        public int lastGuardRestTick;
        public int deployment;
        public float distanceCredit;
    }

    [Serializable]
    public struct ColonyVisitEntry
    {
        public int x;
        public int z;
        public int count;
    }

    [Serializable]
    public struct ColonyCargoSnapshot
    {
        public long cell;
        public ColonyCargo kind;
        public int amount;
        public int constructionOrderId;
    }

    [Serializable]
    public sealed class ColonyLogisticsSnapshot
    {
        public int nextPersonId;
        public int recoveredCargo;
        public int completedRestVisits;
        public bool suppliedConstruction;
        public List<ColonyCargoSnapshot> salvage = new List<ColonyCargoSnapshot>();
        public List<ColonyPerson> returningResidents = new List<ColonyPerson>();
        public List<ColonyWalkerSnapshot> walkers = new List<ColonyWalkerSnapshot>();
        public List<ColonyVisitEntry> visits = new List<ColonyVisitEntry>();
    }

    public sealed partial class ColonyLogistics
    {
        public const int LandingX = 50;
        public const int LandingZ = 51;

        private const int DefaultMapSize = ColonySimulation.MapSize;
        private const int BagCapacity = 20;
        private const int ExpandedBagCapacity = 26;
        private const int FactoryRawBuffer = 8;
        private const byte TrailThreshold = 3;
        private const float GroundSpeed = 2.7f;
        private const float TrailSpeed = 4.5f;
        private const float RestDuration = 3f;
        private const float RestReturnMargin = 1.5f;
        // Three lanes per tile leave a gap between 0.27-wide residents.
        private const int Lanes = 3;
        private const int MaxCoarseExpansions = 24000;
        private const int MaxFineExpansions = 8000;

        private static readonly long Landing = Pack(LandingX, LandingZ);
        private static readonly long[] LandingNeighbors =
        {
            Pack(LandingX - 1, LandingZ),
            Pack(LandingX + 1, LandingZ),
            Pack(LandingX, LandingZ - 1),
            Pack(LandingX, LandingZ + 1)
        };

        private enum Delivery
        {
            Idle, CollectHarvest, ReturnToWarehouse, CollectRations, SupplyOutpost,
            CollectRaw, CollectStoredRaw, SupplyIndustry, CollectProduct, RecoverIndustryCargo,
            CollectConstruction, SupplyConstruction, CollectWater, SupplyWater, BinPickup, BinLoad, BinDrop
        }
        private enum Deployment { None, Sortie, Battle }

        private sealed class CargoPile
        {
            public long Cell;
            public ColonyCargo Kind;
            public int Amount;
            public ColonyBuilding ConstructionOrder;
        }

        private sealed class Walker
        {
            public ColonyPerson Person;
            public ColonyBuilding JobSite;
            public ColonyBuilding Threshold;
            public long ApproachNode;
            public ColonyBuilding RestSite;
            public ColonyBuilding DeliverySite;

            public ColonyBuilding RawDestination;
            public CargoPile CargoToRecover;
            public ColonyBuilding ConstructionCargoSite;
            public long PickupCell;
            public int LastRawDestination;
            public int LastProductSource, LastSupply;
            public ColonyCargo SupplyKind;
            public bool PreferProducts;

            public long Cell;

            public Delivery Delivery;
            public float Delay;
            public float DeliveryRetry;
            public float RestTime;
            public long Goal = InvalidKey;
            public ColonyBuilding GoalSite;
            public int RouteRevision = -1;
            public bool HasRoute;
            public bool EscapingDust;
            public bool WaitingForDust;
            public bool AtAssignment;
            public bool Rationed;
            public bool ReturningFromRest;
            public int LastGuardRestTick = -1;
            public Deployment Deployment;
            public long Node;
            public float DistanceCredit;
            public float Waited;
            public readonly Stack<long> Steps = new Stack<long>();
            public readonly List<long> Route = new List<long>();
        }

        private sealed class MinHeap
        {
            private readonly List<(long key, int priority)> items = new List<(long, int)>(1024);
            public int Count => items.Count;
            public void Clear() => items.Clear();

            public void Push(long key, int priority)
            {
                items.Add((key, priority));
                int i = items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (items[parent].priority <= items[i].priority)
                        break;
                    var tmp = items[parent];
                    items[parent] = items[i];
                    items[i] = tmp;
                    i = parent;
                }
            }

            public (long key, int priority) Pop()
            {
                var root = items[0];
                int last = items.Count - 1;
                items[0] = items[last];
                items.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int left = (i << 1) + 1;
                    if (left >= last) break;
                    int right = left + 1;
                    int smallest = right < last && items[right].priority < items[left].priority ? right : left;
                    if (items[i].priority <= items[smallest].priority) break;
                    var tmp = items[i];
                    items[i] = items[smallest];
                    items[smallest] = tmp;
                    i = smallest;
                }
                return root;
            }
        }

        private const long InvalidKey = long.MinValue;

        private readonly ColonyState state;
        private readonly IColonyTerrainQuery terrain;
        private readonly int startingPopulation;
        private readonly IReadOnlyList<string> firstNames;
        private readonly IReadOnlyList<string> lastNames;
        private readonly Random identityRandom = new Random();
        private readonly int firstEngineer;
        private readonly int firstArchitect;
        // Residents spent on housing keep their identity when food allows their return.
        private readonly Queue<ColonyPerson> returningResidents = new Queue<ColonyPerson>();
        private readonly List<Walker> walkers = new List<Walker>();

        private readonly List<CargoPile> industrySalvage = new List<CargoPile>();


        private readonly HashSet<long> blockedCells = new HashSet<long>();
        private readonly HashSet<long> entranceNodes = new HashSet<long>();
        private readonly HashSet<long> raidBlockedCells = new HashSet<long>();
        private readonly HashSet<long> bankCells = new HashSet<long>();
        private readonly HashSet<long> dustCells = new HashSet<long>();
        private readonly Dictionary<long, byte> visits = new Dictionary<long, byte>();
        private readonly HashSet<long> occupiedNodes = new HashSet<long>();

        // Reusable A* scratch buffers (zero allocations per search after warmup).
        private readonly MinHeap openHeap = new MinHeap();
        private readonly Dictionary<long, long> cameFrom = new Dictionary<long, long>(1024);
        private readonly Dictionary<long, int> gScore = new Dictionary<long, int>(1024);


        private int buildingCount = -1;
        private int routeRevision;
        private int nextPersonId;
        private int recoveredCargo;
        private int completedRestVisits;
        private bool suppliedConstruction;

        public ColonyLogistics(ColonyState state) : this(state, null, null, null)
        {
        }

        internal ColonyLogistics(ColonyState state, IReadOnlyList<string> firstNames, IReadOnlyList<string> lastNames,
            IColonyTerrainQuery terrain = null)
        {
            this.state = state;
            this.firstNames = firstNames;
            this.lastNames = lastNames;
            this.terrain = terrain;
            if (terrain != null)
                foreach (ColonyTrail bank in terrain.RiverBanks)
                    bankCells.Add(Pack(bank.x, bank.z));
            startingPopulation = state.population;
            // Two expedition specialists occupy random, distinct seats. All other rolls are independent.
            if (state.logistics.people.Count == 0 && startingPopulation >= 2)
            {
                firstEngineer = identityRandom.Next(1, startingPopulation + 1);
                int secondSeat = identityRandom.Next(1, startingPopulation);
                firstArchitect = secondSeat >= firstEngineer ? secondSeat + 1 : secondSeat;
            }
        }

        internal void NotifyTerrainChanged()
        {
            routeRevision++;
        }

        internal float GetSpeedMultiplier(float cellX, float cellZ) =>
            (terrain != null ? terrain.GetSlopeSpeedMultiplier(cellX, cellZ) : 1f) *
            (state.border.storm ? 0.75f : Flooded((int)Math.Round(cellX), (int)Math.Round(cellZ)) ? 0.45f : 1f);

        internal bool Flooded(int x, int z)
        {
            if (FrontierState.Weather(state.tick) != PlanetEvent.Flood) return false;
            for (int dx = -2; dx <= 2; dx++)
                for (int dz = -2; dz <= 2; dz++)
                    if (dx * dx + dz * dz <= 4 && bankCells.Contains(Pack(x + dx, z + dz))) return true;
            return false;
        }

        internal bool IsInsidePlayable(int x, int z) =>
            terrain != null
                ? terrain.IsCellInsidePlayable(x, z)
                : x >= 0 && x < DefaultMapSize && z >= 0 && z < DefaultMapSize;

        internal ColonyLogisticsSnapshot CaptureSnapshot()
        {
            var snap = new ColonyLogisticsSnapshot
            {
                nextPersonId = nextPersonId,
                recoveredCargo = recoveredCargo,
                completedRestVisits = completedRestVisits,
                suppliedConstruction = suppliedConstruction
            };
            foreach (CargoPile pile in industrySalvage)
                snap.salvage.Add(new ColonyCargoSnapshot
                {
                    cell = pile.Cell, kind = pile.Kind, amount = pile.Amount,
                    constructionOrderId = pile.ConstructionOrder?.id ?? 0
                });
            foreach (ColonyPerson resident in returningResidents)
                snap.returningResidents.Add(resident);
            foreach (Walker w in walkers)
            {
                snap.walkers.Add(new ColonyWalkerSnapshot
                {
                    personId = w.Person.id,
                    jobSiteId = w.JobSite != null ? w.JobSite.id : 0,
                    restSiteId = w.RestSite != null ? w.RestSite.id : 0,
                    deliverySiteId = w.DeliverySite != null ? w.DeliverySite.id : 0,
                    rawDestinationId = w.RawDestination?.id ?? 0,
                    constructionCargoSiteId = w.ConstructionCargoSite?.id ?? 0,
                    lastRawDestination = w.LastRawDestination,
                    lastProductSource = w.LastProductSource, lastSupply = w.LastSupply, supplyKind = w.SupplyKind,
                    preferProducts = w.PreferProducts,
                    // Replan an empty pickup from the restored position. Keep filled water loads and their site.
                    delivery = (int)(w.Delivery == Delivery.RecoverIndustryCargo || w.Delivery == Delivery.CollectWater
                        ? Delivery.Idle : w.Delivery),
                    delay = w.Delay,
                    deliveryRetry = w.DeliveryRetry,
                    restTime = w.RestTime,
                    atAssignment = w.AtAssignment,
                    rationed = w.Rationed,
                    returningFromRest = w.ReturningFromRest,
                    lastGuardRestTick = w.LastGuardRestTick,
                    deployment = (int)w.Deployment,
                    distanceCredit = w.DistanceCredit
                });
            }
            foreach (KeyValuePair<long, byte> kvp in visits)
            {
                if (kvp.Value > 0)
                    snap.visits.Add(new ColonyVisitEntry { x = UnpackX(kvp.Key), z = UnpackZ(kvp.Key), count = kvp.Value });
            }
            return snap;
        }

        internal void RestoreSnapshot(ColonyLogisticsSnapshot snap)
        {
            walkers.Clear();
            returningResidents.Clear();
            visits.Clear();
            industrySalvage.Clear();
            buildingCount = -1;
            routeRevision++;

            foreach (ColonyPerson person in state.logistics.people)
            {
                EnsureEducation(person);
                // Old saves only recorded the job, including for detached guards.
                if (person.job == ColonyJob.Garrison)
                {
                    person.service = ServiceStatus.Active;
                    person.workplace = ColonyDevelopment.GetBuilding(BuildingKind.Outpost).Name;
                }
            }

            if (snap == null)
            {
                RefreshObstacles(true);
                RefreshRaidObstacles();
                Reassign();
                return;
            }

            nextPersonId = snap.nextPersonId;
            recoveredCargo = snap.recoveredCargo;
            completedRestVisits = snap.completedRestVisits;

            if (snap.returningResidents != null)
            {
                foreach (ColonyPerson p in snap.returningResidents)
                {
                    EnsureEducation(p);
                    returningResidents.Enqueue(p);
                }
            }

            if (snap.visits != null)
            {
                foreach (ColonyVisitEntry entry in snap.visits)
                    visits[Pack(entry.x, entry.z)] = (byte)Math.Clamp(entry.count, 0, 255);
            }

            var buildingsById = new Dictionary<int, ColonyBuilding>();
            foreach (ColonyBuilding b in state.buildings)
                buildingsById[b.id] = b;

            suppliedConstruction = snap.suppliedConstruction;
            if (snap.salvage != null)
                foreach (ColonyCargoSnapshot pile in snap.salvage)
                {
                    buildingsById.TryGetValue(pile.constructionOrderId, out ColonyBuilding order);
                    DropIndustryCargo(pile.cell, pile.kind, pile.amount, order);
                }

            var peopleById = new Dictionary<int, ColonyPerson>();
            foreach (ColonyPerson p in state.logistics.people)
                peopleById[p.id] = p;

            if (snap.walkers != null)
            {
                foreach (ColonyWalkerSnapshot ws in snap.walkers)
                {
                    if (!peopleById.TryGetValue(ws.personId, out ColonyPerson person))
                        continue;
                    buildingsById.TryGetValue(ws.jobSiteId, out ColonyBuilding jobSite);
                    buildingsById.TryGetValue(person.thresholdId, out ColonyBuilding threshold);
                    if (threshold == null)
                    {
                        person.thresholdId = 0;
                        person.insideBuildingId = 0;
                        person.resting = false;
                    }
                    buildingsById.TryGetValue(ws.restSiteId, out ColonyBuilding restSite);
                    buildingsById.TryGetValue(ws.deliverySiteId, out ColonyBuilding deliverySite);
                    buildingsById.TryGetValue(ws.rawDestinationId, out ColonyBuilding rawDestination);
                    buildingsById.TryGetValue(ws.constructionCargoSiteId, out ColonyBuilding constructionCargoSite);
                    int cx = (int)Math.Round(person.x);
                    int cz = (int)Math.Round(person.z);
                    walkers.Add(new Walker
                    {
                        Person = person,
                        JobSite = jobSite,
                        Threshold = threshold,
                        RestSite = restSite,
                        DeliverySite = deliverySite,
                        RawDestination = rawDestination,
                        ConstructionCargoSite = constructionCargoSite,
                        LastRawDestination = ws.lastRawDestination,
                        LastProductSource = ws.lastProductSource, LastSupply = ws.lastSupply, SupplyKind = ws.supplyKind,
                        PreferProducts = ws.preferProducts,
                        Cell = Pack(cx, cz),
                        // Salvage pickup points depend on the current lot perimeter. Re-plan on load.
                        Delivery = (Delivery)ws.delivery == Delivery.RecoverIndustryCargo ? Delivery.Idle : (Delivery)ws.delivery,
                        Delay = ws.delay,
                        DeliveryRetry = ws.deliveryRetry,
                        RestTime = ws.restTime,
                        AtAssignment = ws.atAssignment && (jobSite == null || person.insideBuildingId == jobSite.id),
                        Rationed = ws.rationed,
                        ReturningFromRest = ws.returningFromRest,
                        LastGuardRestTick = ws.lastGuardRestTick,
                        Deployment = (Deployment)ws.deployment,
                        DistanceCredit = ws.distanceCredit
                    });
                }
            }

            RefreshObstacles(true);
            RefreshRaidObstacles();
            RebuildOccupancy();
        }

        // Restore named residents before budgeting jobs so returning service members count too.
        internal void RestoreReturningResidents()
        {
            while (walkers.Count < state.population && returningResidents.Count > 0)
            {
                ColonyPerson resident = returningResidents.Dequeue();
                resident.x = LandingX;
                resident.z = LandingZ;
                walkers.Add(new Walker { Person = resident, Cell = Landing });
                state.logistics.people.Add(resident);
            }
        }

        public void Reassign(int waitingForPost = 0)
        {
            RefreshObstacles();
            var slots = new List<(ColonyJob job, ColonyBuilding site)>(state.population);
            for (int i = 0; i < state.courierWorkers; i++) slots.Add((ColonyJob.Courier, null));
            if (state.industryCourierWorkers > 0)
                slots.Add((ColonyJob.IndustryCourier, null));

            for (int i = 0; i < state.frontier.suppliers; i++) slots.Add((ColonyJob.Supplier, null));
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
                if (building.kind == BuildingKind.Quarry && building.waterCourierAssigned)
                    slots.Add((ColonyJob.WaterCourier, building));

                ColonyJob job;
                switch (building.kind)
                {
                    case BuildingKind.Hospital: job = ColonyJob.Doctor; break;
                    case BuildingKind.Farm: job = ColonyJob.Farm; break;
                    case BuildingKind.Outpost: job = ColonyJob.Garrison; break;
                    case BuildingKind.BrickPress: job = ColonyJob.Processor; break;
                    case BuildingKind.DesignOffice: job = ColonyJob.Designer; break;
                    case BuildingKind.ClayPit: job = ColonyJob.ClayMiner; break;
                    case BuildingKind.BrickFactory: job = ColonyJob.KilnWorker; break;
                    case BuildingKind.Quarry:
                    case BuildingKind.Workshop:
                    case BuildingKind.Foundry:
                    case BuildingKind.WindGenerator:
                    case BuildingKind.Pump:
                    case BuildingKind.Treatment:
                    case BuildingKind.HeatingPlant:
                    case BuildingKind.AirPlant:
                    case BuildingKind.Exchange:
                    case BuildingKind.Recycling:
                    case BuildingKind.Preserve:
                    case BuildingKind.PrecisionShop:
                    case BuildingKind.ElectronicsPlant:
                    case BuildingKind.AssemblyHall:
                    case BuildingKind.Depot: job = ColonyJob.Industry; break;
                    default: continue;
                }
                int deployed = job == ColonyJob.Garrison ? DeployedAt(building) : 0;
                for (int count = deployed; count < building.assignedWorkers; count++)
                    slots.Add((job, building));
            }

            int waitingStart = slots.Count;
            for (int index = 0; index < waitingForPost; index++)
                slots.Add((ColonyJob.Idle, null));
            for (int index = 0; index < state.freeColonists; index++)
                slots.Add((ColonyJob.Idle, homes.Count == 0 ? null : homes[index % homes.Count]));

            var available = new List<Walker>(walkers);
            List<Walker> deployedWalkers = available.FindAll(walker => walker.Deployment != Deployment.None);
            available.RemoveAll(walker => walker.Deployment != Deployment.None);
            var assigned = new Walker[slots.Count];
            // Keep existing guards at their posts. Only mobilized residents may fill vacancies.
            for (int index = 0; index < waitingStart; index++)
            {
                var (job, site) = slots[index];
                if (job != ColonyJob.Garrison) continue;
                int match = available.FindIndex(w => w.Person.Serving && w.JobSite == site && w.AtAssignment);
                if (match < 0)
                    match = available.FindIndex(w => w.Person.Serving && w.JobSite == site);
                if (match < 0) continue;
                assigned[index] = available[match];
                available.RemoveAt(match);
            }
            for (int index = 0; index < waitingStart + waitingForPost; index++)
            {
                if (assigned[index] != null || (index < waitingStart && slots[index].job != ColonyJob.Garrison))
                    continue;
                int match = available.FindIndex(w => w.Person.Serving);
                if (match < 0) continue;
                assigned[index] = available[match];
                available.RemoveAt(match);
            }
            // Reserve named staff before matching automatic jobs, even if the old job still exists.
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                if (job != ColonyJob.Designer && job != ColonyJob.ClayMiner)
                    continue;
                int selected = job == ColonyJob.ClayMiner
                    ? available.FindIndex(walker => walker.Person.pitId == site.id)
                    : available.FindIndex(walker => walker.Person.id == site.designerId);
                if (selected < 0)
                    continue;
                assigned[index] = available[selected];
                available.RemoveAt(selected);
            }
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                if (assigned[index] != null)
                    continue;
                int match = available.FindIndex(walker => walker.Person.job == job && walker.JobSite == site);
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

                    walker.Goal = InvalidKey;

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
                walker.Person.thresholdId = 0;
                walker.Person.insideBuildingId = 0;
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
                state.logistics.courierStatus = "Для доставки нужна ферма или воинская часть и свободный колонист.";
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

            int id = ++nextPersonId;
            long spawn = id > startingPopulation && homes.Count > 0
                ? FindHousingEntrance(homes[(id - 1) % homes.Count]) : Landing;
            if (id <= startingPopulation)
            {
                int side = (int)Math.Ceiling(Math.Sqrt(startingPopulation + 1));
                int center = side / 2;
                int index = id - 1;
                if (index >= center * side + center)
                    index++;
                int sx = LandingX + (index % side - center);
                int sz = LandingZ + (index / side - center);
                spawn = Pack(sx, sz);
            }
            return new Walker
            {
                Person = new ColonyPerson
                {
                    id = id,
                    firstName = PickName(firstNames, "Колонист"),
                    lastName = PickName(lastNames, $"№{id}"),
                    age = identityRandom.Next(20, 56),
                    education = RollEducation(id),
                    x = UnpackX(spawn),
                    z = UnpackZ(spawn)
                },
                Cell = spawn,
                Delay = Math.Min(0.65f, id * 0.08f)
            };
        }

        private ColonyEducation RollEducation(int id)
        {
            if (id == firstEngineer) return ColonyEducation.Engineer;
            if (id == firstArchitect) return ColonyEducation.Architect;
            int roll = identityRandom.Next(100);
            return roll < 5 ? ColonyEducation.Engineer : roll < 10 ? ColonyEducation.Architect : ColonyEducation.General;
        }

        private void EnsureEducation(ColonyPerson person)
        {
            if (person.education == ColonyEducation.Unspecified)
                person.education = RollEducation(person.id);
        }

        private string PickName(IReadOnlyList<string> names, string fallback) =>
            names != null && names.Count > 0 ? names[identityRandom.Next(names.Count)] : fallback;

        private static string Workplace(ColonyJob job, ColonyBuilding site)
        {
            if (job == ColonyJob.Supplier) return "Районное снабжение";
            if (job == ColonyJob.Courier)
                return "Продовольственный склад";
            if (job == ColonyJob.IndustryCourier)
                return "Строительные и промышленные перевозки";
            if (job == ColonyJob.WaterCourier)
                return "Носильщик воды · шахта";
            if (job == ColonyJob.Idle || site == null)
                return null;

            string building = ColonyDevelopment.GetBuilding(site.kind).Name;
            return job == ColonyJob.Builder ? $"Стройплощадка · {building}" : building;
        }

        private long FindHousingEntrance(ColonyBuilding housing)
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
                DropIndustryCargo(Landing, ColonyCargo.Food, recoveredCargo);
                recoveredCargo = 0;
                changed = true;
            }

            changed |= AdvanceVehicles(seconds);
            RebuildOccupancy();
            foreach (Walker walker in walkers)
            {
                if (walker.Person.riding > 0) continue;
                if (walker.Person.dustRecovery > 0f)
                {
                    bool filtered = walker.Person.insideBuildingId != 0 && walker.Threshold != null &&
                        walker.Threshold.Served(ServiceKind.Air);
                    walker.Person.dustRecovery = Math.Max(0f, walker.Person.dustRecovery - seconds * (filtered ? 3f : 1f) * (state.frontier.path == 2 ? 2f : 1f));
                    changed = true;
                }
                if (walker.Deployment != Deployment.None)
                    continue;
                if (walker.Threshold == null && dustCells.Contains(walker.Cell))
                {
                    // Head for the nearest clear lane without dropping the current job or cargo.
                    walker.AtAssignment = false;
                    walker.EscapingDust = true;
                    walker.Goal = walker.Cell;
                    walker.GoalSite = null;
                    walker.Steps.Clear();
                    changed |= Move(walker, walker.Cell, seconds, out _);
                    walker.EscapingDust = false;
                    walker.Goal = InvalidKey;
                    continue;
                }
                if (state.battle.active && state.border.moving && state.border.civilian == walker.Person.id &&
                    !walker.Person.Serving)
                {
                    walker.AtAssignment = false;
                    if (walker.Threshold != null) changed |= LeaveDoor(walker, seconds);
                    else if (state.border.met) changed |= Move(walker, Landing, seconds, out _);
                    continue;
                }
                if (walker.Person.Striking) continue;
                if (walker.Delay > 0f)
                {
                    walker.Delay -= seconds;
                    continue;
                }

                if (walker.Threshold != null)
                {
                    ColonyBuilding destination = IsCourier(walker.Person.job)
                        ? CourierDoor(walker) : walker.RestSite ?? walker.JobSite;
                    if (destination != walker.Threshold ||
                        (walker.Person.insideBuildingId == 0 && IsBlocked(walker.Cell)))
                    {
                        changed |= LeaveDoor(walker, seconds);
                        continue;
                    }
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
                while (!state.GarrisonOnAlert && state.frontier.emergencyUntil <= state.tick && seats > 0)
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
            survey.Goal = InvalidKey;
            if (!PrepareRoute(survey, Index(room), room))
                return false;
            if (idle)
                return true;

            int outward = survey.Route.Count - 1;
            survey.Cell = survey.Route[outward];
            survey.Goal = InvalidKey;
            ColonyBuilding work = walker.JobSite;
            if (!PrepareRoute(survey, Index(work), work))
                return false;

            int roundTrip = outward + survey.Route.Count - 1;
            float breakWindow = ColonySimulation.TickDuration - RestDuration - RestReturnMargin;
            return roundTrip / GroundSpeed <= breakWindow;
        }

        private bool AdvanceRest(Walker walker, float seconds)
        {
            ColonyBuilding room = walker.RestSite;
            long goal = Index(room);
            if (walker.Person.insideBuildingId != room.id && !PrepareRoute(walker, goal, room))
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

        private long WorkDestination(Walker walker)
        {
            if (walker.JobSite != null)
                return Index(walker.JobSite);

            long neighbor = LandingNeighbors[(walker.Person.id - 1) % LandingNeighbors.Length];
            return IsBlocked(neighbor) ? Landing : neighbor;
        }

        internal ColonyPerson DesignerAt(ColonyBuilding office)
        {
            foreach (Walker walker in walkers)
                if (!walker.Person.Striking && walker.Person.id == office.designerId && walker.Person.job == ColonyJob.Designer &&
                    walker.JobSite == office && walker.AtAssignment && walker.RestSite == null &&
                    walker.Deployment == Deployment.None && walker.Person.insideBuildingId == office.id)
                    return walker.Person;
            return null;
        }

        internal int WorkersAt(ColonyBuilding site, ColonyJob job)
        {
            if (ColonySoilState.Outdoors(site) && state.soil.DustAt(site.Footprint) > 0f)
                return 0;
            int present = 0;
            foreach (Walker walker in walkers)
            {
                if (!walker.Person.Striking && walker.Person.job == job && walker.JobSite == site && walker.AtAssignment &&
                    walker.Person.insideBuildingId == site.id && walker.Deployment == Deployment.None)
                    present++;
            }

            return present;
        }

        internal bool ReadyAtPost(ColonyBuilding site) => walkers.Exists(w => w.JobSite == site &&
            w.Person.insideBuildingId == site.id && w.Person.Serving && w.Person.wound == 0 &&
            !w.Person.Striking && IsReadyGarrison(w));

        internal int DeployedGarrison => CountWalkers(walker => walker.Deployment != Deployment.None);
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

        internal ColonyBuilding PostFor(ColonyPerson person) =>
            walkers.Find(w => w.Person == person && w.Person.job == ColonyJob.Garrison)?.JobSite;

        private static bool CanLeavePost(Walker w) => w != null && w.Person.Serving && IsReadyGarrison(w) &&
            w.JobSite != null && w.JobSite.foodStock > 0 && w.Person.wound == 0 &&
            w.Person.fatigue < 85 && w.Person.morale >= 25;

        internal bool CanDepart(ColonyPerson person) => CanLeavePost(walkers.Find(w => w.Person == person));

        internal void UpdateReadiness()
        {
            foreach (Walker w in walkers) w.Person.ready = CanLeavePost(w);
        }

        internal int Deploy(ColonyPerson person)
        {
            Walker w = walkers.Find(a => a.Person == person);
            ColonyBuilding post = w.JobSite;
            // Keep at least one serving available for each other guard already cleared for duty.
            int ready = CountWalkers(a => a.JobSite == post && CanLeavePost(a));
            int meals = post.foodStock > ready ? 2 : 1;
            post.foodStock -= meals;
            Detach(w, Deployment.Battle);
            person.ready = false;
            return meals;
        }

        internal bool ByRiver(float x, float z, float radius)
        {
            foreach (long cell in bankCells)
            {
                float dx = UnpackX(cell) - x, dz = UnpackZ(cell) - z;
                if (dx * dx + dz * dz <= radius * radius) return true;
            }
            return false;
        }

        // Reuse the same coarse paths as carriers. Rebuild only when a target or obstruction changes.
        internal int FieldRevision => routeRevision;
        internal bool FieldPath(int x, int z, int gx, int gz, List<System.Numerics.Vector2> path)
        {
            path.Clear();
            var survey = new Walker { Cell = Pack(x, z) };
            if (!PrepareRoute(survey, Pack(gx, gz), field: true)) return false;
            foreach (long cell in survey.Route)
                path.Add(new System.Numerics.Vector2(UnpackX(cell), UnpackZ(cell)));
            return true;
        }

        internal void ReleaseFromDuty(ColonyPerson person)
        {
            if (!person.detached) return;
            Walker walker = walkers.Find(w => w.Person == person);
            walker.Cell = Pack((int)Math.Round(person.x), (int)Math.Round(person.z));
            ReturnToPost(walker);
        }

        internal void ReturnFromSortie()
        {
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment == Deployment.Sortie)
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
                index = walkers.FindIndex(walker => walker.Deployment == Deployment.None && walker.Person.pitId == 0);
            if (index < 0)
                index = walkers.FindIndex(walker => walker.Person.pitId == 0);
            return index >= 0 ? RemoveWalker(index) : 0;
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
            ClearDoor(walker);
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
            walker.Goal = InvalidKey;
            walker.Delay = 0f;
        }

        internal bool IsCombatCellOpen(int x, int z) =>
            !IsTerrainOrBuildingBlocked(Pack(x, z)) && !dustCells.Contains(Pack(x, z));

        private static bool IsCourier(ColonyJob job) =>
            job == ColonyJob.Supplier || job == ColonyJob.Courier || job == ColonyJob.IndustryCourier || job == ColonyJob.WaterCourier;

        internal static bool HandlesIndustryCargo(BuildingKind kind) =>
            kind == BuildingKind.Quarry || ColonyDevelopment.IsFactory(kind);

        internal static ColonyCargo ProductKind(BuildingKind kind) =>
            kind == BuildingKind.Workshop ? ColonyCargo.Materials : ColonyCargo.Metal;

        internal static string CargoName(ColonyCargo kind)
        {
            switch (kind)
            {
                case ColonyCargo.Raw: return "Сырьё";
                case ColonyCargo.Bricks: return "Кирпичи";
                case ColonyCargo.Materials: return "Стройматериалы";
                case ColonyCargo.Metal: return "Металл";
                case ColonyCargo.Water: return "Речная вода";
                default: return CargoStock.Names[(int)kind];
            }
        }

        private void SetCourierStatus(Walker walker, string message)
        {
            if (walker.Person.job == ColonyJob.WaterCourier)
                walker.JobSite.waterStatus = message;
            else if (walker.Person.job == ColonyJob.Supplier) state.frontier.delivery = message;
            else if (walker.Person.job == ColonyJob.IndustryCourier)
                state.logistics.industryCourierStatus = message;
            else
                state.logistics.courierStatus = message;
        }

        private bool AdvanceCourier(Walker walker, float seconds)
        {
            walker.DeliveryRetry -= seconds;
            if (walker.Person.job == ColonyJob.WaterCourier)
                return AdvanceWater(walker, seconds);
            bool supplier = walker.Person.job == ColonyJob.Supplier;
            bool industrial = walker.Person.job == ColonyJob.IndustryCourier;
            if (walker.Delivery == Delivery.Idle && (walker.DeliveryRetry > 0f ||
                !(supplier ? TrySupplyTrip(walker) : industrial ? ChooseIndustryDelivery(walker) : ChooseDelivery(walker))))
            {
                if (walker.DeliveryRetry <= 0f)
                {
                    walker.DeliveryRetry = 0.5f;
                    SetCourierStatus(walker, supplier ? "Нет доступных заказов снабжения." : industrial
                        ? "Ожидает доступный груз для стройки или производства."
                        : "Носильщик ждёт доступного груза.");
                }

                return Move(walker, Landing, seconds, out _);
            }


            ColonyBuilding site = CourierDoor(walker);
            long goal = site != null ? Index(site) :
                walker.Delivery == Delivery.RecoverIndustryCargo ? walker.PickupCell : Landing;
            if (!PrepareRoute(walker, goal, site))
            {
                if (dustCells.Count > 0 && !state.raidArea.IsClosed)
                {
                    // Reuse the same destination when the dust clears or a detour opens.
                    walker.WaitingForDust = true;
                    SetCourierStatus(walker, "Нет обхода во время выброса пыли. Носильщик ждёт.");
                    return false;
                }
                // Keep loaded cargo if a raid or new building blocks a route.
                ResetDelivery(walker);

                walker.Delay = 0.5f;
                SetCourierStatus(walker, state.raidArea.IsClosed
                    ? "Носильщик не нашёл обход перекрытого участка."
                    : "Носильщик не нашёл проход к цели.");
                return false;
            }

            if (walker.WaitingForDust)
            {
                walker.WaitingForDust = false;
                SetCourierStatus(walker, "Проход свободен. Носильщик продолжает путь.");
            }
            bool changed = Move(walker, goal, seconds, out bool arrived, site);
            return arrived ? FinishLeg(walker) || changed : changed;
        }

        private static ColonyBuilding CourierDoor(Walker walker)
        {
            switch (walker.Delivery)
            {
                case Delivery.SupplyWater:
                    return walker.JobSite;
                case Delivery.BinPickup:
                case Delivery.BinDrop:
                case Delivery.CollectHarvest:
                case Delivery.SupplyOutpost:
                case Delivery.CollectRaw:
                case Delivery.CollectProduct:
                case Delivery.SupplyIndustry:
                case Delivery.SupplyConstruction:
                    return walker.DeliverySite;
                default:
                    return null;
            }
        }

        private static void ResetDelivery(Walker walker)
        {
            walker.WaitingForDust = false;
            walker.DeliverySite = null;
            walker.RawDestination = null;
            walker.CargoToRecover = null;
            walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
            walker.DeliveryRetry = 0f;
        }

        private bool PlanBankTrip(Walker walker)
        {
            // Aim at the closest open bank. The search can stop at another reachable bank
            // if the direct approach is enclosed, without running a separate search per cell.
            int best = int.MaxValue;
            long target = InvalidKey;
            int x = UnpackX(walker.Cell), z = UnpackZ(walker.Cell);
            foreach (long cell in bankCells)
            {
                int distance = Heuristic(x, z, UnpackX(cell), UnpackZ(cell));
                if (distance >= best || IsBlocked(cell)) continue;
                target = cell;
                best = distance;
            }
            if (target == InvalidKey || !PrepareRoute(walker, target, anyBank: true))
                return false;
            walker.PickupCell = walker.Goal;
            walker.Delivery = Delivery.CollectWater;
            return true;
        }

        private bool AdvanceWater(Walker walker, float seconds)
        {
            ColonyBuilding site = walker.JobSite;
            string previous = site.waterStatus;
            if (walker.Delivery == Delivery.Idle)
            {
                if (site.Served(ServiceKind.Water))
                {
                    site.waterStatus = "Шахта подключена к водопроводу. Носильщик в резерве.";
                    return site.waterStatus != previous;
                }
                if (site.waterStock > ColonyDevelopment.WaterReorder)
                {
                    site.waterStatus = "Запаса достаточно. Носильщик ждёт следующего рейса.";
                    return site.waterStatus != previous;
                }
                if (walker.DeliveryRetry > 0f) return false;
                if (!PlanBankTrip(walker))
                {
                    site.waterStatus = bankCells.Count == 0 ? "Нет источника речной воды." : "Нет прохода к берегу реки.";
                    walker.DeliveryRetry = 2f;
                    return site.waterStatus != previous;
                }
            }

            if (walker.Delivery == Delivery.CollectWater)
            {
                if (!PrepareRoute(walker, walker.PickupCell))
                {
                    ResetDelivery(walker);
                    site.waterStatus = "Подход к воде закрыт. Ищем другой путь.";
                    return true;
                }
                site.waterStatus = "Носильщик идёт к реке.";
                bool moved = Move(walker, walker.PickupCell, seconds, out bool atBank);
                if (!atBank || !bankCells.Contains(walker.Cell))
                    return moved || site.waterStatus != previous;

                walker.Person.cargo = ColonyDevelopment.WaterCapacity - site.waterStock;
                walker.Person.cargoKind = ColonyCargo.Water;
                walker.Delivery = Delivery.SupplyWater;
                site.waterStatus = $"С реки в пути · {walker.Person.cargo} ед. воды.";
                return true;
            }

            ColonyFootprint lot = site.Footprint;
            long door = Pack(lot.EntranceX, lot.EntranceZ);
            if (dustCells.Contains(door))
            {
                site.waterStatus = "Вход в пыли. Носильщик с водой ждёт открытия прохода.";
                // Keep approaching during a release. The entrance may reopen for only a few seconds.
                bool closer = ApproachDustEdge(walker, lot, seconds);
                return closer || site.waterStatus != previous;
            }
            if (!PrepareRoute(walker, door, site))
            {
                site.waterStatus = "Нет прохода к участку. Вода у носильщика.";
                return site.waterStatus != previous;
            }
            site.waterStatus = "Носильщик несёт воду ко входу.";
            bool walking = Move(walker, door, seconds, out bool atDoor, site);
            if (!atDoor) return walking || site.waterStatus != previous;

            int amount = Math.Min(walker.Person.cargo, ColonyDevelopment.WaterCapacity - site.waterStock);
            site.waterStock += amount;
            state.today.waterIn += amount;
            ClearBag(walker);
            site.waterStatus = $"Доставлено воды · {amount} ед.";
            return true;
        }

        private bool ApproachDustEdge(Walker walker, ColonyFootprint lot, float seconds)
        {
            // Stage on the entrance side even when the river is behind the quarry.
            // This keeps the short gap between dry production ticks usable.
            for (int distance = 1; distance <= 12; distance++)
            {
                int x = lot.EntranceX + lot.FrontX * distance;
                int z = lot.EntranceZ + lot.FrontZ * distance;
                long wait = Pack(x, z);
                if (IsBlocked(wait)) continue;
                return wait != walker.Cell && Move(walker, wait, seconds, out _);
            }
            return false;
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
                if (!site.IsBlueprint || (site.reservedBricks == 0 && site.reservedMaterials == 0 && site.reservedMetal == 0) ||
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
                ? 0 : ColonyDevelopment.GetResearch(ResearchKind.Metallurgy).RawOre;

        private int MissingSamples => Math.Max(0, RawResearchReserve - state.rawOre);

        private bool TryPlanRaw(Walker walker)
        {
            foreach (ColonyBuilding quarry in state.buildings)
            {
                if (!quarry.IsComplete || quarry.kind != BuildingKind.Quarry || quarry.rawStock == 0 ||
                    !PrepareRoute(walker, Index(quarry), quarry))
                    continue;

                var survey = new Walker { Cell = walker.Route[walker.Route.Count - 1] };
                // Drawings use samples from the depot. Factory deliveries bypass it.
                bool needsSamples = MissingSamples > 0 && PrepareRoute(survey, Landing);
                ColonyBuilding factory = needsSamples ? null : ChooseRawDestination(survey, walker.LastRawDestination);
                if (!needsSamples && factory == null)
                    continue;

                walker.DeliverySite = quarry;
                walker.RawDestination = factory;
                walker.Delivery = Delivery.CollectRaw;
                SetCourierStatus(walker, needsSamples ? "В шахту за пробами для склада." : "В шахту за сырьём.");
                return true;
            }

            if (state.rawOre <= RawResearchReserve || !PrepareRoute(walker, Landing))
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
                if (!building.IsComplete || !ColonyDevelopment.IsFactory(building.kind) ||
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
                if (!building.IsComplete || !ColonyDevelopment.IsFactory(building.kind) || building.productStock == 0 ||
                    CargoStock.Room(state, ProductKind(building.kind)) <= 0 ||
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
                if (pile.ConstructionOrder == null && CargoStock.Room(state, pile.Kind) == 0) continue;
                long cell = pile.Cell;
                if (IsClosed(cell))
                    continue;
                if (blockedCells.Contains(cell))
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

        private bool PrepareSalvageEntrance(Walker walker, long center, out long cell)
        {
            int x = UnpackX(center);
            int z = UnpackZ(center);
            foreach (ColonyBuilding building in state.buildings)
            {
                ColonyFootprint lot = building.Footprint;
                if (x < lot.MinX || x > lot.MaxX || z < lot.MinZ || z > lot.MaxZ ||
                    (building.kind == BuildingKind.Road && building.IsComplete))
                    continue;
                if (PrepareRoute(walker, Index(building), building))
                {
                    cell = walker.Route[walker.Route.Count - 1];
                    return true;
                }
            }
            cell = InvalidKey;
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
                    walkers.Exists(other => other != walker && other.DeliverySite == building &&
                        (other.Delivery == Delivery.CollectRations || other.Delivery == Delivery.SupplyOutpost)) ||
                    !PrepareRoute(walker, Index(building), building))
                    continue;

                walker.DeliverySite = building;
                walker.Delivery = Delivery.CollectRations;
                state.logistics.courierStatus = "Носильщик идёт на склад за брикетами.";
                return true;
            }

            foreach (ColonyBuilding building in state.buildings)
            {
                if (!building.IsComplete || building.kind != BuildingKind.Farm || building.foodStock <= 0 || CargoStock.Room(state, ColonyCargo.Food) == 0 ||
                    walkers.Exists(other => other != walker && other.DeliverySite == building && other.Delivery == Delivery.CollectHarvest) ||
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
            capacity += state.frontier.packBonus;
            switch (walker.Delivery)
            {
                case Delivery.BinLoad:
                case Delivery.BinDrop:
                case Delivery.BinPickup:
                    return FinishSupply(walker, walker.SupplyKind == ColonyCargo.Organics ? capacity * 5 : capacity);
                case Delivery.CollectHarvest:
                    walker.Person.cargoKind = ColonyCargo.Food;
                    amount = Math.Min(CargoStock.Room(state, ColonyCargo.Food), Math.Min(capacity, walker.DeliverySite.foodStock));
                    walker.DeliverySite.foodStock -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = amount > 0 ? "Носильщик несёт брикеты на склад." : "Носильщик ждёт урожая.";
                    return amount > 0;
                case Delivery.ReturnToWarehouse:
                    return StoreBag(walker);
                case Delivery.CollectRations:
                    walker.Person.cargoKind = ColonyCargo.Food;
                    amount = Math.Min(capacity, Math.Min(state.food, MissingRations(walker.DeliverySite)));
                    state.food -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.SupplyOutpost : Delivery.Idle;
                    if (amount > 0)
                        state.logistics.courierStatus = "Носильщик несёт пищевые брикеты в воинскую часть.";
                    return amount > 0;
                case Delivery.SupplyOutpost:
                    amount = Math.Min(walker.Person.cargo, MissingRations(walker.DeliverySite));
                    walker.Person.cargo -= amount;
                    walker.DeliverySite.foodStock += amount;
                    walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = walker.Person.cargo > 0
                        ? "Носильщик возвращает лишние брикеты на склад." : "Брикеты доставлены в воинскую часть.";
                    return amount > 0;
                case Delivery.CollectRaw:
                    int wanted = walker.RawDestination == null ? MissingSamples : FactoryRawBuffer - walker.RawDestination.rawStock;
                    amount = Math.Min(capacity, Math.Min(walker.DeliverySite.rawStock, Math.Max(0, wanted)));
                    walker.DeliverySite.rawStock -= amount;
                    return CarryRaw(walker, amount, walker.RawDestination);
                case Delivery.CollectStoredRaw:
                    amount = Math.Min(capacity, Math.Min(state.rawOre - RawResearchReserve,
                        FactoryRawBuffer - walker.DeliverySite.rawStock));
                    amount = Math.Max(0, amount);
                    state.rawOre -= amount;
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
                    amount = Math.Min(CargoStock.Room(state, ProductKind(walker.DeliverySite.kind)), Math.Min(capacity, walker.DeliverySite.productStock));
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
                    if (pile.ConstructionOrder == null) amount = Math.Min(amount, CargoStock.Room(state, pile.Kind));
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
            ColonyCargo kind = site.reservedBricks > 0 ? ColonyCargo.Bricks :
                site.reservedMaterials > 0 ? ColonyCargo.Materials : ColonyCargo.Metal;
            int amount = Math.Min(capacity, kind == ColonyCargo.Bricks ? site.reservedBricks :
                kind == ColonyCargo.Materials ? site.reservedMaterials : site.reservedMetal);
            if (amount == 0)
            {
                ResetDelivery(walker);
                return false;
            }

            if (kind == ColonyCargo.Bricks)
                site.reservedBricks -= amount;
            else if (kind == ColonyCargo.Materials)
                site.reservedMaterials -= amount;
            else
                site.reservedMetal -= amount;

            walker.Person.cargoKind = kind;
            walker.Person.cargo = amount;
            walker.ConstructionCargoSite = site;
            walker.Delivery = Delivery.SupplyConstruction;
            SetCourierStatus(walker, $"На стройку · {CargoName(walker.Person.cargoKind)} ({amount} ед.).");
            return true;
        }

        private bool UnloadConstructionCargo(Walker walker)
        {
            ColonyBuilding site = walker.DeliverySite;
            if (walker.Person.cargoKind == ColonyCargo.Bricks)
                site.deliveredBricks += walker.Person.cargo;
            else if (walker.Person.cargoKind == ColonyCargo.Materials)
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
                if (kind == ColonyCargo.Bricks)
                    order.reservedBricks += amount;
                else if (kind == ColonyCargo.Materials)
                    order.reservedMaterials += amount;
                else
                    order.reservedMetal += amount;

                ClearBag(walker);
                SetCourierStatus(walker, $"Груз возвращён в резерв стройки · {CargoName(kind)} ({amount} ед.).");
                return amount > 0;
            }

            if (kind != ColonyCargo.Water)
            {
                int unloaded = Math.Min(amount, CargoStock.Room(state, kind));
                CargoStock.Change(state, kind, unloaded);
                if (unloaded < amount)
                {
                    // Returns and old saves can briefly exceed capacity. Leave the excess
                    // as recoverable cargo at the landing rather than deleting it.
                    DropIndustryCargo(Landing, kind, amount - unloaded);
                    amount = unloaded;
                }
                walker.PreferProducts = false;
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
            walkers.Exists(walker => walker.Person.cargo > 0 && walker.Person.cargoKind != ColonyCargo.Food &&
                walker.Person.cargoKind != ColonyCargo.Water);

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

        internal int ConsumeFood(int demand)
        {
            Take(ref state.food, ref demand);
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
            if (walker.Person.cargoKind != ColonyCargo.Water)
                DropIndustryCargo(walker.Cell, walker.Person.cargoKind, walker.Person.cargo, walker.ConstructionCargoSite);
            // An interrupted water run is emptied locally. It cannot turn into food or warehouse stock.
            ClearBag(walker);
        }

        private void DropIndustryCargo(long cell, ColonyCargo kind, int amount, ColonyBuilding constructionOrder = null)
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
            DropIndustryCargo(Index(site), ColonyCargo.Food, site.foodStock);
            DropIndustryCargo(Index(site), ColonyCargo.Clay, site.clayBatch);
            for (int i = 0; i < CargoStock.Count; i++)
                DropIndustryCargo(Index(site), (ColonyCargo)i, site.bins[i]);
            if (ColonyDevelopment.IsFactory(site.kind))
                DropIndustryCargo(Index(site), ProductKind(site.kind), site.productStock);
            if (site.IsBlueprint)
            {
                DropIndustryCargo(Index(site), ColonyCargo.Bricks, site.deliveredBricks);
                DropIndustryCargo(Index(site), ColonyCargo.Materials, site.deliveredMaterials);
                DropIndustryCargo(Index(site), ColonyCargo.Metal, site.deliveredMetal);
            }
            foreach (CargoPile pile in industrySalvage)
                if (pile.ConstructionOrder == site)
                    pile.ConstructionOrder = null;
            foreach (Walker walker in walkers)
            {
                if (walker.Threshold == site)
                    ClearDoor(walker);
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
                    walker.Goal = InvalidKey;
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
            blockedCells.Clear();
            entranceNodes.Clear();
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind == BuildingKind.Road && building.IsComplete)
                    continue;
                ColonyFootprint footprint = building.Footprint;
                entranceNodes.Add(DoorNode(footprint));
                for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
                {
                    for (int x = footprint.MinX; x <= footprint.MaxX; x++)
                        blockedCells.Add(Pack(x, z));
                }
            }

            state.logistics.trails.RemoveAll(trail =>
            {
                long tile = Pack(trail.x, trail.z);
                if (!blockedCells.Contains(tile))
                    return false;
                visits.Remove(tile);
                return true;
            });
        }

        internal bool TryMarkRaidArea(int preferredSector, out int sector)
        {
            sector = preferredSector;
            long center = InvalidKey;
            int bestScore = int.MinValue;
            var survey = new Walker { Cell = Landing };
            foreach (ColonyBuilding building in state.buildings)
            {
                survey.Cell = Landing;
                survey.Goal = InvalidKey;
                if (!building.IsComplete || building.assignedWorkers == 0 ||
                    (building.kind != BuildingKind.Farm && building.kind != BuildingKind.Outpost &&
                     building.kind != BuildingKind.Quarry && building.kind != BuildingKind.Foundry &&
                     building.kind != BuildingKind.Workshop && building.kind != BuildingKind.BrickFactory) ||
                    !PrepareRoute(survey, Index(building), building) || survey.Route.Count < 2)
                    continue;

                // A wet mine can also lose the path between the river and its door.
                if (building.kind == BuildingKind.Quarry && building.waterCourierAssigned && bankCells.Count > 0)
                {
                    var route = new Walker { Cell = survey.Route[survey.Route.Count - 1] };
                    long bank = InvalidKey;
                    int distance = int.MaxValue;
                    foreach (long cell in bankCells)
                    {
                        int d = Heuristic(building.x, building.z, UnpackX(cell), UnpackZ(cell));
                        if (d >= distance || IsBlocked(cell)) continue;
                        bank = cell;
                        distance = d;
                    }
                    if (bank != InvalidKey && PrepareRoute(route, bank, anyBank: true) && route.Route.Count > 1)
                        survey = route;
                }
                int middle = survey.Route.Count / 2;
                for (int index = 1; index < survey.Route.Count; index++)
                {
                    long cell = survey.Route[index];
                    int targetSector = SectorOf(cell);
                    int v = visits.TryGetValue(cell, out byte count) ? count : 0;
                    int score = v * 8 + (building.kind == BuildingKind.Outpost ? 18 : 0)
                        + (targetSector == preferredSector ? 10 : 0) - Math.Abs(index - middle);
                    if (score <= bestScore)
                        continue;

                    center = cell;
                    sector = targetSector;
                    bestScore = score;
                }
            }

            if (center == InvalidKey)
                return false;

            int centerX = UnpackX(center);
            int centerZ = UnpackZ(center);
            for (int z = centerZ - 1; z <= centerZ + 1; z++)
            {
                for (int x = centerX - 1; x <= centerX + 1; x++)
                {
                    long cell = Pack(x, z);
                    if (cell != Landing && IsInsidePlayable(x, z) && !IsTerrainOrBuildingBlocked(cell))
                        state.raidArea.tiles.Add(new ColonyTrail { x = x, z = z });
                }
            }

            return state.raidArea.tiles.Count > 0;
        }

        internal void RefreshDustObstacles()
        {
            dustCells.Clear();
            foreach (SilverDust cloud in state.soil.clouds)
            {
                for (int z = (int)Math.Ceiling(cloud.z - cloud.radius); z <= cloud.z + cloud.radius; z++)
                    for (int x = (int)Math.Ceiling(cloud.x - cloud.radius); x <= cloud.x + cloud.radius; x++)
                        if (cloud.Contains(x, z))
                            dustCells.Add(Pack(x, z));
            }
            routeRevision++;
        }

        internal void ExposeToDust()
        {
            SilverDust cloud = state.soil.clouds[state.soil.clouds.Count - 1];
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment != Deployment.None)
                    continue;
                ColonyPerson person = walker.Person;
                bool exposed = person.insideBuildingId == 0
                    ? cloud.Contains(person.x, person.z)
                    : walker.Threshold != null && ColonySoilState.Outdoors(walker.Threshold) &&
                      cloud.Covers(walker.Threshold.Footprint);
                if (exposed)
                    person.dustRecovery = SilverDust.Recovery;
            }
        }

        internal void RefreshRaidObstacles()
        {
            raidBlockedCells.Clear();
            if (state.raidArea.IsClosed)
            {
                foreach (ColonyTrail tile in state.raidArea.tiles)
                    raidBlockedCells.Add(Pack(tile.x, tile.z));

                foreach (Walker walker in walkers)
                {
                    if (!IsCourier(walker.Person.job))
                        continue;

                    foreach (long step in walker.Steps)
                    {
                        if (!raidBlockedCells.Contains(NodeToCell(step)))
                            continue;

                        SetCourierStatus(walker, "Носильщик ищет обход перекрытого участка.");
                        break;
                    }
                }
            }

            routeRevision++;
        }

        private static int SectorOf(long cell)
        {
            int x = UnpackX(cell) - LandingX;
            int z = UnpackZ(cell) - LandingZ;
            if (z >= Math.Abs(x))
                return 0;
            return x >= 0 ? 1 : 2;
        }

        private static void SetNode(Walker walker, long node)
        {
            walker.Node = node;
            walker.Cell = NodeToCell(node);
            walker.Person.x = (UnpackX(node) - 1) / (float)Lanes;
            walker.Person.z = (UnpackZ(node) - 1) / (float)Lanes;
        }

        private void RebuildOccupancy()
        {
            occupiedNodes.Clear();
            foreach (Walker walker in walkers)
            {
                if (walker.Deployment != Deployment.None || walker.Person.riding > 0)
                    continue;
                if (walker.Threshold != null)
                {
                    // The last short segment is continuous. Keep its outdoor node reserved only in transit.
                    walker.Node = DoorNode(walker.Threshold.Footprint);
                    walker.Cell = NodeToCell(walker.Node);
                    if (walker.Person.insideBuildingId == 0)
                        occupiedNodes.Add(walker.Node);
                    continue;
                }
                int x = (int)Math.Round(walker.Person.x * Lanes) + 1;
                int z = (int)Math.Round(walker.Person.z * Lanes) + 1;
                long node = Pack(x, z);
                if (occupiedNodes.Contains(node) || IsTerrainOrBuildingBlocked(NodeToCell(node)))
                {
                    node = FindSpace(x, z);
                    walker.Goal = InvalidKey;
                    walker.AtAssignment = false;
                }
                SetNode(walker, node);
                occupiedNodes.Add(node);
            }
        }

        private long FindSpace(int x, int z)
        {
            for (int r = 1; r < 180; r++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r)
                            continue;
                        long node = Pack(x + dx, z + dz);
                        long cell = NodeToCell(node);
                        if (!occupiedNodes.Contains(node) && !IsBlocked(cell))
                            return node;
                    }
                }
            }
            return Pack(LandingX * Lanes + 1, LandingZ * Lanes + 1);
        }

        // Choose the closest lane on the street side. No path is allowed through the footprint.
        private static long DoorNode(ColonyFootprint lot)
        {
            int x = lot.EntranceX * Lanes + 1;
            int z = lot.EntranceZ * Lanes + 1;
            int nx = lot.FrontX != 0 ? x - lot.FrontX : Math.Clamp((int)Math.Round(lot.DoorX * Lanes) + 1, x - 1, x + 1);
            int nz = lot.FrontZ != 0 ? z - lot.FrontZ : Math.Clamp((int)Math.Round(lot.DoorZ * Lanes) + 1, z - 1, z + 1);
            return Pack(nx, nz);
        }

        private bool AtGoal(Walker walker, long node)
        {
            // Callers have already checked that the candidate cell is open.
            if (walker.EscapingDust)
                return true;
            if (walker.GoalSite != null)
                return node == walker.ApproachNode;
            long cell = NodeToCell(node);
            if (walker.Person.job == ColonyJob.Idle && walker.RestSite == null &&
                !(state.border.moving && state.border.civilian == walker.Person.id))
            {
                int distance = Heuristic(UnpackX(cell), UnpackZ(cell), UnpackX(walker.Goal), UnpackZ(walker.Goal));
                return distance >= 2 && distance <= 4 && cell != Landing && !entranceNodes.Contains(node);
            }
            return cell == walker.Goal && (cell != Landing || !entranceNodes.Contains(node));
        }

        private static bool WalkToPoint(ColonyPerson person, float x, float z, float travel)
        {
            float dx = x - person.x;
            float dz = z - person.z;
            float distance = (float)Math.Sqrt(dx * dx + dz * dz);
            if (distance <= travel)
            {
                person.x = x;
                person.z = z;
                return true;
            }
            person.x += dx * travel / distance;
            person.z += dz * travel / distance;
            return false;
        }

        private static bool ApproachDoor(Walker walker, ColonyBuilding site)
        {
            walker.Threshold = site;
            walker.Person.thresholdId = site.id;
            ColonyFootprint lot = site.Footprint;
            bool courier = IsCourier(walker.Person.job);
            float offset = courier ? 0.16f : -0.04f;
            float x = lot.DoorX + lot.FrontX * offset;
            float z = lot.DoorZ + lot.FrontZ * offset;
            float travel = walker.DistanceCredit / Lanes;
            walker.DistanceCredit = 0f;
            // Keep the resident visible crossing the threshold for one movement step.
            if (walker.Person.x != x || walker.Person.z != z)
            {
                bool reached = WalkToPoint(walker.Person, x, z, travel);
                return courier && reached;
            }
            if (!courier)
                walker.Person.insideBuildingId = site.id;
            return true;
        }

        private bool LeaveDoor(Walker walker, float seconds)
        {
            if (walker.Person.insideBuildingId != 0)
            {
                if (IsBlocked(walker.Cell) || !occupiedNodes.Add(walker.Node))
                    return false;
                walker.Person.insideBuildingId = 0;
                return true;
            }

            float x = (UnpackX(walker.Node) - 1) / (float)Lanes;
            float z = (UnpackZ(walker.Node) - 1) / (float)Lanes;
            float rate = WalkRate(walker.Person);
            if (WalkToPoint(walker.Person, x, z, GroundSpeed * rate * seconds))
            {
                ColonyFootprint lot = walker.Threshold.Footprint;
                ClearDoor(walker);
                // Leave the doorway clear even if two people are swapping destinations.
                long forward = Pack(UnpackX(walker.Node) + lot.FrontX, UnpackZ(walker.Node) + lot.FrontZ);
                if (!IsBlocked(NodeToCell(forward)) && !entranceNodes.Contains(forward) && occupiedNodes.Add(forward))
                    SetNode(walker, forward);
            }
            return true;
        }

        private static void ClearDoor(Walker walker)
        {
            if (walker.Threshold == null)
                return;
            SetNode(walker, DoorNode(walker.Threshold.Footprint));
            walker.Threshold = null;
            walker.Person.thresholdId = 0;
            walker.Person.insideBuildingId = 0;
            walker.AtAssignment = false;
            walker.Goal = InvalidKey;
            walker.Steps.Clear();
            walker.DistanceCredit = 0f;
        }

        private float WalkRate(ColonyPerson person)
        {
            float rate = 1f;
            if (IsCourier(person.job))
            {
                rate = state.WorkPercent / 100f;
                if (state.frontier.emergencyUntil > state.tick) rate *= 1.3f;
            }
            return person.dustRecovery > 0f ? rate * 0.5f : rate;
        }

        private bool Move(Walker walker, long goal, float seconds, out bool arrived, ColonyBuilding site = null)
        {
            arrived = site != null && walker.Person.insideBuildingId == site.id;
            if (arrived || (!walker.EscapingDust && !PrepareRoute(walker, goal, site)))
                return false;
            if (TryBoard(walker, seconds)) return true;

            float rate = WalkRate(walker.Person);

            float baseSpeed = (visits.TryGetValue(walker.Cell, out byte v) && v >= TrailThreshold) ? TrailSpeed : GroundSpeed;
            // Smooth slope slowdown (0.5x on slopes > 5 deg, smoothly blended so there are no abrupt jumps).
            float slopeMultiplier = GetSpeedMultiplier(walker.Person.x, walker.Person.z);
            walker.DistanceCredit += seconds * baseSpeed * rate * slopeMultiplier * Lanes;


            bool moved = false;
            while (true)
            {
                arrived = !IsBlocked(walker.Cell) && AtGoal(walker, walker.Node);
                if (arrived)
                    break;
                if (walker.DistanceCredit < 1f)
                    break;
                if (walker.Steps.Count == 0 || occupiedNodes.Contains(walker.Steps.Peek()) ||
                    IsTerrainOrBuildingBlocked(NodeToCell(walker.Steps.Peek())))
                {
                    if (!FindWalkablePath(walker))
                    {
                        walker.DistanceCredit = 0;
                        break;
                    }
                }
                long next = walker.Steps.Pop();
                occupiedNodes.Add(next);
                long nextCell = NodeToCell(next);
                if (nextCell != walker.Cell)
                    StepOn(nextCell);
                SetNode(walker, next);
                walker.DistanceCredit -= 1f;
                moved = true;
            }
            if (arrived && site != null)
            {
                arrived = ApproachDoor(walker, site);
                return true;
            }
            if (arrived)
                walker.DistanceCredit = 0;
            return moved;
        }

        // Long river runs use the existing coarse route in short sections so a single
        // lane search need not expand thousands of nodes around the full river bend.
        private static long WaterWaypoint(Walker walker)
        {
            if (walker.Person.job != ColonyJob.WaterCourier || walker.EscapingDust || walker.Route.Count < 15)
                return InvalidKey;
            int x = UnpackX(walker.Cell), z = UnpackZ(walker.Cell);
            int best = int.MaxValue, closest = 0;
            for (int i = walker.Route.Count - 1; i >= 0; i--)
            {
                long cell = walker.Route[i];
                int distance = Heuristic(x, z, UnpackX(cell), UnpackZ(cell));
                if (distance >= best) continue;
                closest = i;
                best = distance;
                if (best == 0) break;
            }
            return closest + 12 < walker.Route.Count - 1 ? walker.Route[closest + 12] : InvalidKey;
        }

        private bool FindWalkablePath(Walker walker)
        {
            walker.Steps.Clear();
            openHeap.Clear();
            cameFrom.Clear();
            gScore.Clear();

            long start = walker.Node;
            long waypoint = WaterWaypoint(walker);
            bool door = waypoint == InvalidKey && walker.GoalSite != null;
            // The door is a single lane. Wait for the crossing to finish before searching again.
            if (door && occupiedNodes.Contains(walker.ApproachNode))
                return false;
            long target = waypoint != InvalidKey ? waypoint : walker.Goal;
            int gx = door ? UnpackX(walker.ApproachNode) : UnpackX(target) * Lanes + 1;
            int gz = door ? UnpackZ(walker.ApproachNode) : UnpackZ(target) * Lanes + 1;

            cameFrom[start] = start;
            gScore[start] = 0;
            openHeap.Push(start, Heuristic(UnpackX(start), UnpackZ(start), gx, gz));

            int expanded = 0;
            while (openHeap.Count > 0 && expanded++ < MaxFineExpansions)
            {
                long node = openHeap.Pop().key;
                long cell = NodeToCell(node);
                if (!IsBlocked(cell) && ((waypoint != InvalidKey && cell == waypoint) || AtGoal(walker, node)))
                {
                    while (node != start)
                    {
                        walker.Steps.Push(node);
                        node = cameFrom[node];
                    }
                    return true;
                }

                int nx = UnpackX(node);
                int nz = UnpackZ(node);
                int nextG = gScore[node] + 1;

                QueueNode(Pack(nx - 1, nz), node, nextG, gx, gz);
                QueueNode(Pack(nx + 1, nz), node, nextG, gx, gz);
                QueueNode(Pack(nx, nz - 1), node, nextG, gx, gz);
                QueueNode(Pack(nx, nz + 1), node, nextG, gx, gz);
            }
            return false;
        }

        private void QueueNode(long next, long from, int nextG, int gx, int gz)
        {
            if (occupiedNodes.Contains(next))
                return;
            if (gScore.TryGetValue(next, out int oldG) && nextG >= oldG)
                return;
            long cell = NodeToCell(next);
            if (IsTerrainOrBuildingBlocked(cell) || EntersClosure(NodeToCell(from), cell))
                return;

            gScore[next] = nextG;
            cameFrom[next] = from;
            openHeap.Push(next, nextG + Heuristic(UnpackX(next), UnpackZ(next), gx, gz));
        }

        private void StepOn(long cell)
        {
            if (cell == Landing || IsBlocked(cell))
                return;
            byte v = visits.TryGetValue(cell, out byte current) ? current : (byte)0;
            if (v >= TrailThreshold)
                return;

            v++;
            visits[cell] = v;
            if (v == TrailThreshold)
                state.logistics.trails.Add(new ColonyTrail { x = UnpackX(cell), z = UnpackZ(cell) });
        }

        private bool PrepareRoute(Walker walker, long goal, ColonyBuilding site = null, bool anyBank = false,
            bool field = false)
        {
            if (site != null)
            {
                ColonyFootprint lot = site.Footprint;
                goal = Pack(lot.EntranceX, lot.EntranceZ);
                walker.ApproachNode = DoorNode(lot);
            }
            if (!anyBank && walker.Goal == goal && walker.GoalSite == site && walker.RouteRevision == routeRevision)
                return walker.HasRoute;

            walker.Goal = goal;
            walker.GoalSite = site;
            walker.RouteRevision = routeRevision;
            walker.Route.Clear();
            walker.Steps.Clear();
            walker.HasRoute = false;
            if (field ? !IsCombatCellOpen(UnpackX(goal), UnpackZ(goal)) : IsBlocked(goal))
                return false;

            openHeap.Clear();
            cameFrom.Clear();
            gScore.Clear();

            long start = walker.Cell;
            int gx = UnpackX(goal);
            int gz = UnpackZ(goal);
            cameFrom[start] = start;
            gScore[start] = 0;
            openHeap.Push(start, Heuristic(UnpackX(start), UnpackZ(start), gx, gz));

            int expanded = 0;
            while (openHeap.Count > 0 && expanded++ < MaxCoarseExpansions)
            {
                long current = openHeap.Pop().key;
                int cx = UnpackX(current);
                int cz = UnpackZ(current);
                if (current == goal || (anyBank && bankCells.Contains(current) && !IsBlocked(current)))
                {
                    walker.Goal = current;
                    while (current != start)
                    {
                        walker.Route.Add(current);
                        current = cameFrom[current];
                    }

                    walker.Route.Add(start);
                    walker.Route.Reverse();
                    walker.HasRoute = true;
                    return true;
                }

                int nextG = gScore[current] + 1;
                VisitCell(Pack(cx - 1, cz), current, nextG, gx, gz, field);
                VisitCell(Pack(cx + 1, cz), current, nextG, gx, gz, field);
                VisitCell(Pack(cx, cz - 1), current, nextG, gx, gz, field);
                VisitCell(Pack(cx, cz + 1), current, nextG, gx, gz, field);
            }

            return false;
        }

        private void VisitCell(long cell, long from, int nextG, int gx, int gz, bool field)
        {
            if (gScore.TryGetValue(cell, out int oldG) && nextG >= oldG)
                return;
            // Blockades divert ordinary deliveries. Field parties still have to reach the objective.
            if (IsTerrainOrBuildingBlocked(cell) || (field
                ? dustCells.Contains(cell) && !dustCells.Contains(from)
                : EntersClosure(from, cell)))
                return;

            gScore[cell] = nextG;
            cameFrom[cell] = from;
            openHeap.Push(cell, nextG + Heuristic(UnpackX(cell), UnpackZ(cell), gx, gz));
        }

        private bool IsTerrainOrBuildingBlocked(long cell)
        {
            int x = UnpackX(cell);
            int z = UnpackZ(cell);
            if (!IsInsidePlayable(x, z))
                return true;
            if (blockedCells.Contains(cell))
                return true;
            return terrain != null && terrain.IsCellImpassable(x, z);
        }

        private bool IsClosed(long cell) => raidBlockedCells.Contains(cell) || dustCells.Contains(cell);
        private bool IsBlocked(long cell) => IsTerrainOrBuildingBlocked(cell) || IsClosed(cell);
        private bool EntersClosure(long from, long to) =>
            (raidBlockedCells.Contains(to) && !raidBlockedCells.Contains(from)) ||
            (dustCells.Contains(to) && !dustCells.Contains(from));

        private static int Heuristic(int ax, int az, int bx, int bz) => Math.Abs(ax - bx) + Math.Abs(az - bz);
        private static long Pack(int x, int z) => ((long)z << 32) | (uint)x;
        private static int UnpackX(long key) => (int)(key & 0xFFFFFFFFL);
        private static int UnpackZ(long key) => (int)(key >> 32);
        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
        private static long NodeToCell(long node) => Pack(FloorDiv(UnpackX(node), Lanes), FloorDiv(UnpackZ(node), Lanes));
        private static long Index(ColonyBuilding building) => Pack(building.x, building.z);
    }
}
