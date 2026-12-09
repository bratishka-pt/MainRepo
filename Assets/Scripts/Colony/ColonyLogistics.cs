using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ColonyJob { Idle, Farm, Garrison, Courier }

    [Serializable]
    public sealed class ColonyPerson
    {
        public int id;
        public float x;
        public float z;
        public ColonyJob job;
        public int cargo;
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

    public sealed class ColonyLogistics
    {
        public const int LandingX = 50;
        public const int LandingZ = 51;
        public const int WarehouseCapacity = 150;

        private const int MapSize = ColonySimulation.MapSize;
        private const int CellCount = MapSize * MapSize;
        private const int Landing = LandingX + LandingZ * MapSize;
        private const int BagCapacity = 14;
        private const byte TrailThreshold = 3;
        private const float GroundSpeed = 2.7f;
        private const float TrailSpeed = 4.5f;
        private const float ArrivalTolerance = 0.0001f;
        private static readonly int[] LandingNeighbors = { Landing - 1, Landing + 1, Landing - MapSize, Landing + MapSize };

        private enum Delivery { Idle, CollectHarvest, ReturnToWarehouse, CollectRations, SupplyOutpost }

        private sealed class Walker
        {
            public ColonyPerson Person;
            public ColonyBuilding JobSite;
            public ColonyBuilding DeliverySite;
            public int Cell;
            public Delivery Delivery;
            public float Delay;
            public float DeliveryRetry;
            public int Goal = -1;
            public int RouteRevision = -1;
            public bool HasRoute;
            public int NextStep;
            public readonly List<int> Route = new List<int>();
        }

        private readonly ColonyState state;
        private readonly int startingPopulation;
        private readonly List<Walker> walkers = new List<Walker>();
        private readonly bool[] blocked = new bool[CellCount];
        private readonly byte[] visits = new byte[CellCount];
        private readonly int[] previous = new int[CellCount];
        private readonly int[] searchQueue = new int[CellCount];
        private int buildingCount = -1;
        private int routeRevision;
        private int nextPersonId;
        private int recoveredCargo;

        public ColonyLogistics(ColonyState state)
        {
            this.state = state;
            startingPopulation = state.population;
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
                if (building.kind == BuildingKind.Housing)
                    homes.Add(building);

                if (building.kind != BuildingKind.Farm && building.kind != BuildingKind.Outpost)
                    continue;

                ColonyJob job = building.kind == BuildingKind.Farm ? ColonyJob.Farm : ColonyJob.Garrison;
                for (int count = 0; count < building.assignedWorkers && slots.Count < state.population; count++)
                    slots.Add((job, building));
            }

            for (int index = 0; slots.Count < state.population; index++)
                slots.Add((ColonyJob.Idle, homes.Count == 0 ? null : homes[index % homes.Count]));

            // Reserve existing assignments before filling vacancies, so growth and new buildings
            // do not send established workers or a carrier with cargo back to the ship.
            var available = new List<Walker>(walkers);
            var assigned = new Walker[slots.Count];
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                int match = available.FindIndex(walker => walker.Person.job == job && walker.JobSite == site);
                if (match < 0)
                    continue;

                assigned[index] = available[match];
                available.RemoveAt(match);
            }

            walkers.Clear();
            state.logistics.people.Clear();
            for (int index = 0; index < slots.Count; index++)
            {
                var (job, site) = slots[index];
                Walker walker = assigned[index] ?? TakeWalker(available, homes);
                if (walker.Person.job != job || walker.JobSite != site)
                {
                    RecoverBag(walker);
                    walker.Person.job = job;
                    walker.JobSite = site;
                    walker.Delivery = Delivery.Idle;
                    walker.DeliverySite = null;
                    walker.DeliveryRetry = 0f;
                    walker.Goal = -1;
                }

                walkers.Add(walker);
                state.logistics.people.Add(walker.Person);
            }

            foreach (Walker walker in available)
                RecoverBag(walker);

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

            int id = ++nextPersonId;
            int spawn = id > startingPopulation && homes.Count > 0
                ? FindHousingEntrance(homes[(id - 1) % homes.Count]) : Landing;
            return new Walker
            {
                Person = new ColonyPerson { id = id, x = spawn % MapSize, z = spawn / MapSize },
                Cell = spawn,
                Delay = Math.Min(0.65f, id * 0.08f)
            };
        }

        private int FindHousingEntrance(ColonyBuilding housing)
        {
            int tile = Index(housing);
            if (housing.x > 0 && !blocked[tile - 1]) return tile - 1;
            if (housing.x < MapSize - 1 && !blocked[tile + 1]) return tile + 1;
            if (housing.z > 0 && !blocked[tile - MapSize]) return tile - MapSize;
            if (housing.z < MapSize - 1 && !blocked[tile + MapSize]) return tile + MapSize;
            return Landing;
        }

        public bool Advance(float seconds)
        {
            if (state.paused || state.ended || seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return false;

            string previousStatus = state.logistics.courierStatus;
            bool changed = false;
            if (recoveredCargo > 0 && state.food < WarehouseCapacity)
            {
                int stored = Math.Min(recoveredCargo, WarehouseCapacity - state.food);
                state.food += stored;
                recoveredCargo -= stored;
                changed = true;
            }

            foreach (Walker walker in walkers)
            {
                if (walker.Delay > 0f)
                {
                    walker.Delay -= seconds;
                    continue;
                }

                if (walker.Person.job == ColonyJob.Courier)
                    changed |= AdvanceCourier(walker, seconds);
                else
                    changed |= Move(walker, WorkDestination(walker), seconds, out _);
            }

            return changed || previousStatus != state.logistics.courierStatus;
        }

        private int WorkDestination(Walker walker)
        {
            if (walker.JobSite != null)
                return Index(walker.JobSite);

            int neighbor = LandingNeighbors[(walker.Person.id - 1) % LandingNeighbors.Length];
            return blocked[neighbor] ? Landing : neighbor;
        }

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

            int goal = walker.Delivery == Delivery.CollectHarvest || walker.Delivery == Delivery.SupplyOutpost
                ? Index(walker.DeliverySite) : Landing;
            if (!PrepareRoute(walker, goal))
            {
                // A new building can cut off a route. Keep the bag and return to the depot.
                walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                walker.Delay = 0.5f;
                state.logistics.courierStatus = "Носильщик не нашёл проход к цели.";
                return false;
            }

            bool changed = Move(walker, goal, seconds, out bool arrived);
            return arrived ? FinishLeg(walker) || changed : changed;
        }

        private bool ChooseDelivery(Walker walker)
        {
            if (walker.Person.cargo > 0)
            {
                walker.Delivery = Delivery.ReturnToWarehouse;
                state.logistics.courierStatus = "Носильщик возвращает груз на склад.";
                return true;
            }

            int remainingRations = state.garrisonRationLimit;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind != BuildingKind.Outpost)
                    continue;

                int portion = Math.Min(remainingRations, building.assignedWorkers);
                remainingRations -= portion;
                if (AvailableWarehouseFood() <= 0 || building.foodStock >= portion ||
                    !PrepareRoute(walker, Index(building)))
                    continue;

                walker.DeliverySite = building;
                walker.Delivery = Delivery.CollectRations;
                state.logistics.courierStatus = "Носильщик идёт на склад за пайками.";
                return true;
            }

            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind != BuildingKind.Farm || building.foodStock <= 0 ||
                    state.food >= WarehouseCapacity || !PrepareRoute(walker, Index(building)))
                    continue;

                walker.DeliverySite = building;
                walker.Delivery = Delivery.CollectHarvest;
                state.logistics.courierStatus = "Носильщик идёт на ферму за урожаем.";
                return true;
            }

            return false;
        }

        private bool FinishLeg(Walker walker)
        {
            int amount;
            switch (walker.Delivery)
            {
                case Delivery.CollectHarvest:
                    amount = Math.Min(BagCapacity, Math.Min(walker.DeliverySite.foodStock, WarehouseCapacity - state.food));
                    walker.DeliverySite.foodStock -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = amount > 0 ? "Носильщик несёт урожай на склад." : "Носильщик ждёт места на складе.";
                    return amount > 0;
                case Delivery.ReturnToWarehouse:
                    amount = Math.Min(walker.Person.cargo, WarehouseCapacity - state.food);
                    walker.Person.cargo -= amount;
                    state.food += amount;
                    walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    if (walker.Person.cargo > 0)
                        state.logistics.courierStatus = "Носильщик ждёт места на складе.";
                    else
                        state.logistics.courierStatus = "Груз принят на складе.";
                    return amount > 0;
                case Delivery.CollectRations:
                    amount = Math.Min(BagCapacity, Math.Min(AvailableWarehouseFood(), MissingRations(walker.DeliverySite)));
                    state.food -= amount;
                    walker.Person.cargo = amount;
                    walker.Delivery = amount > 0 ? Delivery.SupplyOutpost : Delivery.Idle;
                    if (amount > 0)
                        state.logistics.courierStatus = "Носильщик несёт пайки на блокпост.";
                    return amount > 0;
                case Delivery.SupplyOutpost:
                    amount = Math.Min(walker.Person.cargo, MissingRations(walker.DeliverySite));
                    walker.Person.cargo -= amount;
                    walker.DeliverySite.foodStock += amount;
                    walker.Delivery = walker.Person.cargo > 0 ? Delivery.ReturnToWarehouse : Delivery.Idle;
                    state.logistics.courierStatus = walker.Person.cargo > 0
                        ? "Носильщик возвращает лишние пайки на склад." : "Пайки доставлены на блокпост.";
                    return amount > 0;
                default:
                    return false;
            }
        }

        private int AvailableWarehouseFood()
        {
            int cityReserve = Math.Min(state.cityRations, state.population);
            return Math.Max(0, state.food - cityReserve);
        }

        private int MissingRations(ColonyBuilding destination)
        {
            int remainingRations = state.garrisonRationLimit;
            foreach (ColonyBuilding building in state.buildings)
            {
                if (building.kind != BuildingKind.Outpost)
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

        private void RefreshObstacles()
        {
            if (buildingCount == state.buildings.Count)
                return;

            buildingCount = state.buildings.Count;
            routeRevision++;
            Array.Clear(blocked, 0, blocked.Length);
            foreach (ColonyBuilding building in state.buildings)
                blocked[Index(building)] = building.kind != BuildingKind.Road;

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

        private bool Move(Walker walker, int goal, float seconds, out bool arrived)
        {
            arrived = false;
            if (!PrepareRoute(walker, goal))
                return false;

            bool moved = false;
            while (seconds > 0f && walker.NextStep < walker.Route.Count)
            {
                int next = walker.Route[walker.NextStep];
                float x = next % MapSize;
                float z = next / MapSize;
                float dx = x - walker.Person.x;
                float dz = z - walker.Person.z;
                float distance = (float)Math.Sqrt(dx * dx + dz * dz);
                float speed = visits[next] >= TrailThreshold ? TrailSpeed : GroundSpeed;
                moved |= distance > ArrivalTolerance;
                if (distance > seconds * speed + ArrivalTolerance)
                {
                    walker.Person.x += dx * seconds * speed / distance;
                    walker.Person.z += dz * seconds * speed / distance;
                    return true;
                }

                walker.Person.x = x;
                walker.Person.z = z;
                seconds -= distance / speed;
                if (walker.Cell != next)
                    StepOn(next);
                walker.Cell = next;
                walker.NextStep++;
            }

            arrived = walker.NextStep == walker.Route.Count;
            return moved;
        }

        private void StepOn(int cell)
        {
            if (cell == Landing || blocked[cell] || visits[cell] >= TrailThreshold)
                return;

            visits[cell]++;
            if (visits[cell] == TrailThreshold)
                state.logistics.trails.Add(new ColonyTrail { x = cell % MapSize, z = cell / MapSize });
        }

        private bool PrepareRoute(Walker walker, int goal)
        {
            if (walker.Goal == goal && walker.RouteRevision == routeRevision)
                return walker.HasRoute;

            walker.Goal = goal;
            walker.RouteRevision = routeRevision;
            walker.Route.Clear();
            walker.NextStep = 0;
            walker.HasRoute = false;
            int start = walker.Cell;
            Array.Fill(previous, -1);
            int head = 0;
            int count = 1;
            searchQueue[0] = start;
            previous[start] = start;
            while (head < count)
            {
                int current = searchQueue[head++];
                if (Reached(current, goal))
                {
                    while (current != start)
                    {
                        walker.Route.Add(current);
                        current = previous[current];
                    }

                    // Finish any interrupted step back on the last traversed cell before pivoting.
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

        private bool Reached(int cell, int goal)
        {
            if (!blocked[goal])
                return cell == goal;

            return Math.Abs(cell % MapSize - goal % MapSize) + Math.Abs(cell / MapSize - goal / MapSize) == 1;
        }

        private void Visit(int cell, int from, ref int count)
        {
            if (blocked[cell] || previous[cell] >= 0)
                return;

            previous[cell] = from;
            searchQueue[count++] = cell;
        }

        private static int Index(ColonyBuilding building) => building.x + building.z * MapSize;
    }
}
