using System;
using System.Collections.Generic;
using System.Numerics;

namespace ColonyPrototype
{
    [Serializable]
    public sealed class ColonyFighter
    {
        public int id;
        public bool attacker;
        public int health;
        public float x;
        public float z;
        public float facingX;
        public float facingZ;
        public int shot;
        public float shotX;
        public float shotZ;
        public float reload;
        public float lane;
        public int post, meals, hospital, cargo, slot, suppliedUntil;
        public bool automatic, fleeing, arrived, blocked, carried, admitted, medicSent;
        public float exposure, recovery, rescueX, rescueZ, stalled;
        public int lastClinic, incidentShots;
        public List<FieldTask> orders = new List<FieldTask>();
        public bool Casualty => !attacker && health <= 35;
        public FieldTask Current => orders == null || orders.Count == 0 ? null : orders[0];

        internal float Reload { get => reload; set => reload = value; }
        internal float Lane { get => lane; set => lane = value; }
        internal Vector2 Position
        {
            get => new Vector2(x, z);
            set { x = value.X; z = value.Y; }
        }
    }

    [Serializable]
    public sealed class ColonyBattleState
    {
        public bool active;
        public int defendersAlive;
        public int attackersAlive;
        public int defenderLosses;
        public int attackerLosses;
        public List<ColonyFighter> fighters = new List<ColonyFighter>();
    }

    [Serializable]
    public sealed class ColonyCombatSnapshot
    {
        public float objectiveX;
        public float objectiveZ;
        public float approachX;
        public float approachZ;
        public int initialDefenders;
        public int initialAttackers;
        public int nextRaiderId;
        public float time;
        public float captureTime;
    }

    internal enum BattleResult { Fighting, Repelled, Partial, Breach }

    public enum FieldAction { Move, Guard, Patrol, Escort, Return, Retreat, Survey, Collect, Disrupt, Attack }

    [Serializable]
    public sealed class FieldTask
    {
        public FieldAction action;
        public int x, z, target, fromX, fromZ;
        public bool started, reverse, pinned;
        public float hesitation;
    }

    public enum Incident { Raid, Blockade, Evacuation, Rescue, Convoy, Dispute, Offensive }

    [Serializable]
    public sealed class Settlement
    {
        public int x, z, population = 24, food = 45, ore = 10, industry = 1, tension = 15, cooldown, scoutedUntil;
        public bool riverside;
        public int control;
        public bool surveyed, secured, contested, covered;
        public int veinX, veinZ, oreLeft, hold, truceUntil, remobilizeAt, committed;
        public const int Reach = 7, HoldTicks = 2;
        public bool InRange(float px, float pz) => surveyed &&
            (px - veinX) * (px - veinX) + (pz - veinZ) * (pz - veinZ) <= Reach * Reach;
        public bool ActiveVein => secured && !contested && oreLeft > 0;
        public string VeinStatus => oreLeft <= 0 ? "истощена" : contested ? "бой в районе" :
            secured ? (covered ? "под охраной" : $"охрана ушла · ещё {hold} такт.") :
            covered ? $"закрепление {hold}/{HoldTicks}" : "нужна охрана";
        internal int Mobilizable(int tick) => tick < truceUntil || tick < remobilizeAt ? 0 :
            Math.Max(0, Math.Min(Math.Min(population / 4, population - 8), Math.Min(food / 2, ore)));

        public int Radius => Math.Max(4, 5 + industry + population / 10 - control);
    }

    [Serializable]
    public sealed class BorderState
    {
        public List<Settlement> settlements = new List<Settlement>();
        public int version, source, unrest, contamination, riverPollution, lastBreaks, relief, outcome;
        public int request, requested, requestId, partialCount, controlled, suppliesDelivered;
        public int requestDeadline, answerUntil;
        public bool urgent;
        public bool autoDefense = true, planned, moving, met, succeeded, storm, retreat;
        public bool trading;
        public int tradeFrom, tradeTo, tradeFood, tradeOre;
        public float tradeX, tradeZ, tradeBlocked;
        public int x, z, startX, startZ, endX, endZ, civilian, occupation;
        public float progress, travellerX, travellerZ, contact, waiting, reclaim;
        public Incident incident;
        public string report, message;
        internal Settlement VeinAt(ColonyFootprint site)
        {
            Settlement best = null;
            foreach (Settlement town in settlements)
            {
                if (!town.InRange(site.X, site.Z)) continue;
                if (town.ActiveVein) return town;
                if (best == null || town.oreLeft > best.oreLeft) best = town;
            }
            return best;
        }

        public string Title => incident switch
        {
            Incident.Blockade => "Блокада района",
            Incident.Evacuation => "Эвакуация жителя",
            Incident.Rescue => "Пропавшая экспедиция",
            Incident.Convoy => "Сопровождение транспорта",
            Incident.Dispute => "Спор за территорию",
            Incident.Offensive => "Наступление на колонию",
            _ => "Налёт на тропу"
        };
        public string Goal => incident switch
        {
            Incident.Blockade => "Верните контроль над перекрытым участком.",
            Incident.Evacuation => "Встретьте жителя у метки и проводите к кораблю.",
            Incident.Rescue => "Найдите группу у метки и верните к кораблю.",
            Incident.Convoy => "Проведите транспорт от корабля до метки.",
            Incident.Dispute => "Закрепите контроль над спорной зоной.",
            Incident.Offensive => "Сохраните контроль над местом высадки.",
            _ => "Сохраните проход по тропе."
        };
        public bool Escort => incident == Incident.Evacuation || incident == Incident.Rescue || incident == Incident.Convoy;
    }

    internal sealed partial class ColonyCombat
    {
        private readonly ColonyState state;
        private readonly ColonyLogistics logistics;
        private ColonyBattleState Battle => state.battle;
        private BorderState World => state.border;
        private const int HomeX = ColonyLogistics.LandingX, HomeZ = ColonyLogistics.LandingZ;
        private int nextRaiderId;
        private readonly List<int> casualties = new List<int>();
        internal IReadOnlyList<int> Casualties => casualties;
        private static Vector2 Door(ColonyBuilding b) => new Vector2(b.Footprint.EntranceX, b.Footprint.EntranceZ);
        private static Vector2 Location(ColonyPerson p) => new Vector2(p.x, p.z);
        private static Vector2 Base => new Vector2(HomeX, HomeZ);
        private Vector2 Goal => new Vector2(World.x, World.z);
        private static int Round(float n) => (int)Math.Round(n);
        private ColonyPerson Person(int id) => state.logistics.people.Find(p => p.id == id);
        private ColonyFighter Unit(int id) => Battle.fighters.Find(f => f.id == id);
        private ColonyBuilding Site(int id) => state.buildings.Find(b => b.id == id && b.IsComplete);
        private bool Open(Vector2 p) => logistics.IsCombatCellOpen(Round(p.X), Round(p.Y));

        internal ColonyCombat(ColonyState state, ColonyLogistics logistics)
        {
            this.state = state;
            this.logistics = logistics;
        }

        internal ColonyCombatSnapshot CaptureSnapshot() => new ColonyCombatSnapshot { nextRaiderId = nextRaiderId };
        internal void RestoreSnapshot(ColonyCombatSnapshot snap)
        {
            if (snap != null) nextRaiderId = snap.nextRaiderId;
        }

        internal void Initialize()
        {
            state.border ??= new BorderState();
            World.settlements ??= new List<Settlement>();
            if (World.request != 0 && World.requestDeadline == 0)
                World.requestDeadline = state.tick + ColonySimulation.SupportWindow(false);
            if (World.version == 0)
            {
                // Older saves detached guards for timed sorties and a short-lived battle.
                logistics.ReturnFromSortie();
                state.sortieKind = state.sortieEndsAt = 0;
                foreach (ColonyPerson p in state.logistics.people)
                {
                    p.morale = 90f;
                    if (!p.detached) continue;
                    ColonyFighter former = Unit(p.id);
                    if (former != null) { p.x = former.x; p.z = former.z; }
                    logistics.ReleaseFromDuty(p);
                }
                if (Battle.active)
                {
                    Battle.active = false;
                    state.nextRaidTick = state.tick + ColonySimulation.RaidWarningTicks + 1;
                    state.raidArea.tiles.Clear();
                    state.eventText = "Старый бой завершён. Бойцы возвращаются в часть.";
                }
                Battle.fighters.Clear();
                World.autoDefense = true;
                World.version = 1;
                World.lastBreaks = state.soil.brokenCells.Count;
                state.medicine = 6;
                SeedSettlements();
            }
            if (World.version < 2)
            {
                foreach (Settlement town in World.settlements)
                    if (town.scoutedUntil > state.tick && !town.surveyed) DiscoverVein(town);
                World.version = 2;
            }
            foreach (ColonyFighter f in Battle.fighters)
            {
                f.orders ??= new List<FieldTask>();
                nextRaiderId = Math.Min(nextRaiderId, f.id);
            }
            RefreshCounts();
        }

        private sealed class Route
        {
            internal readonly List<Vector2> steps = new List<Vector2>();
            internal int revision = -1, index;
            internal Vector2 destination;
            internal bool failed;
        }
        private readonly Dictionary<int, Route> paths = new Dictionary<int, Route>();

        // Only this cache is transient. Every goal, queue, actor and journey lives in the host snapshot.
        private bool Travel(int id, ref Vector2 at, Vector2 target, float distance, out bool blocked)
        {
            blocked = false;
            target = new Vector2(Round(target.X), Round(target.Y));
            if (!paths.TryGetValue(id, out Route route)) paths[id] = route = new Route();
            if (route.revision != logistics.FieldRevision || route.destination != target)
            {
                route.revision = logistics.FieldRevision;
                route.destination = target;
                route.index = 0;
                route.failed = !logistics.FieldPath(Round(at.X), Round(at.Y), Round(target.X), Round(target.Y), route.steps);
                // A moving escort target may change cells every few frames. Do not recenter on every replan.
                if (route.steps.Count > 1) route.index = 1;
            }
            if (route.failed) { blocked = true; return false; }
            while (distance > 0 && route.index < route.steps.Count)
            {
                Vector2 delta = route.steps[route.index] - at;
                float length = delta.Length();
                if (length > distance)
                {
                    at += delta * (distance / length);
                    return false;
                }
                at = route.steps[route.index++];
                distance -= length;
            }
            return route.index >= route.steps.Count;
        }

        private static readonly Vector2[] offsets =
        {
            Vector2.Zero, Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY,
            new Vector2(1,1), new Vector2(-1,1), new Vector2(1,-1), new Vector2(-1,-1)
        };

        private Vector2 Nearby(Vector2 point, int slot = 0)
        {
            // Keep the first nine slots, then lay out successive square rings.
            if (slot >= 0 && slot < offsets.Length)
                for (int i = 0; i < offsets.Length; i++)
                {
                    Vector2 candidate = point + offsets[(i + slot) % offsets.Length];
                    if (Open(candidate)) return candidate;
                }
            int start = Math.Max(offsets.Length, slot);
            for (int i = start; i < start + 48; i++)
            {
                int r = (int)Math.Ceiling((Math.Sqrt(i + 1) - 1) / 2);
                int edge = r * 2;
                int at = i - (edge - 1) * (edge - 1);
                Vector2 offset = at < edge ? new Vector2(at - r, -r) :
                    at < 2 * edge ? new Vector2(r, at - edge - r) :
                    at < 3 * edge ? new Vector2(r - (at - 2 * edge), r) :
                    new Vector2(-r, r - (at - 3 * edge));
                if (Open(point + offset)) return point + offset;
            }
            return point;
        }

        private bool Walk(ColonyFighter f, Vector2 target, float speed, float dt)
        {
            Vector2 start = f.Position, at = start;
            bool arrived = Travel(f.id, ref at, target, speed * dt * logistics.GetSpeedMultiplier(f.x, f.z), out f.blocked);
            f.Position = at;
            if (at != start)
            {
                Vector2 direction = Vector2.Normalize(at - start);
                f.facingX = direction.X;
                f.facingZ = direction.Y;
            }
            return arrived;
        }

        private static bool Reject(string reason, out string error) { error = reason; return false; }

        internal static bool CanReceive(ColonyFighter f, bool append, bool returning = false)
        {
            if (f.Casualty || f.admitted || (f.fleeing && !returning)) return false;
            return !append || (f.orders.Count < 12 && !f.orders.Exists(t =>
                t.action == FieldAction.Return || t.action == FieldAction.Retreat ||
                t.action == FieldAction.Survey || t.action == FieldAction.Collect || t.action == FieldAction.Disrupt));
        }

        internal static bool LineFits(int x, int z, int endX, int endZ, int count) =>
            Math.Max(Math.Abs(endX - x), Math.Abs(endZ - z)) + 1 >= count;

        internal bool Command(ColonyCommand cmd, out string error)
        {
            error = "";
            if (cmd.kind == CommandKind.AutoDefense)
            {
                World.autoDefense = cmd.value != 0;
                return true;
            }
            if (cmd.personIds == null || cmd.personIds.Length == 0 || cmd.personIds.Length > state.population)
                return Reject("Сначала выберите бойцов.", out error);
            var ids = new HashSet<int>(cmd.personIds);
            var crew = state.logistics.people.FindAll(p => p.Serving && ids.Contains(p.id));
            if (crew.Count != ids.Count) return Reject("Состав изменился. Выберите отряд заново.", out error);
            if (cmd.kind == CommandKind.SetCommander)
            {
                if (crew.Count != 1 || crew[0].squad == 0 || crew[0].squad != cmd.targetId ||
                    (cmd.value != 0 && cmd.value != 1))
                    return Reject("Состав изменился. Выберите одного бойца своего отряда.", out error);
                ColonyPerson officer = crew[0];
                if (cmd.value == 1)
                {
                    if (officer.experience < 1 || officer.wound != 0 || officer.morale < 25)
                        return Reject("Для командования нужны опыт боя, здоровье и дух от 25%.", out error);
                    foreach (ColonyPerson member in state.logistics.people)
                        if (member.squad == officer.squad) member.commander = false;
                }
                officer.commander = cmd.value == 1;
                state.eventText = officer.commander ? $"Командир отряда №{officer.squad} · {officer.firstName} {officer.lastName}" :
                    $"Командир отряда №{officer.squad} освобождён от должности.";
                return true;
            }
            if (cmd.kind == CommandKind.SetInitiative)
            {
                if (cmd.value < -1 || cmd.value > 1) return Reject("Неизвестный уровень инициативы.", out error);
                foreach (ColonyPerson p in crew) p.initiative = cmd.value;
                state.eventText = $"Инициатива изменена · {crew.Count} чел.";
                return true;
            }
            if (cmd.kind == CommandKind.SetSquad)
            {
                if (cmd.value < 0 || cmd.value > 9) return Reject("Номер отряда от 1 до 9.", out error);
                foreach (ColonyPerson p in state.logistics.people)
                    if (ids.Contains(p.id))
                    {
                        if (p.squad != cmd.value) p.commander = false;
                        p.squad = cmd.value;
                    }
                    else if (!cmd.append && cmd.value != 0 && p.squad == cmd.value)
                    {
                        p.squad = 0;
                        p.commander = false;
                    }
                state.eventText = cmd.value == 0 ? $"Вне отрядов · {crew.Count} чел." :
                    $"В отряд №{cmd.value} зачислено {crew.Count} чел.";
                return true;
            }
            if (!Enum.IsDefined(typeof(FieldAction), cmd.value))
                return Reject("Неизвестный приказ.", out error);

            FieldAction action = (FieldAction)cmd.value;
            bool back = action == FieldAction.Return || action == FieldAction.Retreat;
            bool mission = action == FieldAction.Survey || action == FieldAction.Collect || action == FieldAction.Disrupt;
            if (mission)
            {
                if (cmd.targetId < 0 || cmd.targetId >= World.settlements.Count)
                    return Reject("Выберите местное поселение.", out error);
                Settlement site = World.settlements[cmd.targetId];
                if (site.truceUntil > state.tick && action != FieldAction.Survey)
                    return Reject("Перемирие с поселением запрещает изъятие запасов и диверсии.", out error);
                if (site.cooldown > state.tick) return Reject("Район временно недоступен для вылазок.", out error);
                cmd.x = site.x;
                cmd.z = site.z;
            }
            else if (action == FieldAction.Guard && cmd.targetId != 0)
            {
                if (cmd.targetId < 1 || cmd.targetId > World.settlements.Count || cmd.spread)
                    return Reject("Неизвестный участок охраны.", out error);
                Settlement site = World.settlements[cmd.targetId - 1];
                if (!site.surveyed || site.oreLeft <= 0)
                    return Reject("Жила ещё не разведана или уже истощена.", out error);
                // The quarry itself may now occupy the original survey marker.
                Vector2 anchor = Nearby(new Vector2(site.veinX, site.veinZ));
                if (!Open(anchor) || !site.InRange(anchor.X, anchor.Y))
                    return Reject("У жилы нет свободной позиции. Укажите точку охраны вручную.", out error);
                cmd.x = Round(anchor.X);
                cmd.z = Round(anchor.Y);
            }
            else if (action == FieldAction.Escort)
            {
                if (cmd.targetId == 0 ? !Battle.active || !World.moving : Person(cmd.targetId) == null || ids.Contains(cmd.targetId))
                    return Reject("Укажите другого жителя или активную экспедицию.", out error);
            }
            else if (!back && (Math.Abs((long)cmd.x) > 100000 || Math.Abs((long)cmd.z) > 100000 ||
                     !logistics.IsCombatCellOpen(cmd.x, cmd.z)))
                return Reject("Укажите проходимое место или вход в здание.", out error);

            int selected = crew.Count;
            crew.RemoveAll(p =>
            {
                ColonyFighter existing = Unit(p.id);
                return existing == null ? back || !logistics.CanDepart(p) :
                    !CanReceive(existing, cmd.append && action != FieldAction.Retreat, back);
            });
            if (crew.Count == 0)
                return Reject("Некому выполнить приказ. Проверьте пайки, здоровье, усталость и очередь.", out error);
            if (cmd.spread)
            {
                if ((action != FieldAction.Guard && action != FieldAction.Attack) ||
                    Math.Abs((long)cmd.endX - cmd.x) > 48 || Math.Abs((long)cmd.endZ - cmd.z) > 48)
                    return Reject("Линия размещения слишком длинная.", out error);
                if (!LineFits(cmd.x, cmd.z, cmd.endX, cmd.endZ, crew.Count))
                    return Reject($"На линии мало места для {crew.Count} бойцов. Протяните её дальше или задайте точку ПКМ.", out error);
                // Reject the whole line before anybody leaves their building.
                for (int i = 0; i < crew.Count; i++)
                {
                    int x = LineCell(cmd.x, cmd.endX, i, crew.Count);
                    int z = LineCell(cmd.z, cmd.endZ, i, crew.Count);
                    if (!logistics.IsCombatCellOpen(x, z))
                        return Reject("Часть линии непроходима. Перетащите ПКМ по свободным клеткам.", out error);
                }
                crew.Sort((a,b) => a.id.CompareTo(b.id));
            }
            int issued = 0, index = -1;
            foreach (ColonyPerson p in crew)
            {
                index++;
                ColonyFighter f = Unit(p.id);
                if (f == null && !back && logistics.CanDepart(p)) f = Deploy(p);
                if (f == null) continue;
                f.automatic = false;
                if (!cmd.append || action == FieldAction.Retreat) f.orders.Clear();
                if (f.orders.Count == 0) f.slot = issued;
                issued++;
                f.orders.Add(new FieldTask { action = action,
                    x = cmd.spread ? LineCell(cmd.x, cmd.endX, index, crew.Count) : cmd.x,
                    z = cmd.spread ? LineCell(cmd.z, cmd.endZ, index, crew.Count) : cmd.z,
                    pinned = cmd.spread, target = cmd.targetId });
                if (action == FieldAction.Retreat)
                {
                    f.fleeing = true;
                    f.recovery = 0;
                }
                f.arrived = false;
            }
            if (issued == 0) return Reject("Некому выполнить приказ. Проверьте пайки, здоровье, усталость и очередь.", out error);
            state.eventText = $"Приказ приняли {issued} из {selected}." +
                (issued == selected ? "" : " У остальных проверьте готовность и очередь.");
            RefreshCounts();
            return true;
        }

        private ColonyFighter Deploy(ColonyPerson p)
        {
            ColonyBuilding post = logistics.PostFor(p);
            if (post == null) return null;
            int meals = logistics.Deploy(p);
            var f = new ColonyFighter { id = p.id, post = post.id, health = 100, x = p.x, z = p.z,
                meals = meals, facingZ = 1 };
            Battle.fighters.Add(f);
            paths.Remove(f.id);
            return f;
        }

        internal int ConsumeFieldMeals()
        {
            int fed = 0;
            foreach (ColonyFighter f in Battle.fighters)
            {
                if (f.attacker || f.admitted) continue;
                if (f.meals > 0)
                {
                    f.meals--;
                    fed++;
                    if (f.meals == 0) f.suppliedUntil = state.tick + ColonySimulation.TicksPerDay - 1;
                }
                else if (!f.Casualty) Recall(f);
            }
            state.today.basicOut += fed;
            return fed;
        }

        private static void Recall(ColonyFighter f)
        {
            f.fleeing = true;
            f.orders.Clear();
            f.orders.Add(new FieldTask { action = FieldAction.Return });
        }

        internal void RemoveDefender(int id)
        {
            Battle.fighters.RemoveAll(f => f.id == id);
            paths.Remove(id);
            paths.Remove(int.MaxValue - id);
        }

        private void ReturnCargo(ColonyFighter f)
        {
            ColonyBuilding post = Site(f.post);
            if (post != null) post.foodStock += f.meals;
            else logistics.ReceiveShipment(ColonyCargo.Food, f.meals);
            f.meals = 0;
            if (f.cargo == 1)
            {
                state.blueprints++;
                state.today.blueprintsIn++;
                World.report = "Разведчики доставили чертёж.";
            }
            else if (f.cargo == 2)
            {
                logistics.ReceiveShipment(ColonyCargo.Food, 5);
                logistics.ReceiveShipment(ColonyCargo.Materials, 4);
                state.today.basicIn += 5;
                state.today.materialsIn += 4;
                World.report = "Экспедиция доставила 5 брикетов и 4 стройматериала.";
            }
            f.cargo = 0;
        }

        private void CompleteMission(ColonyFighter f, FieldTask task)
        {
            Settlement location = World.settlements[task.target];
            if (task.action != FieldAction.Survey && location.truceUntil > state.tick)
            {
                World.report = "Вступило в силу перемирие. Отряд возвращается без нападения.";
                Recall(f);
                return;
            }
            if (state.tick >= location.cooldown)
            {
                location.cooldown = state.tick + 5;
                location.scoutedUntil = state.tick + 12;
                if (task.action == FieldAction.Disrupt)
                {
                    int lost = Math.Min(location.ore, 4);
                    location.ore -= lost;
                    location.remobilizeAt = Math.Max(location.remobilizeAt, state.tick + ColonySimulation.TicksPerDay);
                    location.tension = Math.Min(100, location.tension + 7);
                    World.report = $"Поселение потеряло {lost} руды. Сбор сил сорван на сутки.";
                }
                else if (task.action == FieldAction.Collect)
                {
                    if (location.food >= 5 && location.ore >= 4)
                    {
                        location.food -= 5;
                        location.ore -= 4;
                        location.tension = Math.Min(100, location.tension + 5);
                        f.cargo = 2;
                        World.report = "Груз найден. Доставьте его в часть.";
                    }
                    else World.report = "Запасов в районе недостаточно.";
                }
                else
                {
                    f.cargo = 1;
                    DiscoverVein(location);
                    World.report = $"Разведка завершена. Жила у {location.veinX}, {location.veinZ}. Отряд везёт чертёж.";
                }
            }
            Recall(f);
        }

        internal static int LineCell(int a, int b, int index, int count) =>
            count <= 1 ? a : a + (int)Math.Round((b - a) * (double)index / (count - 1));

        // A manual order always retains its map anchor. Only the current destination
        // changes, so ending an incident or reducing initiative sends the unit back.
        private Vector2 OrderedDestination(ColonyFighter f, ColonyPerson p, FieldTask task, Vector2 point)
        {
            Vector2 anchor = task.pinned ? point : Nearby(point, f.slot);
            if (f.automatic || f.orders.Count != 1 || !Battle.active || World.retreat || World.storm ||
                (task.action != FieldAction.Guard && task.action != FieldAction.Attack)) return anchor;
            int radius = InitiativeRadius(task.action, p.initiative);
            if (radius == 0) return anchor;
            float closest = radius * radius + 0.01f;
            ColonyFighter focus = null;
            foreach (ColonyFighter other in Battle.fighters)
            {
                if (!other.attacker || other.health <= 0) continue;
                float d = Vector2.DistanceSquared(anchor, other.Position);
                if (d >= closest) continue;
                closest = d;
                focus = other;
            }
            if (focus == null) return anchor;
            Vector2 offset = focus.Position - anchor;
            // Keep a little space between models and snap to the map, not to animation frames.
            if (offset.LengthSquared() <= 2.25f) return anchor;
            Vector2 goal = focus.Position - Vector2.Normalize(offset) * 1.5f;
            var cell = new Vector2(Round(goal.X), Round(goal.Y));
            return Open(cell) ? cell : anchor;
        }

        internal static int InitiativeRadius(FieldAction action, int initiative) =>
            action == FieldAction.Attack ? (initiative < 0 ? 2 : initiative > 0 ? 10 : 6) :
            action == FieldAction.Guard && initiative > 0 ? 2 : 0;

        internal static bool UnderCommand(ColonyState s, ColonyFighter member, ColonyPerson p)
        {
            if (member == null || member.Casualty || member.fleeing || p.squad == 0 || p.commander) return false;
            ColonyPerson leader = s.logistics.people.Find(other => other.commander && other.squad == p.squad &&
                other.Serving && other.morale >= 25 && other.wound < 2);
            if (leader == null) return false;
            ColonyFighter f = s.battle.fighters.Find(other => other.id == leader.id);
            return f != null && !f.Casualty && !f.fleeing && !f.admitted &&
                (f.meals > 0 || f.suppliedUntil > s.tick) && Vector2.DistanceSquared(f.Position, member.Position) <= 36f;
        }

        private bool StepGuard(ColonyFighter f, ColonyPerson p, float dt)
        {
            if (state.soil.DustAt(f.x, f.z)) p.dustRecovery = SilverDust.Recovery;
            if (f.Casualty) return Treat(f, p, dt);
            if (f.automatic && !World.autoDefense) { Recall(f); f.automatic = false; }
            float leadership = UnderCommand(state, f, p) ? 0.8f : 1f;
            p.fatigue = Math.Min(100, p.fatigue + dt * (f.arrived ? 0.19f : 0.39f) *
                state.army.FatiguePercent / 100f * leadership);
            if (p.dustRecovery > 0) p.morale = Math.Max(0, p.morale - dt * 0.3f);
            if (!f.fleeing && (p.fatigue >= 94 || p.morale <= 15 || f.health <= 50 ||
                (f.meals == 0 && f.suppliedUntil <= state.tick))) Recall(f);
            if (f.Current == null) return false;
            FieldTask task = f.Current;
            bool back = task.action == FieldAction.Return || task.action == FieldAction.Retreat;
            if (!task.started)
            {
                task.started = true;
                task.fromX = Round(f.x);
                task.fromZ = Round(f.z);
                if (!back && state.army.Hesitates(p)) task.hesitation = 1.5f;
            }
            if (!back && task.hesitation > 0)
            {
                float wait = Math.Min(task.hesitation, dt);
                task.hesitation -= wait;
                dt -= wait;
                if (dt <= 0) return false;
            }
            Vector2 point = new Vector2(task.x, task.z);
            if (back)
            {
                ColonyBuilding post = Site(f.post);
                point = post != null ? Door(post) : Base;
            }
            else if (task.action == FieldAction.Escort)
            {
                ColonyPerson target = Person(task.target);
                if (task.target == 0 && World.moving && Battle.active)
                    point = new Vector2(World.travellerX, World.travellerZ);
                else if (target != null) point = Location(target);
                else { Recall(f); return false; }
            }
            else if (task.action == FieldAction.Patrol && task.reverse)
                point = new Vector2(task.fromX, task.fromZ);

            float speed = 3.2f * (1f - 0.003f * p.fatigue) * (p.dustRecovery > 0f ? 0.5f : 1f);
            if (!back) speed *= state.army.OrderSpeed(p.militiaVolunteer) / 100f;
            if (p.wound > 0) speed *= 0.8f;
            Vector2 destination = back ? point : OrderedDestination(f, p, task, point);
            f.arrived = Walk(f, destination, speed, dt);
            if (f.blocked && !back && (task.action == FieldAction.Attack || task.action == FieldAction.Guard))
            {
                Vector2 home = task.pinned ? point : Nearby(point, f.slot);
                if (destination != home) f.arrived = Walk(f, home, speed, dt);
            }
            if (!f.arrived) return false;
            if (back)
            {
                if (f.health < 100)
                {
                    f.recovery += dt;
                    if (f.recovery < 12f) return false;
                    p.wound = 0;
                }
                ReturnCargo(f);
                return true;
            }
            if (task.action == FieldAction.Survey || task.action == FieldAction.Collect || task.action == FieldAction.Disrupt)
                CompleteMission(f, task);
            else if (f.orders.Count > 1)
            {
                f.orders.RemoveAt(0);
                f.arrived = false;
            }
            else if (task.action == FieldAction.Patrol) task.reverse = !task.reverse;
            else if (task.action == FieldAction.Move) task.action = FieldAction.Guard;
            return false;
        }

        private bool Treat(ColonyFighter f, ColonyPerson p, float dt)
        {
            ColonyBuilding clinic = Site(f.hospital);
            if (clinic == null)
            {
                float best = float.MaxValue;
                foreach (ColonyBuilding site in state.buildings)
                {
                    if (site.kind != BuildingKind.Hospital || !site.IsComplete ||
                        logistics.WorkersAt(site, ColonyJob.Doctor) == 0 ||
                        Battle.fighters.Exists(a => a.hospital == site.id && !a.admitted) ||
                        Battle.fighters.FindAll(a => a.hospital == site.id).Count >= 3) continue;
                    float distance = Vector2.DistanceSquared(f.Position, Door(site)) + (site.id == f.lastClinic ? 1000000f : 0f);
                    if (distance < best) { clinic = site; best = distance; }
                }
                if (clinic != null)
                {
                    f.hospital = clinic.id;
                    f.rescueX = Door(clinic).X;
                    f.rescueZ = Door(clinic).Y;
                    f.medicSent = true;
                    paths.Remove(int.MaxValue - f.id);
                }
            }
            if (!f.carried && !f.admitted)
            {
                f.exposure += dt;
                if (f.exposure > 55) p.wound = 3;
                if (f.exposure > 125)
                {
                    casualties.Add(p.id);
                    Battle.defenderLosses++;
                    return true;
                }
            }
            if (clinic == null || logistics.WorkersAt(clinic, ColonyJob.Doctor) == 0) return false;
            if (!f.carried && !f.admitted)
            {
                var cart = new Vector2(f.rescueX, f.rescueZ);
                f.carried = Travel(int.MaxValue - f.id, ref cart, f.Position, dt * 3.6f, out f.blocked);
                f.rescueX = cart.X;
                f.rescueZ = cart.Y;
                if (f.blocked)
                {
                    f.lastClinic = f.hospital;
                    f.hospital = 0;
                    f.medicSent = false;
                }
                return false;
            }
            if (!f.admitted)
            {
                if (!Walk(f, Door(clinic), 2.5f, dt)) return false;
                f.admitted = true;
                f.carried = f.medicSent = false;
                f.recovery = 0;
                ReturnCargo(f);
            }
            if (f.recovery <= 0)
            {
                if (clinic.bins[(int)ColonyCargo.Medicine] < 1) return false;
                clinic.bins[(int)ColonyCargo.Medicine]--;
            }
            f.recovery += dt;
            if (f.recovery < (p.wound == 3 ? 45 : 28)) return false;
            p.wound = 0;
            p.morale = 65;
            p.fatigue = 25;
            World.report = $"{p.firstName} {p.lastName} выписан из госпиталя.";
            return true;
        }

        private void RefreshCounts()
        {
            Battle.attackersAlive = Battle.defendersAlive = 0;
            foreach (ColonyFighter f in Battle.fighters)
            {
                if (f.attacker) Battle.attackersAlive++;
                else if (!f.Casualty) Battle.defendersAlive++;
            }
        }

        private bool Sight(Vector2 start, Vector2 target)
        {
            int steps = (int)Math.Ceiling(Vector2.Distance(start, target) * 2);
            for (int i = 1; i < steps; i++)
                if (!Open(Vector2.Lerp(start, target, i / (float)steps))) return false;
            return true;
        }

        private int Protection(ColonyFighter f)
        {
            if (f.attacker) return 0;
            int armor = state.army.Armor;
            foreach (ColonyBuilding site in state.buildings)
                if (site.IsComplete && site.kind == BuildingKind.Stronghold &&
                    Vector2.DistanceSquared(f.Position, Door(site)) <= 12.25f)
                    return armor + (state.HasResearch(ResearchKind.FortifiedPositions) ? 10 : 6);
            return armor;
        }

        private readonly Dictionary<int, int> damage = new Dictionary<int, int>();

        private void Contacts(float dt)
        {
            damage.Clear();
            foreach (ColonyFighter f in Battle.fighters)
            {
                if (f.Casualty || f.fleeing || (f.attacker && World.retreat)) continue;
                f.reload -= dt;
                if (f.reload > 0) continue;
                float best = 30.25f;
                ColonyFighter target = null;
                foreach (ColonyFighter other in Battle.fighters)
                {
                    if (f.attacker == other.attacker || other.Casualty) continue;
                    float d = Vector2.DistanceSquared(other.Position, f.Position);
                    if (d > best || !Sight(f.Position, other.Position)) continue;
                    target = other;
                    best = d;
                }
                if (target == null) continue;
                ColonyPerson p = f.attacker ? null : Person(f.id);
                float rate = p == null ? 1f : Math.Clamp(0.65f + p.morale * 0.004f +
                    Math.Min(20, p.experience) * 0.012f - p.fatigue * 0.003f, 0.5f, 1.3f);
                f.reload = (f.attacker ? 2.6f : 2.1f) / rate;
                f.shot++;
                f.shotX = target.x;
                f.shotZ = target.z;
                damage.TryGetValue(target.id, out int sum);
                damage[target.id] = sum + (f.attacker ? 15 : 18) - Protection(target);
            }
            foreach (var hit in damage)
            {
                ColonyFighter f = Unit(hit.Key);
                f.health = Math.Max(1, f.health - hit.Value);
                if (f.attacker)
                {
                    if (f.health <= 1)
                    {
                        Battle.attackerLosses++;
                        paths.Remove(f.id);
                        Battle.fighters.Remove(f);
                    }
                    continue;
                }
                ColonyPerson p = Person(f.id);
                p.wound = f.health <= 15 ? 3 : f.health <= 35 ? 2 : 1;
                p.morale = Math.Max(0, p.morale - hit.Value * 0.5f);
                if (f.Casualty)
                {
                    foreach (ColonyFighter member in Battle.fighters)
                    {
                        if (member.attacker || member.Casualty) continue;
                        ColonyPerson peer = Person(member.id);
                        if (peer != null && p.squad > 0 && p.squad == peer.squad)
                            peer.morale = Math.Max(0, peer.morale -
                                (p.commander ? 18 : UnderCommand(state, member, peer) ? 6 : 12));
                    }
                    f.orders.Clear();
                    f.recovery = 0;
                    f.automatic = false;
                    paths.Remove(f.id);
                }
            }
        }

        internal BattleResult Advance(float dt)
        {
            casualties.Clear();
            if (Battle.active && World.autoDefense && !World.retreat)
            {
                int slot = 0;
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if (!p.Serving || p.squad != 0 || p.detached || !logistics.CanDepart(p)) continue;
                    ColonyFighter f = Deploy(p);
                    if (f == null) continue;
                    f.slot = slot++;
                    f.automatic = true;
                    f.orders.Add(new FieldTask { action = World.moving ? FieldAction.Escort : FieldAction.Guard, x = World.x, z = World.z });
                }
            }
            for (int i = Battle.fighters.Count - 1; i >= 0; i--)
            {
                ColonyFighter f = Battle.fighters[i];
                if (f.attacker)
                {
                    if (StepOpponent(f, dt))
                    {
                        paths.Remove(f.id);
                        Battle.fighters.RemoveAt(i);
                    }
                    continue;
                }
                ColonyPerson p = Person(f.id);
                if (p == null) { RemoveDefender(f.id); continue; }
                bool done = StepGuard(f, p, dt);
                p.x = f.x;
                p.z = f.z;
                if (!done) continue;
                if (!casualties.Contains(p.id)) logistics.ReleaseFromDuty(p);
                RemoveDefender(f.id);
            }
            if (!Battle.active && World.controlled < 0)
            {
                Vector2 district = new Vector2(World.startX, World.startZ);
                bool present = Battle.fighters.Exists(f => !f.attacker && !f.Casualty &&
                    !f.fleeing && Vector2.DistanceSquared(f.Position, district) <= 16);
                World.reclaim = present ? World.reclaim + dt : 0;
                if (World.reclaim >= 15)
                {
                    World.controlled = 1;
                    World.occupation = Math.Max(-12, World.occupation - 4);
                    World.reclaim = 0;
                    World.report = "Колония вернула контроль. Строительство возобновлено.";
                }
            }
            if (Battle.active && !World.retreat && !World.storm) Contacts(dt);
            RefreshCounts();
            return Battle.active ? ResolveIncident(dt) : BattleResult.Fighting;
        }
    }
}
