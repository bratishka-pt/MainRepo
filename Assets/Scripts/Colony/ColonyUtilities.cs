using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public sealed partial class ColonySimulation
    {
        private bool gridDirty = true;
        private int gridStamp;
        private readonly List<ColonyBuilding> networkSites = new List<ColonyBuilding>();
        private readonly Dictionary<int, List<CityLine>> graph = new Dictionary<int, List<CityLine>>();
        private readonly Dictionary<int, int> availableSupply = new Dictionary<int, int>();
        private readonly Dictionary<int, CityLine> priorLine = new Dictionary<int, CityLine>();
        private readonly Queue<int> frontier = new Queue<int>();

        private bool ChangeNetwork(ColonyCommand cmd, out string error)
        {
            CityState city = State.city;
            if (cmd.kind == CommandKind.LayLine)
            {
                LineQuote quote = CityGrid.Quote(State, terrain, cmd.buildingId, cmd.targetId, cmd.value, cmd.buried);
                if (quote.error != null) return Reject(quote.error, out error);
                if (quote.line.cost != cmd.quotedCost || quote.signature != cmd.pathSignature)
                    return Reject("Маршрут или риск изменился. Укажите конечную точку ещё раз.", out error);
                CityLine line = quote.line;
                line.id = ++city.nextId;
                State.materials -= line.cost;
                State.today.materialsOut += line.cost;
                city.lines.Add(line);
                State.eventText = $"{CityGrid.Names[cmd.value]} · участок №{line.id} в очереди на монтаж.";
            }
            else if (cmd.kind == CommandKind.SetPriority)
            {
                ColonyBuilding b = CityGrid.Site(State, cmd.buildingId);
                if (b == null) return Reject("Здание недоступно.", out error);
                b.priority = cmd.value == 1;
            }
            else
            {
                CityLine line = city.lines.Find(l => l.id == cmd.targetId);
                if (line == null) return Reject("Этой линии больше нет.", out error);
                if (cmd.kind == CommandKind.RemoveLine)
                {
                    if (cmd.quotedCost != (line.started ? 0 : line.cost))
                        return Reject("Монтаж уже начался. Проверьте сумму возврата.", out error);
                    Dismantle(line);
                }
                else if (cmd.kind == CommandKind.SetExpress)
                {
                    if (!line.Vehicle || cmd.value < 0 || cmd.value > 1)
                        return Reject("Экспресс доступен только на транспортном маршруте.", out error);
                    line.express = cmd.value == 1;
                }
                else if (cmd.kind == CommandKind.SetCargoRule)
                {
                    if (line.kind != ServiceKind.Freight || cmd.value < 0 || cmd.value >= CityLine.CargoRules.Length)
                        return Reject("Выберите грузовой маршрут и допустимый вид груза.", out error);
                    line.cargoRule = cmd.value;
                }
                else if (cmd.kind == CommandKind.SwitchLine) line.disabled = cmd.value != 0;
                else if (cmd.kind == CommandKind.MaintainLine)
                {
                    if (line.wear <= 0 || State.materials < 1 || city.crew == 0)
                        return Reject("Для ремонта нужны износ, техник на месте и 1 стройматериал.", out error);
                    State.materials--;
                    State.today.materialsOut++;
                    line.wear = 0;
                }
                else return Reject("Неизвестная команда сети.", out error);
            }
            gridDirty = true;
            return Accept(out error);
        }

        private void Dismantle(CityLine line)
        {
            logistics.UnloadLine(line);
            if (!line.started)
            {
                logistics.ReceiveShipment(ColonyCargo.Materials, line.cost);
                State.today.materialsIn += line.cost;
            }
            State.city.lines.Remove(line);
            gridDirty = true;
        }

        private void RemoveConnections(int id)
        {
            foreach (CityLine l in State.city.lines.FindAll(e => e.from == id || e.to == id)) Dismantle(l);
        }

        private bool InstallLines(float dt)
        {
            int crews = State.city.crew;
            if (crews <= 0) return false;
            bool changed = false;
            foreach (CityLine l in State.city.lines)
            {
                if (crews <= 0) break;
                if (l.work <= 0 || l.fault != LineFault.Installing || l.disabled) continue;
                if (!l.started)
                {
                    l.started = true;
                    if (l.buried)
                    {
                        // Keep clouds local to the individual stretches of trench.
                        var cuts = new SoilSurvey();
                        for (int first = 0; first < l.cells.Length; first += 8)
                        {
                            cuts.Clear();
                            for (int i = first; i < Math.Min(first + 8, l.cells.Length); i += 2)
                                cuts.Sample(State.soil, terrain, l.cells[i], l.cells[i + 1], 0.30f);
                            ReleaseDust(cuts);
                        }
                        RefreshPlannedCuts();
                        gridDirty = true;
                    }
                }
                l.work = Math.Max(0, l.work - dt * State.WorkPercent / 100f);
                crews--;
                changed = true;
                if (l.work <= 0)
                {
                    gridDirty = true;
                    State.eventText = $"{CityGrid.Names[(int)l.kind]} · участок №{l.id} смонтирован.";
                }
            }
            return changed;
        }

        private LineFault Condition(CityLine l)
        {
            if (l.disabled) return LineFault.Disabled;
            if (l.wear >= 100) return LineFault.Worn;
            bool road = l.Vehicle || l.kind == ServiceKind.Refuse;
            for (int i = 0; i < l.cells.Length; i += 2)
            {
                int x = l.cells[i], z = l.cells[i + 1];
                if (!CityGrid.Passable(terrain, x, z)) return LineFault.Terrain;
                if (road && logistics.Flooded(x, z)) return LineFault.Flood;
                if ((l.work > 0 || road) && State.raidArea.IsClosed && State.raidArea.Contains(x, z))
                    return LineFault.Closure;
                if ((road || l.work > 0) && State.soil.DustAt(x, z)) return LineFault.Dust;
            }
            return l.work > 0 ? LineFault.Installing : LineFault.None;
        }

        private static int Rank(ColonyBuilding site) => site.priority ? 0 :
            CityGrid.Plant(site.kind) ? 1 : site.kind == BuildingKind.Hospital ? 2 :
            site.kind == BuildingKind.Housing ? 4 : 3;

        private void RefreshGrid(bool tick)
        {
            CityState city = State.city;
            int stamp = logistics.FieldRevision;
            unchecked
            {
                foreach (ColonyBuilding b in State.buildings)
                    stamp = stamp * 37 + b.industryWorkersPresent * 7 + (b.IsComplete ? b.id : 0) + b.residents * 71;
                stamp = stamp * 37 + State.population;
                stamp = stamp * 37 + State.tick;
            }
            if (!tick && !gridDirty && stamp == gridStamp) return;
            gridStamp = stamp;
            gridDirty = false;
            city.ship.residents = State.landingResidents;
            networkSites.Clear();
            networkSites.Add(city.ship);
            city.crew = 0;
            foreach (ColonyBuilding b in State.buildings)
            {
                if (!b.IsComplete || b.kind == BuildingKind.Road) continue;
                networkSites.Add(b);
                if (b.kind == BuildingKind.WindGenerator || b.kind == BuildingKind.Workshop || CityGrid.Plant(b.kind))
                    city.crew += b.industryWorkersPresent;
            }
            networkSites.Sort((a,b) => Rank(a) == Rank(b) ? a.id.CompareTo(b.id) : Rank(a).CompareTo(Rank(b)));
            foreach (ColonyBuilding b in networkSites) b.services = b.demandMask = b.connectionMask = 0;
            Array.Clear(city.output, 0, 9);
            Array.Clear(city.needs, 0, 9);
            Array.Clear(city.served, 0, 9);
            city.repairsDue = 0;
            bool daily = tick && State.tick % TicksPerDay == 0;
            if (daily) city.maintenance = 0;
            foreach (CityLine l in city.lines)
            {
                if (daily && l.work == 0 && !l.disabled && l.wear < 100)
                {
                    l.wear = Math.Min(100, l.wear + l.DailyWear);
                    if (l.wear >= 100 && State.materials > 0 && city.crew > 0)
                    {
                        State.materials--;
                        State.today.materialsOut++;
                        city.maintenance++;
                        l.wear = 0;
                    }
                }
                if (l.wear >= 100) city.repairsDue++;
                l.load = 0;
                l.fault = Condition(l);
                var a = CityGrid.Site(State, l.from);
                var b = CityGrid.Site(State, l.to);
                if (a == null || b == null) { l.fault = LineFault.Terrain; continue; }
                a.connectionMask |= 1 << (int)l.kind;
                b.connectionMask |= 1 << (int)l.kind;
            }
            for (int k = 0; k < 9; k++) Allocate((ServiceKind)k);
            if (tick) ConsumeServices();
            if (city.lines.Count > 0)
                foreach (CityLine l in city.lines)
                    if (l.Vehicle && !l.Running && l.riders > 0) logistics.UnloadLine(l);
        }

        private static bool Demands(ColonyBuilding b, ServiceKind k)
        {
            BuildingKind kind = b.kind;
            bool home = kind == BuildingKind.Housing && b.residents > 0;
            bool clinic = kind == BuildingKind.Hospital;
            bool quarters = home || clinic || kind == BuildingKind.Outpost || kind == BuildingKind.Recreation;
            switch (k)
            {
                case ServiceKind.Power: return CityGrid.Plant(kind) || CargoStock.Factory(kind) || ColonyDevelopment.IsFactory(kind) ||
                        home || clinic || kind == BuildingKind.DesignOffice || kind == BuildingKind.BrickFactory;
                case ServiceKind.Water: return home || clinic || kind == BuildingKind.Preserve || kind == BuildingKind.Farm ||
                        kind == BuildingKind.HeatingPlant || kind == BuildingKind.Quarry;
                case ServiceKind.Sewer: return home || clinic || b.effluent > 0 || kind == BuildingKind.Quarry ||
                        CargoStock.Factory(kind) || ColonyDevelopment.IsFactory(kind);
                case ServiceKind.Heat: return quarters;
                case ServiceKind.Air: return quarters || kind == BuildingKind.DesignOffice || ColonyDevelopment.IsFactory(kind);
                case ServiceKind.Comms: return home || kind == BuildingKind.DesignOffice || kind == BuildingKind.Outpost;
                case ServiceKind.Refuse: return home || clinic || CargoStock.Factory(kind) || ColonyDevelopment.IsFactory(kind) ||
                        kind == BuildingKind.BrickFactory || b.refuse > 0;
                default: return false;
            }
        }

        private static int Supply(ColonyBuilding b, ServiceKind k)
        {
            if (b.kind != CityGrid.Sources[(int)k] || b.industryWorkersPresent == 0) return 0;
            if (k == ServiceKind.Power) return ColonyDevelopment.PowerPerGenerator;
            if (!b.Served(ServiceKind.Power) || (k == ServiceKind.Heat && !b.Served(ServiceKind.Water))) return 0;
            return CityGrid.Vehicle(k) ? 3 + b.wearCycles : k == ServiceKind.Comms ? 12 : 7;
        }

        private void Allocate(ServiceKind kind)
        {
            CityState city = State.city;
            int k = (int)kind;
            graph.Clear();
            availableSupply.Clear();
            foreach (CityLine l in city.lines)
            {
                if (l.kind != kind || l.fault != LineFault.None) continue;
                if (!graph.ContainsKey(l.from)) graph[l.from] = new List<CityLine>();
                if (!graph.ContainsKey(l.to)) graph[l.to] = new List<CityLine>();
                graph[l.from].Add(l);
                graph[l.to].Add(l);
            }
            foreach (ColonyBuilding b in networkSites)
            {
                int supply = Supply(b, kind);
                if (supply > 0) { availableSupply[b.id] = supply; city.output[k] += supply; }
            }
            if (CityGrid.Vehicle(kind))
            {
                // A depot can serve up to three connected stretches of each route type.
                // Grow out from each depot, never through an unstaffed stretch.
                var covered = new HashSet<int>();
                foreach (var source in availableSupply)
                {
                    int vehicles = source.Value;
                    frontier.Clear();
                    frontier.Enqueue(source.Key);
                    while (frontier.Count > 0 && vehicles > 0)
                    {
                        int id = frontier.Dequeue();
                        if (!graph.TryGetValue(id, out var adjacent)) continue;
                        foreach (CityLine edge in adjacent)
                        {
                            if (!covered.Add(edge.id)) continue;
                            frontier.Enqueue(edge.from == id ? edge.to : edge.from);
                            if (--vehicles == 0) break;
                        }
                    }
                }
                foreach (CityLine l in city.lines)
                {
                    if (l.kind != kind) continue;
                    city.needs[k]++;
                    if (covered.Contains(l.id)) city.served[k]++;
                    else if (l.fault == LineFault.None) l.fault = LineFault.Depot;
                }
                return;
            }
            // Unit demands in priority order, using the nearest supplier with spare capacity.
            foreach (ColonyBuilding site in networkSites)
            {
                if (!Demands(site, kind)) continue;
                site.demandMask |= 1 << k;
                city.needs[k]++;
                if (!graph.ContainsKey(site.id) || !TrySupply(site.id)) continue;
                site.services |= 1 << k;
                city.served[k]++;
            }
        }

        private bool TrySupply(int dest)
        {
            frontier.Clear();
            priorLine.Clear();
            frontier.Enqueue(dest);
            priorLine[dest] = null;
            while (frontier.Count > 0)
            {
                int id = frontier.Dequeue();
                if (availableSupply.TryGetValue(id, out int supply) && supply > 0)
                {
                    availableSupply[id]--;
                    while (id != dest)
                    {
                        CityLine l = priorLine[id];
                        l.load++;
                        id = l.from == id ? l.to : l.from;
                    }
                    return true;
                }
                foreach (CityLine l in graph[id])
                {
                    if (l.load >= l.Capacity) continue;
                    int next = l.from == id ? l.to : l.from;
                    if (priorLine.ContainsKey(next)) continue;
                    priorLine[next] = l;
                    frontier.Enqueue(next);
                }
            }
            return false;
        }

        private void ConsumeServices()
        {
            CityState city = State.city;
            bool day = State.tick % TicksPerDay == 0;
            if (day)
            {
                city.coldDays = FrontierState.Season(State.tick) == 3 ? 1 : 0;
                city.recycled = 0;
            }
            city.deliveredWater = city.treated = city.sorted = city.effluent = city.refuse = 0;
            int unsafeResidents = 0;
            foreach (ColonyBuilding b in networkSites)
            {
                bool residence = b.kind == BuildingKind.Housing;
                if (b.Served(ServiceKind.Water))
                {
                    if (b.kind == BuildingKind.Quarry)
                    {
                        int amount = Math.Min(2, ColonyDevelopment.WaterCapacity - b.waterStock);
                        b.waterStock += amount;
                        State.today.waterIn += amount;
                        city.deliveredWater += amount;
                    }
                    else
                    {
                        city.deliveredWater++;
                        if (residence || b.kind == BuildingKind.Hospital) b.effluent++;
                    }
                }
                if (b.Served(ServiceKind.Sewer))
                {
                    int amount = Math.Min(2, b.effluent);
                    city.treated += amount;
                    b.effluent -= amount;
                }
                if (day && Demands(b, ServiceKind.Refuse))
                    b.refuse += residence ? (b.residents + 4) / 5 : 1;
                if (b.Served(ServiceKind.Refuse))
                {
                    int amount = Math.Min(2, b.refuse);
                    b.refuse -= amount;
                    city.sorted += amount;
                    city.secondary += amount;
                }
                if (b.effluent > 9)
                {
                    b.effluent = 9;
                    State.border.riverPollution = Math.Min(50, State.border.riverPollution + 2);
                }
                // The landing camp can dispose of small batches by hand until the industrial phase.
                int storage = State.HasResearch(ResearchKind.Electrification) ? 40 : 6;
                b.refuse = Math.Min(storage, b.refuse);
                city.effluent += b.effluent;
                city.refuse += b.refuse;
                if (b.refuse >= 12 || b.effluent >= 6) unsafeResidents += b.residents;
            }
            city.sanitation = 100 - 100 * unsafeResidents / Math.Max(1, State.population);
            foreach (ColonyBuilding plant in networkSites)
            {
                if (plant.kind != BuildingKind.Recycling || !plant.Served(ServiceKind.Power) || plant.industryWorkersPresent == 0) continue;
                int recovered = Math.Min(city.secondary / 8, Math.Max(0, 12 - plant.bins[(int)ColonyCargo.Materials]));
                plant.bins[(int)ColonyCargo.Materials] += recovered;
                city.secondary -= recovered * 8;
                city.recycled += recovered;
                State.today.materialsIn += recovered;
            }
        }
    }
}
