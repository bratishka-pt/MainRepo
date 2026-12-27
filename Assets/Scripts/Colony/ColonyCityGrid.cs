using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public enum ServiceKind { Power, Water, Sewer, Heat, Air, Comms, Refuse, Freight, Passenger }
    public enum LineFault { None, Installing, Disabled, Worn, Terrain, Dust, Closure, Depot, Flood }

    [Serializable]
    public sealed class CityLine
    {
        public int id, from, to, cost, wear, load, journeys, riders;
        public ServiceKind kind;
        public int cargoRule, completedRides, carriedUnits, productiveTrips;
        public bool express;
        internal static readonly string[] CargoRules = { "Все", "Снабжение", "Промышленность" };
        internal bool CanBoard(ColonyPerson p)
        {
            if (kind != ServiceKind.Freight || cargoRule == 0) return true;
            if (p.cargo <= 0) return false;
            bool essential = p.cargoKind == ColonyCargo.Food || p.cargoKind == ColonyCargo.Enriched ||
                p.cargoKind == ColonyCargo.Water || p.cargoKind == ColonyCargo.Medicine;
            return cargoRule == 1 ? essential : !essential;
        }
        internal float Speed(ColonyState state) => (kind == ServiceKind.Passenger ? 7f : 5.7f) *
            (express ? 1.3f : 1f) * (state.frontier.logisticsUntil > state.tick ? 1.25f : 1f);
        internal int DailyWear => (Vehicle ? (express ? 15 : 9) : buried ? 4 : 6) + Length / 20;
        public bool buried, disabled, started, reverse;
        public float work, progress, dwell;
        public LineFault fault;
        // Interleaved cell coordinates. The host fixes the path when accepting the quote.
        public int[] cells;
        public int Length => cells.Length / 2 - 1;
        public int Capacity => CityGrid.Capacity(kind);
        public bool Vehicle => CityGrid.Vehicle(kind);
        public bool Running => fault == LineFault.None && work <= 0 && !disabled && wear < 100;
        public float X => Coordinate(0);
        public float Z => Coordinate(1);
        private float Coordinate(int axis)
        {
            int i = Math.Clamp((int)progress, 0, Length);
            int next = Math.Min(Length, i + 1);
            return cells[i * 2 + axis] + (cells[next * 2 + axis] - cells[i * 2 + axis]) * (progress - i);
        }

        public string Status => fault switch
        {
            LineFault.Installing => $"Монтаж · {Math.Ceiling(work)} с",
            LineFault.Disabled => "Отключено",
            LineFault.Worn => "Нужен ремонт",
            LineFault.Terrain => "Путь прерван рельефом",
            LineFault.Dust => "На дороге пыль",
            LineFault.Flood => "Затоплено до конца разлива",
            LineFault.Closure => "Проезд перекрыт",
            LineFault.Depot => "Нет свободной машины в сети депо",
            _ => Vehicle ? $"В салоне {riders}/{Capacity} · рейсов {journeys}" :
                load > 0 ? $"Загрузка {load}/{Capacity}" : "Нет потока"
        };
    }

    [Serializable]
    public sealed class CityState
    {
        public int nextId, crew, refuse, effluent, secondary, maintenance, recycled, repairsDue;
        public int coldDays, sanitation = 100, deliveredWater, treated, sorted;
        public int[] output = new int[9], needs = new int[9], served = new int[9];
        public List<CityLine> lines = new List<CityLine>();
        public ColonyBuilding ship = new ColonyBuilding { id = CityGrid.Ship, kind = BuildingKind.Housing,
            x = ColonyLogistics.LandingX, z = ColonyLogistics.LandingZ };
        public void Recover()
        {
            lines ??= new List<CityLine>();
            if (ship == null || ship.id != CityGrid.Ship) ship = new CityState().ship;
            if (output == null || output.Length != 9) output = new int[9];
            if (needs == null || needs.Length != 9) needs = new int[9];
            if (served == null || served.Length != 9) served = new int[9];
            foreach (CityLine l in lines) nextId = Math.Max(nextId, l.id);
        }
    }

    internal sealed class LineQuote
    {
        internal CityLine line;
        internal string error;
        internal int breaks, signature;
    }

    internal static class CityGrid
    {
        internal const int Ship = -2, Limit = 72, MaxLines = 240;
        internal static readonly string[] Names = { "Электричество", "Водопровод", "Канализация", "Отопление",
            "Вентиляция", "Связь", "Вывоз отходов", "Грузовой маршрут", "Пассажирская линия" };
        internal static readonly string[] Help =
        {
            "Ветроустановка → станции, производство, жильё. Один работающий генератор даёт 6 ед.",
            "Насосная → жильё, шахты, фермы и котельные. Насосной нужны электричество и берег в 6 клетках.",
            "Жильё и госпитали → очистные. Накопленные стоки загрязняют реку.",
            "Котельная → жильё, госпитали и отдых. Нужны вода и электричество. Тепло особенно важно в холода.",
            "Фильтровентиляция → помещения. Защищает от пыли внутри и ускоряет восстановление.",
            "Узел связи → бюро, жильё и воинские части. Бюро работают быстрее, жители легче переносят кризисы.",
            "Дома и предприятия → сортировка. Из 8 ед. мусора получается 1 стройматериал. Органика для ферм хранится отдельно.",
            "Начните от депо. Местные машины расширяют парк депо. Грузовик перевозит двух носильщиков вместе с грузом. Свяжите склад и места доставки.",
            "Начните от депо. Автобус берёт до 6 жителей по пути на работу, домой или на отдых. Остановка у каждого входа."
        };
        internal static readonly BuildingKind[] Sources = { BuildingKind.WindGenerator, BuildingKind.Pump, BuildingKind.Treatment,
            BuildingKind.HeatingPlant, BuildingKind.AirPlant, BuildingKind.Exchange, BuildingKind.Recycling,
            BuildingKind.Depot, BuildingKind.Depot };
        internal static readonly ResearchKind[] Tech = { ResearchKind.Electrification, ResearchKind.Waterworks,
            ResearchKind.Sanitation, ResearchKind.DistrictHeating, ResearchKind.CleanAir, ResearchKind.Communications,
            ResearchKind.Recovery, ResearchKind.Freight, ResearchKind.Transit };
        private static readonly int[] Limits = { 4, 5, 5, 4, 4, 8, 4, 2, 6 };
        internal static int Capacity(ServiceKind kind) => Limits[(int)kind];
        internal static bool Plant(BuildingKind kind) => (int)kind >= (int)BuildingKind.Pump && (int)kind <= (int)BuildingKind.Depot;
        internal static bool Vehicle(ServiceKind kind) => kind == ServiceKind.Freight || kind == ServiceKind.Passenger;
        internal static bool CanBury(ServiceKind kind) => !Vehicle(kind) && kind != ServiceKind.Refuse;
        internal static ColonyBuilding Site(ColonyState state, int id) => id == Ship ? state.city.ship :
            state.buildings.Find(b => b.id == id && b.IsComplete && b.kind != BuildingKind.Road);
        internal static string Name(ColonyState state, int id)
        {
            ColonyBuilding b = Site(state, id);
            return b == null ? "Выберите здание" : id == Ship ? "Корабль" : ColonyDevelopment.GetBuilding(b.kind).Name + " №" + id;
        }
        internal static int X(ColonyBuilding b) => b.id == Ship ? ColonyLogistics.LandingX : b.Footprint.EntranceX;
        internal static int Z(ColonyBuilding b) => b.id == Ship ? ColonyLogistics.LandingZ : b.Footprint.EntranceZ;
        internal static bool RiverNear(IColonyTerrainQuery terrain, ColonyFootprint lot)
        {
            if (terrain == null) return true;
            foreach (ColonyTrail bank in terrain.RiverBanks)
            {
                float dx = Math.Max(0, Math.Abs(bank.x - lot.X) - lot.Width * 0.5f);
                float dz = Math.Max(0, Math.Abs(bank.z - lot.Z) - lot.Depth * 0.5f);
                if (dx * dx + dz * dz <= 36f) return true;
            }
            return false;
        }
        internal static bool CrossesLine(ColonyState state, ColonyFootprint lot)
        {
            if (state.city?.lines == null) return false;
            foreach (CityLine l in state.city.lines)
                for (int i = 0; i < l.cells.Length; i += 2)
                    if (lot.CoversCell(l.cells[i], l.cells[i + 1])) return true;
            return false;
        }

        private static long Key(int x, int z) => ((long)z << 32) | (uint)x;
        private static int X(long key) => (int)(key & 0xFFFFFFFFL);
        private static int Z(long key) => (int)(key >> 32);
        internal static bool Passable(IColonyTerrainQuery terrain, int x, int z) => terrain == null
            ? x >= 0 && z >= 0 && x < ColonySimulation.MapSize && z < ColonySimulation.MapSize
            : terrain.IsCellInsidePlayable(x, z) && !terrain.IsCellImpassable(x, z);

        // A quote uses only replicated facts. The client never supplies the path or its actual cost.
        private static int[] Path(ColonyState state, IColonyTerrainQuery terrain, ColonyBuilding a, ColonyBuilding b)
        {
            int ax = X(a), az = Z(a), bx = X(b), bz = Z(b);
            if (Math.Abs(ax - bx) + Math.Abs(az - bz) > Limit || !Passable(terrain, ax, az)) return null;
            long start = Key(ax, az), end = Key(bx, bz);
            if (start == end) return null;
            var blocked = new HashSet<long>();
            foreach (ColonyBuilding site in state.buildings)
            {
                if (site.kind == BuildingKind.Road && site.IsComplete) continue;
                ColonyFootprint lot = site.Footprint;
                for (int z = lot.MinZ; z <= lot.MaxZ; z++)
                    for (int x = lot.MinX; x <= lot.MaxX; x++) blocked.Add(Key(x, z));
            }
            foreach (Settlement town in state.border.settlements)
                for (int z = town.z - 1; z <= town.z + 1; z++)
                    for (int x = town.x - 1; x <= town.x + 1; x++) blocked.Add(Key(x, z));
            var parents = new Dictionary<long, long> { [start] = start };
            var queue = new Queue<(long pos, int distance)>();
            queue.Enqueue((start, 0));
            while (queue.Count > 0)
            {
                var (cur, distance) = queue.Dequeue();
                if (cur == end)
                {
                    int[] path = new int[(distance + 1) * 2];
                    for (int i = distance; i >= 0; i--)
                    {
                        path[i * 2] = X(cur);
                        path[i * 2 + 1] = Z(cur);
                        cur = parents[cur];
                    }
                    return path;
                }
                int cx = X(cur), cz = Z(cur);
                Visit(cx - 1, cz); Visit(cx + 1, cz); Visit(cx, cz - 1); Visit(cx, cz + 1);
                void Visit(int x, int z)
                {
                    long next = Key(x, z);
                    if (distance + 1 + Math.Abs(x - bx) + Math.Abs(z - bz) > Limit ||
                        parents.ContainsKey(next) || blocked.Contains(next) || !Passable(terrain, x, z)) return;
                    parents.Add(next, cur);
                    queue.Enqueue((next, distance + 1));
                }
            }
            return null;
        }

        internal static LineQuote Quote(ColonyState state, IColonyTerrainQuery terrain, int from, int to, int type, bool buried)
        {
            var q = new LineQuote();
            LineQuote No(string text) { q.error = text; return q; }
            if (type < 0 || type >= Names.Length) return No("Неизвестный тип линии.");
            var kind = (ServiceKind)type;
            if (!state.HasResearch(Tech[type])) return No("Нужен проект «" + ColonyDevelopment.GetResearch(Tech[type]).Name + "».");
            if (buried && (!CanBury(kind) || !state.HasResearch(ResearchKind.Distribution)))
                return No("Подземная линия недоступна.");
            var a = Site(state, from);
            var b = Site(state, to);
            if (a == null || b == null || from == to) return No("Нужны два разных готовых здания или корабль.");
            if (state.city.lines.Count >= MaxLines) return No("Достигнут предел линий.");
            if (state.city.lines.Exists(l => l.kind == kind && ((l.from == from && l.to == to) || (l.from == to && l.to == from))))
                return No("Между этими зданиями уже есть такая линия.");
            int[] path = Path(state, terrain, a, b);
            if (path == null) return No("Нет пути до 72 клеток. Поставьте промежуточный узел.");
            int length = path.Length / 2 - 1;
            int price = 1 + (length + 9) / 10 + (Vehicle(kind) ? 2 : buried ? 0 : 1);
            var survey = new SoilSurvey();
            survey.Clear();
            int hash = 17;
            for (int i = 0; i < path.Length; i += 2)
            {
                int x = path[i], z = path[i + 1];
                hash = unchecked((hash * 31 + x) * 31 + z);
                if (buried) survey.Sample(state.soil, terrain, x, z, 0.30f);
                if (state.raidArea.IsClosed && state.raidArea.Contains(x, z))
                    return No("Монтаж на перекрытом участке приостановлен.");
            }
            q.breaks = survey.Breaks.Count;
            q.signature = unchecked(hash * 31 + q.breaks);
            q.line = new CityLine { kind = kind, from = from, to = to, cost = price, cells = path,
                buried = buried, work = 2 + length * (buried ? 0.55f : 0.32f), fault = LineFault.Installing, dwell = 1.4f };
            if (state.materials < price) q.error = $"Нужно {price} строймат., на складе {state.materials}.";
            return q;
        }
    }
}
