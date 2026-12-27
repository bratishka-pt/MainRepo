using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ColonyPrototype;

internal static class Regression
{
    static int checks;
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        checks++;
    }

    // Public fields only, like a snapshot. This does not replace a round trip through Unity's serializer.
    static T Copy<T>(T value)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            for (int i = type.Properties.Count - 1; i >= 0; i--)
                if (type.Properties[i].AttributeProvider is System.Reflection.PropertyInfo)
                    type.Properties.RemoveAt(i);
        });
        var settings = new JsonSerializerOptions { IncludeFields = true, TypeInfoResolver = resolver };
        return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, settings), settings);
    }

    static void Requests()
    {
        var sim = new ColonySimulation();
        var state = sim.State;
        bool Apply(ColonyRole role, CommandKind kind, int value, int target, bool urgent = false) =>
            sim.Apply(role, new ColonyCommand { kind = kind, value = value, targetId = target, urgent = urgent }, out _);
        var army = ColonyRole.Military;
        var city = ColonyRole.Civilian;
        var req = CommandKind.RequestSupport;
        var ans = CommandKind.AnswerSupport;
        var cancel = CommandKind.CancelSupport;
        Check(!Apply(city, req, 1, 2), "civil request rejected");
        Check(!Apply(army, req, 2, 11), "invalid amount");
        Check(Apply(army, req, 2, 3, true), "urgent request");
        int first = state.border.requestId;
        Check(!Apply(army, req, 1, 1), "already pending");
        Check(!Apply(army, ans, 1, first), "army self-approval");
        Check(!Apply(city, cancel, 0, first), "civil withdrawal");
        Check(!Apply(city, ans, 4, first), "over-fulfilment");
        int oldLimit = state.garrisonRationLimit;
        Check(Apply(city, ans, 2, first) && state.garrisonRationLimit == oldLimit + 2, "partial answer");
        Check(!Apply(city, ans, 1, first), "replay");
        Check(Apply(army, req, 1, 2), "second");
        Check(!Apply(city, ans, 1, first), "stale acceptance");
        Check(Apply(army, cancel, 0, state.border.requestId) && state.border.request == 0, "withdrawal");
        Check(Apply(army, req, 3, 1, true), "medicine");
        Check(!Apply(city, ans, 1, state.border.requestId), "missing hospital");
        Check(state.border.requestDeadline == ColonySimulation.TicksPerDay, "deadline");
        sim = ColonySimulation.RestoreFromSave(Copy(state), Copy(sim.CaptureRuntimeSnapshot()), null, null, null);
        state = sim.State;
        Check(state.border.urgent && state.border.request == 3, "snapshot");
        state.paused = true;
        Check(!sim.Advance() && state.tick == 0, "freeze");
        state.paused = false;
        for (int i = 0; i < ColonySimulation.TicksPerDay; i++) sim.Advance();
        Check(state.border.request == 0 && state.border.answerUntil > state.tick, "auto expiry");
        Check(Apply(ColonyRole.Solo, req, 1, 1) && Apply(ColonyRole.Solo, ans, 1, state.border.requestId), "solo");
        Check(state.logistics.people.Count(p => p.service == ServiceStatus.Reserve) == 1, "one volunteer");
        state.border.request = state.border.requested = 1;
        state.border.requestDeadline = 0;
        sim = ColonySimulation.RestoreFromSave(Copy(state), Copy(sim.CaptureRuntimeSnapshot()), null, null, null);
        Check(sim.State.border.requestDeadline == state.tick + 9, "legacy pending");
    }

    static void Districts()
    {
        var sim = new ColonySimulation();
        var state = sim.State;
        var front = state.border;
        var combat = new ColonyCombat(state, new ColonyLogistics(state));
        Check(front.settlements.Count > 0, "starting settlements");
        var town = front.settlements[0];
        combat.DiscoverVein(town);
        int stock = town.oreLeft;
        Check(stock >= 80 && stock <= 120 && town.InRange(town.veinX + 7, town.veinZ) &&
            !town.InRange(town.veinX + 8, town.veinZ), "location");
        var g = new ColonyFighter { x = town.veinX, z = town.veinZ, health = 100 };
        g.orders.Add(new FieldTask { action = FieldAction.Guard });
        state.battle.fighters.Add(g);
        combat.SecureVeins();
        Check(town.hold == 0, "no food");
        g.meals = 1;
        combat.SecureVeins();
        Check(town.hold == 1 && !town.secured, "first turn");
        combat.SecureVeins();
        Check(town.ActiveVein, "guarded");
        var mine = new ColonyBuilding { id = 155, kind = BuildingKind.Quarry, x = town.veinX, z = town.veinZ,
            waterStock = 5, industryWorkersPresent = 1, rawStock = CargoStock.OreLimit - 5 };
        state.buildings.Add(mine);
        var produce = typeof(ColonySimulation).GetMethod("ProduceIndustry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        produce.Invoke(sim, null);
        Check(town.oreLeft == stock - 1 && mine.rawStock == CargoStock.OreLimit, "no excess extraction");
        produce.Invoke(sim, null);
        Check(town.oreLeft == stock - 1, "full hopper");
        state.battle.fighters.Clear();
        combat.SecureVeins();
        Check(town.ActiveVein, "one turn grace");
        combat.SecureVeins();
        Check(!town.ActiveVein, "withdrawn");
        state.tick = 3;
        combat.EconomyTick();
        Check(town.oreLeft == stock - 3, "rival production");
        combat.DiscoverVein(town);
        Check(town.oreLeft == stock - 3, "no reroll");
        state.battle.fighters.Add(g);
        combat.SecureVeins();
        combat.SecureVeins();
        state.battle.fighters.Add(new ColonyFighter { attacker = true, health = 80, x = g.x, z = g.z });
        combat.SecureVeins();
        Check(town.contested && !town.ActiveVein, "contested");
        state.battle.fighters.RemoveAt(1);
        combat.SecureVeins();
        combat.SecureVeins();
        town.oreLeft = 1;
        mine.rawStock = 0;
        produce.Invoke(sim, null);
        Check(town.oreLeft == 0 && mine.rawStock == 5 && !town.ActiveVein, "last ore");
        produce.Invoke(sim, null);
        Check(town.oreLeft == 0 && mine.rawStock == 9, "basic mining preserved");
        town.scoutedUntil = 12;
        var restored = ColonySimulation.RestoreFromSave(Copy(state), Copy(sim.CaptureRuntimeSnapshot()), null, null, null);
        Check(restored.State.border.settlements[0].oreLeft == 0, "no ore regeneration on reload");
    }

    static void Border()
    {
        var state = new ColonyState();
        var combat = new ColonyCombat(state, new ColonyLogistics(state));
        combat.Initialize();
        var front = state.border;
        foreach (var t in front.settlements) t.ore = 0;
        Check(!combat.Begin() && !front.planned && !state.battle.active, "no free raid");
        var town = front.settlements[0];
        int people = town.population;
        town.ore = 10;
        town.food = 2;
        combat.Plan();
        Check(front.planned && state.raidStrength == 2, "bound by food");
        town.ore = 0;
        Check(!combat.Begin() && !front.planned && state.raidArea.tiles.Count == 0, "cancel warning");
        town.ore = 1;
        Check(combat.Begin() && town.food == 0 && town.ore == 0 && town.committed == 1 &&
            town.population == people - 1, "real deployment");
        combat.Finish(BattleResult.Partial);
        Check(town.population == people && town.committed == 0 && town.remobilizeAt > state.tick, "survivors");
        state.battle.fighters.Clear();
        state.tick = town.remobilizeAt;
        town.food = town.ore = 4;
        Check(combat.Begin(), "remobilization");
        state.battle.attackerLosses = 1;
        combat.Finish(BattleResult.Repelled);
        Check(town.population == people - 1, "one casualty");
    }

    static void Council()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var t = s.border.settlements[0];
        var f = s.frontier;
        bool Propose(int value) => sim.Apply(ColonyRole.Civilian,
            new ColonyCommand { kind = CommandKind.CouncilProposal, value = value }, out _);
        bool Confirm(ColonyRole who) => sim.Apply(who,
            new ColonyCommand { kind = CommandKind.CouncilResponse, value = 1, targetId = f.decisionId }, out _);
        Check(!Propose(ColonyPaths.FirstTruce), "needs survey");
        t.surveyed = true;
        t.scoutedUntil = 12;
        Check(Propose(ColonyPaths.FirstTruce), "offer");
        Check(!Confirm(ColonyRole.Civilian), "two signatures");
        t.tension = 90;
        Check(!Confirm(ColonyRole.Military) && f.funds[0] == 7, "revalidate");
        t.tension = 20;
        Check(Confirm(ColonyRole.Military) && t.truceUntil == 12 && t.tension == 10 &&
            f.funds[0] == 5 && f.funds[1] == 5 && t.Mobilizable(0) == 0, "truce");
        Check(t.Mobilizable(12) > 0, "truce expiry");
        s.tick = 1;
        int mood = s.satisfaction;
        Check(Propose(8) && Confirm(ColonyRole.Military) && f.emergencyUntil == 7 &&
            s.satisfaction == mood - 6, "emergency");
        s.tick = 8;
        Check(!Propose(8), "emergency cooldown");
    }

    static void Ecology()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var site = new ColonyBuilding { id = 212, x = 68, z = 55, kind = BuildingKind.Preserve, species = 2,
            husbandry = 3, captive = 2, trained = 2, industryWorkersPresent = 1 };
        var terrain = new SoilSurvey();
        terrain.Clear();
        for (int x = 64; x <= 66; x++) terrain.Sample(s.soil, null, x, 55, 1);
        Check(s.soil.Fracture(terrain) && s.soil.brokenCells.Count == 3, "open ground");
        Check(s.soil.CoverGround(site, 4) == 0, "active dust");
        s.soil.Advance(30);
        Check(s.soil.CoverGround(new ColonyBuilding { x = 20, z = 55 }, 4) == 0, "local recovery");
        site.bins[(int)ColonyCargo.Food] = 4;
        var feed = typeof(ColonySimulation).GetMethod("TendHerd", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        feed.Invoke(sim, new object[] { site });
        Check(s.soil.protectedCells.Count == 0 && CargoStock.Need(s, site, ColonyCargo.Fiber) == 2, "supply order");
        site.bins[(int)ColonyCargo.Fiber] = 2;
        Check(CargoStock.Export(s, site, ColonyCargo.Fiber) == 0, "reserved fibre");
        feed.Invoke(sim, new object[] { site });
        Check(s.soil.protectedCells.Count == 3 && site.bins[(int)ColonyCargo.Fiber] == 1, "mats applied");
        feed.Invoke(sim, new object[] { site });
        Check(site.bins[(int)ColonyCargo.Fiber] == 1, "no double spend");
        s.tick = 27;
        var weather = typeof(ColonySimulation).GetMethod("AdvanceWeather", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        weather.Invoke(sim, null);
        Check(s.soil.clouds.Count == 0, "storm protection");
        s.soil = Copy(s.soil);
        terrain.Clear();
        terrain.Sample(s.soil, null, 65, 55, 1);
        Check(terrain.Hazard && s.soil.protectedCells.Count == 3, "preview");
        Check(s.soil.Fracture(terrain) && s.soil.protectedCells.Count == 2 && s.soil.brokenCells.Count == 3, "disturbance");
        s.soil.Advance(30);
        weather.Invoke(sim, null);
        Check(s.soil.clouds.Count == 1 && s.soil.clouds[0].x == 65, "storm after removal");
    }

    static void Machines()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var site = new ColonyBuilding { id = 213, kind = BuildingKind.Foundry, rawStock = 30,
            toolWear = ColonyBuilding.ToolLife - 1, retrofitted = true, industryWorkersPresent = 1 };
        s.buildings.Add(site);
        var produce = typeof(ColonySimulation).GetMethod("ProduceIndustry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var maintain = typeof(ColonySimulation).GetMethod("AdvanceManufacturing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        produce.Invoke(sim, null);
        Check(site.ToolReady && site.productStock == 1, "unpowered tool");
        site.services = 1 << (int)ServiceKind.Power;
        produce.Invoke(sim, null);
        Check(!site.ToolReady && site.productStock == 3, "tool reaches limit");
        produce.Invoke(sim, null);
        Check(!site.ToolReady && site.productStock == 4 && CargoStock.Need(s, site, ColonyCargo.Parts) == 1, "manual fallback");
        site.bins[(int)ColonyCargo.Parts] = 1;
        site.industryWorkersPresent = 0;
        maintain.Invoke(sim, new object[] { site });
        Check(!site.ToolReady && site.bins[(int)ColonyCargo.Parts] == 1, "missing technician");
        site.industryWorkersPresent = 1;
        maintain.Invoke(sim, new object[] { site });
        Check(site.ToolReady && site.bins[(int)ColonyCargo.Parts] == 0 && site.repairedTools == 1, "repair");
        var p = new ColonyPerson { education = ColonyEducation.General };
        Check(p.DrawingSpeedPercent == 50, "initial drafting");
        p.PracticeDrawing(95);
        Check(p.DrawingSpeedPercent == 70, "apprentice");
        p.PracticeDrawing(100);
        Check(Copy(p).DrawingSpeedPercent == 90 && p.drawingPractice == 180, "trained");
        p.education = ColonyEducation.Architect;
        Check(p.DrawingSpeedPercent == 100, "professional");
    }

    static void Households()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var residents = s.logistics.people.OrderBy(p => p.id).ToArray();
        var a = residents[0];
        var b = residents[14];
        s.buildings.Add(new ColonyBuilding { id = 121, x = 56, z = 55, kind = BuildingKind.Housing });
        a.home = b.home = 121;
        a.daysOfLife = 363;
        int age = a.age;
        var day = typeof(ColonySimulation).GetMethod("HouseholdDay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        day.Invoke(sim, null);
        day.Invoke(sim, null);
        Check(a.partnerId == 0 && a.age == age + 1, "aging");
        day.Invoke(sim, null);
        Check(a.partnerId == b.id && b.partnerId == a.id && a.sharesHome && b.sharesHome, "household");
        var alloc = typeof(ColonySimulation).GetMethod("AssignHomes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        alloc.Invoke(sim, null);
        Check(!a.sharesHome && b.home == ColonyPrototype.CityGrid.Ship, "separated");
        int[] predicted = new int[5];
        ColonyOpinion.Forecast(s, predicted, law: 2, choice: 4);
        Check(b.home == ColonyPrototype.CityGrid.Ship, "simulation-free forecast");
        Check(sim.Apply(ColonyRole.Civilian, new ColonyCommand { kind = CommandKind.ChangeLaw, targetId = 2, value = 4 }, out _), "family law");
        Check(a.sharesHome && a.home == b.home && b.home == 121, "together");
        Check(predicted.SequenceEqual(s.society.support), "exact forecast");
        s.logistics.people.Remove(b);
        alloc.Invoke(sim, null);
        Check(a.partnerId == 0 && a.mourningUntil > s.tick, "lost partner");
    }

    static void Transport()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var line = new CityLine { kind = ServiceKind.Freight, id = 1, from = ColonyPrototype.CityGrid.Ship, to = 123, cells = new[] { 50,51,51,51 } };
        s.city.lines.Add(line);
        bool Apply(ColonyRole who, CommandKind cmd, int value) =>
            sim.Apply(who, new ColonyCommand { kind = cmd, targetId = 1, value = value }, out _);
        var city = ColonyRole.Civilian;
        int wear = line.DailyWear;
        float speed = line.Speed(s);
        Check(!Apply(ColonyRole.Military, CommandKind.SetExpress, 1), "transport authority");
        Check(Apply(city, CommandKind.SetExpress, 1) && line.Speed(s) > speed && line.DailyWear == wear + 6, "express wear");
        Check(!Apply(city, CommandKind.SetCargoRule, 3), "invalid preference");
        var p = new ColonyPerson { cargo = 2, cargoKind = ColonyCargo.Water };
        Check(Apply(city, CommandKind.SetCargoRule, 1) && line.CanBoard(p), "water");
        p.cargoKind = ColonyCargo.Metal;
        Check(!line.CanBoard(p) && Apply(city, CommandKind.SetCargoRule, 2) && line.CanBoard(p), "metal");
        p.cargo = 0;
        Check(!line.CanBoard(p), "no empty return");
        line.kind = ServiceKind.Passenger;
        Check(!Apply(city, CommandKind.SetCargoRule, 0), "bus");
        line.kind = ServiceKind.Power;
        Check(!Apply(city, CommandKind.SetExpress, 1), "non-vehicle");
    }

    static void Commanders()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var a = s.logistics.people[0];
        var b = s.logistics.people[1];
        a.service = b.service = ServiceStatus.Active;
        a.squad = b.squad = 1;
        a.morale = b.morale = 95;
        bool Nominate(ColonyRole who, ColonyPerson p) => sim.Apply(who, new ColonyCommand {
            kind = CommandKind.SetCommander, targetId = 1, value = 1, personIds = new[]{ p.id } }, out _);
        Check(!Nominate(ColonyRole.Military, a), "inexperienced");
        a.experience = b.experience = 2;
        Check(!Nominate(ColonyRole.Civilian, a), "civil appointment rejected");
        Check(Nominate(ColonyRole.Military, a), "commander");
        Check(Nominate(ColonyRole.Solo, b) && b.commander && !a.commander, "one commander");
        var officer = new ColonyFighter { id = b.id, health = 100, meals = 1 };
        var unit = new ColonyFighter { id = a.id, x = 6, health = 100 };
        s.battle.fighters.Add(officer);
        Check(ColonyCombat.UnderCommand(s, unit, a), "at range");
        unit.x = 7;
        Check(!ColonyCombat.UnderCommand(s, unit, a), "out of range");
        officer.meals = 0;
        unit.x = 3;
        Check(!ColonyCombat.UnderCommand(s, unit, a), "no rations");
        Check(sim.Apply(ColonyRole.Military, new ColonyCommand {kind = CommandKind.SetSquad, value = 3, personIds = new[] { b.id }}, out _) &&
            !b.commander, "loss of command");
    }

    static void Autonomy()
    {
        var sim = new ColonySimulation();
        var s = sim.State;
        var f = s.frontier;
        var day = typeof(ColonySimulation).GetMethod("CouncilDay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        s.population = 30;
        s.landingResidents = 0;
        s.food = 50;
        s.society.approval = 70;
        Check(ColonyPaths.StabilityIssue(s) != null, "two goals needed");
        f.achieved = 6;
        Check(ColonyPaths.StabilityIssue(s) == null, "peaceful path");
        s.border.settlements[0].tension = 50;
        s.garrisonWorkers = 2;
        s.garrisonReady = 1;
        s.battle.fighters.Add(new ColonyFighter { health = 100, meals = 0 });
        Check(ColonyPaths.StabilityIssue(s) != null, "unsupplied fighter excluded");
        s.battle.fighters[0].meals = 1;
        Check(ColonyPaths.StabilityIssue(s) == null, "field security");
        s.battle.fighters[0].fleeing = true;
        Check(ColonyPaths.StabilityIssue(s) != null, "retreating fighter excluded");
        s.battle.fighters.Clear();
        s.border.settlements[0].tension = 15;
        day.Invoke(sim, null);
        s.raidBreaches++;
        day.Invoke(sim, null);
        Check(f.stableDays == 0, "breach interrupts streak");
        for (int i = 0; i < 5; i++) { s.tick += 3; day.Invoke(sim, null); }
        Check(f.stableDays == 5 && ColonyPaths.Blocker(s, ColonyPaths.Autonomy) == null, "eligibility");
        Check(sim.Apply(ColonyRole.Military, new ColonyCommand {kind = CommandKind.CouncilProposal, value = ColonyPaths.Autonomy}, out _), "declaration proposed");
        s.society.approval = 75;
        Check(sim.Apply(ColonyRole.Civilian, new ColonyCommand {kind = CommandKind.CouncilResponse, value = 1, targetId = f.decisionId}, out _), "signed");
        Check(f.autonomyDay == 6 && !s.ended && ColonyPaths.Blocker(s, ColonyPaths.Autonomy) != null, "sandbox continues");
    }

    static void LongRun()
    {
        var sim = new ColonySimulation();
        sim.State.paused = false;
        int resumed = 0;
        // Hold food constant here to isolate several seasons of border and civil updates.
        for (int tick = 0; tick < 72; tick++)
        {
            sim.State.food = 140;
            for (int step = 0; step < 60; step++) sim.AdvanceLogistics(0.25f);
            sim.Advance();
            var s = sim.State;
            if (s.ended || s.population != s.logistics.people.Count || s.border.settlements.Any(t => t.food < 0 ||
                t.ore < 0 || t.population < 8 || t.committed < 0 || t.oreLeft < 0))
                throw new Exception("invariants on tick " + tick);
            if (tick % 17 == 9)
            {
                sim = ColonySimulation.RestoreFromSave(Copy(s), Copy(sim.CaptureRuntimeSnapshot()), null, null, null);
                resumed++;
            }
        }
        Check(sim.State.tick == 72 && resumed == 4, $"two annual cycles / tick={sim.State.tick}, resumed={resumed}, paused={sim.State.paused}");
        Check(sim.State.raidBreaches + sim.State.raidsSurvived > 0, "events completed");
        Check(sim.State.border.settlements.Count(t => t.committed > 0) <= 1, "single deployment");
    }

    static void Room()
    {
        // Exercise the real relay without starting the LAN or internet listeners.
        var listen = typeof(RoomServer).GetMethod("Listen", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        listen.Invoke(null, new object[] { System.Net.IPAddress.Loopback, System.Net.IPAddress.Parse("255.0.0.0") });
        var sim = new ColonySimulation();
        var options = new JsonSerializerOptions { IncludeFields = true, IgnoreReadOnlyProperties = true };
        var invite = ColonyRoom.Create("127.0.0.1");
        Check(ColonyRoom.TryParse(invite.RoomCode, out var peer), "local invite");
        using var host = ColonyLanSession.Host(invite.Port, invite);
        int previous = 0;
        for (int i = 0; i < 2; i++)
        {
            Check(SpinWait.SpinUntil(() => host.RoomRegistered && !host.IsConnected, 8000), "registration");
            using var guest = ColonyLanSession.Join(peer.Host, peer.Port, peer);
            if (!SpinWait.SpinUntil(() => host.IsConnected && guest.IsConnected, 8000))
            {
                while (host.TryGetStatus(out var line)) Console.WriteLine("host: " + line);
                while (guest.TryGetStatus(out var error)) Console.WriteLine("guest: " + error);
                throw new Exception("pair " + i);
            }
            int id = host.ActiveConnection;
            Check(id > previous, "fresh connection");
            if (previous != 0) host.Send("obsolete", false, previous);
            host.Send("world" + i, true, id);
            string packet = null;
            Check(SpinWait.SpinUntil(() => guest.TryRead(out packet), 4000) && packet == "world" + i, "snapshot");
            guest.Send("order" + i);
            bool delivered = SpinWait.SpinUntil(() => host.TryRead(out packet, id), 6000);
            if (!delivered || packet != "order" + i)
            {
                while (host.TryGetStatus(out var info)) Console.WriteLine("host: " + info);
                while (guest.TryGetStatus(out var detail)) Console.WriteLine("guest: " + detail);
                Console.WriteLine($"pass {i} / {host.ActiveConnection}-{guest.ActiveConnection} / {packet}");
            }
            Check(delivered && packet == "order" + i, "command");
            var command = new ColonyCommand { kind = CommandKind.RequestSupport, targetId = 2, value = 2, urgent = true };
            guest.Send(JsonSerializer.Serialize(command, options));
            Check(SpinWait.SpinUntil(() => host.TryRead(out packet, id), 6000), "order delivery");
            var inbound = JsonSerializer.Deserialize<ColonyCommand>(packet, options);
            Check(sim.Apply(ColonyRole.Military, inbound, out _), "host processes guest order");
            int requestId = sim.State.border.requestId;
            var reply = new ColonyCommand { kind = CommandKind.AnswerSupport, targetId = requestId, value = 1 };
            Check(!sim.Apply(ColonyRole.Military, reply, out _), "role enforcement");
            Check(sim.Apply(ColonyRole.Civilian, reply, out _), "city answers");
            host.Send(JsonSerializer.Serialize(sim.State, options), true, id);
            Check(SpinWait.SpinUntil(() => guest.TryRead(out packet, guest.ActiveConnection), 7000), "world to guest");
            var copy = JsonSerializer.Deserialize<ColonyState>(packet, options);
            Check(copy.garrisonRationLimit == 5 + i && copy.border.requestId == requestId && copy.border.request == 0,
                "same resources after reconnection");
            previous = id;
            guest.Dispose();
            Check(SpinWait.SpinUntil(() => !host.IsConnected, 6000), "disconnect");
        }
    }

    static void Main(string[] args)
    {
        Requests();
        Districts();
        Border();
        Council();
        Ecology();
        Machines();
        Households();
        Transport();
        Commanders();
        Autonomy();
        LongRun();
        Console.WriteLine($"Simulation checks passed: {checks}");
        if (args.Contains("--room")) Room();
        Console.WriteLine($"Total checks passed: {checks}");
    }
}
