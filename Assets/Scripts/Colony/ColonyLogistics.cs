using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyJob { Idle, Farm, Garrison, Courier, Builder, Processor }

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
    }

    [Serializable]
    public sealed class ColonyWalkerSnapshot
    {
        public int personId;
        public int jobSiteId;
        public int restSiteId;
        public int deliverySiteId;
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
    public sealed class ColonyLogisticsSnapshot
    {
        public int nextPersonId;
        public int recoveredCargo;
        public int completedRestVisits;
        public List<ColonyPerson> returningResidents = new List<ColonyPerson>();
        public List<ColonyWalkerSnapshot> walkers = new List<ColonyWalkerSnapshot>();
        public List<ColonyVisitEntry> visits = new List<ColonyVisitEntry>();
    }

    public sealed class ColonyLogistics
    {
        public const int LandingX = 50;
        public const int LandingZ = 51;

        private const int DefaultMapSize = ColonySimulation.MapSize;
        private const int BagCapacity = 14;
        private const int ExpandedBagCapacity = 20;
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

        private enum Delivery { Idle, CollectHarvest, ReturnToWarehouse, CollectRations, SupplyOutpost }
        private enum Deployment { None, Sortie, Battle }

        private sealed class Walker
        {
            public ColonyPerson Person;
            public ColonyBuilding JobSite;
            public ColonyBuilding RestSite;
            public ColonyBuilding DeliverySite;
            public long Cell;
            public Delivery Delivery;
            public float Delay;
            public float DeliveryRetry;
            public float RestTime;
            public long Goal = InvalidKey;
            public ColonyBuilding GoalSite;
            public int RouteRevision = -1;
            public bool HasRoute;
            public bool AtAssignment;
            public bool Rationed;
            public bool ReturningFromRest;
            public int LastGuardRestTick = -1;
            public Deployment Deployment;
            public long Node;
            public float DistanceCredit;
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
        // Residents spent on housing keep their identity when food allows their return.
        private readonly Queue<ColonyPerson> returningResidents = new Queue<ColonyPerson>();
        private readonly List<Walker> walkers = new List<Walker>();

        private readonly HashSet<long> blockedCells = new HashSet<long>();
        private readonly HashSet<long> raidBlockedCells = new HashSet<long>();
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
            startingPopulation = state.population;
        }

        internal void NotifyTerrainChanged()
        {
            routeRevision++;
        }

        internal float GetSpeedMultiplier(float cellX, float cellZ) =>
            terrain != null ? terrain.GetSlopeSpeedMultiplier(cellX, cellZ) : 1f;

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
                completedRestVisits = completedRestVisits
            };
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
                    delivery = (int)w.Delivery,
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
            buildingCount = -1;
            routeRevision++;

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
                    returningResidents.Enqueue(p);
            }

            if (snap.visits != null)
            {
                foreach (ColonyVisitEntry entry in snap.visits)
                    visits[Pack(entry.x, entry.z)] = (byte)Math.Clamp(entry.count, 0, 255);
            }

            var buildingsById = new Dictionary<int, ColonyBuilding>();
            foreach (ColonyBuilding b in state.buildings)
                buildingsById[b.id] = b;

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
                    buildingsById.TryGetValue(ws.restSiteId, out ColonyBuilding restSite);
                    buildingsById.TryGetValue(ws.deliverySiteId, out ColonyBuilding deliverySite);
                    int cx = (int)Math.Round(person.x);
                    int cz = (int)Math.Round(person.z);
                    walkers.Add(new Walker
                    {
                        Person = person,
                        JobSite = jobSite,
                        RestSite = restSite,
                        DeliverySite = deliverySite,
                        Cell = Pack(cx, cz),
                        Delivery = (Delivery)ws.delivery,
                        Delay = ws.delay,
                        DeliveryRetry = ws.deliveryRetry,
                        RestTime = ws.restTime,
                        AtAssignment = ws.atAssignment,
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

        public void Reassign()
        {
            RefreshObstacles();
            var slots = new List<(ColonyJob job, ColonyBuilding site)>(state.population);
            if (state.courierWorkers > 0 && state.population > 0)
                slots.Add((ColonyJob.Courier, null));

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
                    default: continue;
                }
                int deployed = job == ColonyJob.Garrison ? DeployedAt(building) : 0;
                for (int count = deployed; count < building.assignedWorkers; count++)
                    slots.Add((job, building));
            }

            for (int index = 0; index < state.freeColonists; index++)
                slots.Add((ColonyJob.Idle, homes.Count == 0 ? null : homes[index % homes.Count]));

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
                    walker.Delivery = Delivery.Idle;
                    walker.DeliverySite = null;
                    walker.DeliveryRetry = 0f;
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
                    x = UnpackX(spawn),
                    z = UnpackZ(spawn)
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
                return "Склад корабля";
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
                else if (walker.Person.job == ColonyJob.Courier)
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

            return changed || previousStatus != state.logistics.courierStatus;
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
                            (walker.Person.job == ColonyJob.Farm || walker.Person.job == ColonyJob.Processor);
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

        private long WorkDestination(Walker walker)
        {
            if (walker.JobSite != null)
                return Index(walker.JobSite);

            long neighbor = LandingNeighbors[(walker.Person.id - 1) % LandingNeighbors.Length];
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
                    walker.Cell = Pack((int)Math.Round(fighter.x), (int)Math.Round(fighter.z));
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
            walker.Goal = InvalidKey;
            walker.Delay = 0f;
        }

        internal bool IsCombatCellOpen(int x, int z) =>
            IsInsidePlayable(x, z) && !IsBlocked(Pack(x, z));

        private bool AdvanceCourier(Walker walker, float seconds)
        {
            walker.DeliveryRetry -= seconds;
            if (walker.Delivery == Delivery.Idle && (walker.DeliveryRetry > 0f || !ChooseDelivery(walker)))
            {
                if (walker.DeliveryRetry <= 0f)
                {
                    walker.DeliveryRetry = 0.5f;
                    state.logistics.courierStatus = "Носильщик ждёт доступного груза.";
                }

                return Move(walker, Landing, seconds, out _);
            }

            ColonyBuilding site = walker.Delivery == Delivery.CollectHarvest || walker.Delivery == Delivery.SupplyOutpost
                ? walker.DeliverySite : null;
            long goal = site != null ? Index(site) : Landing;
            if (!PrepareRoute(walker, goal, site))
            {
                walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                walker.Delay = 0.5f;
                state.logistics.courierStatus = state.raidArea.IsClosed
                    ? "Носильщик не нашёл обход перекрытого участка."
                    : "Носильщик не нашёл проход к цели.";
                return false;
            }

            bool changed = Move(walker, goal, seconds, out bool arrived, site);
            return arrived ? FinishLeg(walker) || changed : changed;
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
                    amount = walker.Person.cargo;
                    walker.Person.cargo = 0;
                    state.food += amount;
                    walker.Delivery = Delivery.Idle;
                    state.logistics.courierStatus = "Брикеты приняты на складе.";
                    return amount > 0;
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
                default:
                    return false;
            }
        }

        internal int FoodInTransit
        {
            get
            {
                int total = recoveredCargo;
                foreach (Walker walker in walkers)
                    total += walker.Person.cargo;
                return total;
            }
        }

        internal int ConsumeFood(int demand)
        {
            Take(ref state.food, ref demand);
            foreach (ColonyBuilding building in state.buildings)
                if (building.kind == BuildingKind.Farm)
                    Take(ref building.foodStock, ref demand);
            Take(ref recoveredCargo, ref demand);
            foreach (Walker walker in walkers)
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
            recoveredCargo += walker.Person.cargo;
            walker.Person.cargo = 0;
        }

        internal void ReleaseSite(ColonyBuilding site)
        {
            foreach (Walker walker in walkers)
            {
                if (walker.RestSite == site)
                    EndRest(walker);
                if (walker.DeliverySite == site)
                {
                    walker.DeliverySite = null;
                    walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    walker.DeliveryRetry = 0f;
                }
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
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind == BuildingKind.Road && building.IsComplete)
                    continue;
                ColonyFootprint footprint = building.Footprint;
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
                if (!building.IsComplete || building.assignedWorkers == 0 ||
                    (building.kind != BuildingKind.Farm && building.kind != BuildingKind.Outpost) ||
                    !PrepareRoute(survey, Index(building), building) || survey.Route.Count < 2)
                    continue;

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

        internal void RefreshRaidObstacles()
        {
            raidBlockedCells.Clear();
            if (state.raidArea.IsClosed)
            {
                foreach (ColonyTrail tile in state.raidArea.tiles)
                    raidBlockedCells.Add(Pack(tile.x, tile.z));

                foreach (Walker walker in walkers)
                {
                    if (walker.Person.job != ColonyJob.Courier)
                        continue;

                    foreach (long step in walker.Steps)
                    {
                        if (!raidBlockedCells.Contains(NodeToCell(step)))
                            continue;

                        state.logistics.courierStatus = "Носильщик ищет обход перекрытого участка.";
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
                if (walker.Deployment != Deployment.None)
                    continue;
                int x = (int)Math.Round(walker.Person.x * Lanes) + 1;
                int z = (int)Math.Round(walker.Person.z * Lanes) + 1;
                long node = Pack(x, z);
                if (occupiedNodes.Contains(node) || IsTerrainOrBuildingBlocked(NodeToCell(node)))
                {
                    node = FindSpace(x, z);
                    walker.Goal = InvalidKey;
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

        private static bool AtGoal(Walker walker, long cell)
        {
            int cx = UnpackX(cell);
            int cz = UnpackZ(cell);
            if (walker.Person.job == ColonyJob.Idle && walker.RestSite == null)
            {
                int gx = UnpackX(walker.Goal);
                int gz = UnpackZ(walker.Goal);
                int distance = Math.Abs(cx - gx) + Math.Abs(cz - gz);
                return distance >= 2 && distance <= 4 && cell != Landing;
            }
            return walker.GoalSite == null ? cell == walker.Goal :
                walker.GoalSite.Footprint.HasEntranceAt(cx, cz);
        }

        private bool Move(Walker walker, long goal, float seconds, out bool arrived, ColonyBuilding site = null)
        {
            arrived = false;
            if (!PrepareRoute(walker, goal, site))
                return false;

            float rate = walker.Person.job == ColonyJob.Courier ? state.WorkPercent / 100f : 1f;
            float baseSpeed = (visits.TryGetValue(walker.Cell, out byte v) && v >= TrailThreshold) ? TrailSpeed : GroundSpeed;
            // Smooth slope slowdown (0.5x on slopes > 5 deg, smoothly blended so there are no abrupt jumps).
            float slopeMultiplier = GetSpeedMultiplier(walker.Person.x, walker.Person.z);
            walker.DistanceCredit += seconds * baseSpeed * rate * slopeMultiplier * Lanes;

            bool moved = false;
            while (true)
            {
                arrived = !IsBlocked(walker.Cell) && AtGoal(walker, walker.Cell);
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
            if (arrived)
                walker.DistanceCredit = 0;
            return moved;
        }

        private bool FindWalkablePath(Walker walker)
        {
            walker.Steps.Clear();
            openHeap.Clear();
            cameFrom.Clear();
            gScore.Clear();

            long start = walker.Node;
            int gx = UnpackX(walker.Goal) * Lanes + 1;
            int gz = UnpackZ(walker.Goal) * Lanes + 1;

            cameFrom[start] = start;
            gScore[start] = 0;
            openHeap.Push(start, Heuristic(UnpackX(start), UnpackZ(start), gx, gz));

            int expanded = 0;
            while (openHeap.Count > 0 && expanded++ < MaxFineExpansions)
            {
                long node = openHeap.Pop().key;
                long cell = NodeToCell(node);
                if (!IsBlocked(cell) && AtGoal(walker, cell))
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
                bool fromRaid = raidBlockedCells.Contains(cell);

                QueueNode(Pack(nx - 1, nz), node, nextG, gx, gz, fromRaid);
                QueueNode(Pack(nx + 1, nz), node, nextG, gx, gz, fromRaid);
                QueueNode(Pack(nx, nz - 1), node, nextG, gx, gz, fromRaid);
                QueueNode(Pack(nx, nz + 1), node, nextG, gx, gz, fromRaid);
            }
            return false;
        }

        private void QueueNode(long next, long from, int nextG, int gx, int gz, bool fromRaid)
        {
            if (occupiedNodes.Contains(next))
                return;
            if (gScore.TryGetValue(next, out int oldG) && nextG >= oldG)
                return;
            long cell = NodeToCell(next);
            if (IsTerrainOrBuildingBlocked(cell) || (raidBlockedCells.Contains(cell) && !fromRaid))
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

        private bool PrepareRoute(Walker walker, long goal, ColonyBuilding site = null)
        {
            if (walker.Goal == goal && walker.GoalSite == site && walker.RouteRevision == routeRevision)
                return walker.HasRoute;

            walker.Goal = goal;
            walker.GoalSite = site;
            walker.RouteRevision = routeRevision;
            walker.Route.Clear();
            walker.Steps.Clear();
            walker.HasRoute = false;

            openHeap.Clear();
            cameFrom.Clear();
            gScore.Clear();

            long start = walker.Cell;
            int gx = UnpackX(goal);
            int gz = UnpackZ(goal);
            cameFrom[start] = start;
            gScore[start] = 0;
            openHeap.Push(start, Heuristic(UnpackX(start), UnpackZ(start), gx, gz));

            ColonyFootprint footprint = site != null ? site.Footprint : default;
            int expanded = 0;
            while (openHeap.Count > 0 && expanded++ < MaxCoarseExpansions)
            {
                long current = openHeap.Pop().key;
                int cx = UnpackX(current);
                int cz = UnpackZ(current);
                if (!IsBlocked(current) && (site == null ? current == goal : footprint.HasEntranceAt(cx, cz)))
                {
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
                bool fromRaid = raidBlockedCells.Contains(current);
                VisitCell(Pack(cx - 1, cz), current, nextG, gx, gz, fromRaid);
                VisitCell(Pack(cx + 1, cz), current, nextG, gx, gz, fromRaid);
                VisitCell(Pack(cx, cz - 1), current, nextG, gx, gz, fromRaid);
                VisitCell(Pack(cx, cz + 1), current, nextG, gx, gz, fromRaid);
            }

            return false;
        }

        private void VisitCell(long cell, long from, int nextG, int gx, int gz, bool fromRaid)
        {
            if (gScore.TryGetValue(cell, out int oldG) && nextG >= oldG)
                return;
            if (IsTerrainOrBuildingBlocked(cell) || (raidBlockedCells.Contains(cell) && !fromRaid))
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

        private bool IsBlocked(long cell) => IsTerrainOrBuildingBlocked(cell) || raidBlockedCells.Contains(cell);

        private static int Heuristic(int ax, int az, int bx, int bz) => Math.Abs(ax - bx) + Math.Abs(az - bz);
        private static long Pack(int x, int z) => ((long)z << 32) | (uint)x;
        private static int UnpackX(long key) => (int)(key & 0xFFFFFFFFL);
        private static int UnpackZ(long key) => (int)(key >> 32);
        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
        private static long NodeToCell(long node) => Pack(FloorDiv(UnpackX(node), Lanes), FloorDiv(UnpackZ(node), Lanes));
        private static long Index(ColonyBuilding building) => Pack(building.x, building.z);
    }
}
