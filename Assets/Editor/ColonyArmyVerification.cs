using System;
using System.IO;
using System.Linq;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;

public static class ColonyArmyVerification
{
    [MenuItem("Tools/Colony/Verify army")]
    public static void Run()
    {
        ColonySectorVerification.Run();
        var sim = new ColonySimulation();
        ColonyState s = sim.State;
        ArmyState army = s.army;
        var people = s.logistics.people;
        const ColonyRole military = ColonyRole.Military;
        bool Plan(ColonyRole role, int line, int choice)
        {
            var cmd = new ColonyCommand { kind = CommandKind.SetArmyPolicy, targetId = line, value = choice };
            return sim.Apply(role, JsonUtility.FromJson<ColonyCommand>(JsonUtility.ToJson(cmd)), out _);
        }

        Check(!Plan(ColonyRole.Civilian, 0, -1) && !Plan(military, 3, 0) && !Plan(military, 2, 2), "Policy validation");
        Check(Plan(military, 0, -1) && Plan(ColonyRole.Solo, 1, -1) && Plan(military, 2, -1), "Policy rights");
        Check(army.planned.MilitiaTarget == 100 && army.militia == 50 && army.active.training == 0, "No instant change");
        Check(!sim.Advance() && army.militia == 50, "Pause");
        var place = new ColonyCommand { kind = CommandKind.Place, building = BuildingKind.Outpost, x = 53, z = 53 };
        Check(sim.Apply(military, place, out string error), error);
        ColonyBuilding post = s.buildings.Single();
        s.paused = false;
        s.nextRaidTick = 0;
        for (int i = 0; i < 6400 && !post.IsComplete; i++) sim.AdvanceLogistics(0.125f);
        Check(post.IsComplete && s.garrisonCapacity == 4, "Outpost construction");
        int reserve = people.First(p => p.job == ColonyJob.Idle).id;
        Check(sim.Apply(ColonyRole.Civilian, new ColonyCommand { kind = CommandKind.EnlistReserve,
            personIds = new[] { reserve } }, out error), error);

        // Choose a reproducible roll below all event thresholds. Skip the next day's seed.
        int seed = Enumerable.Range(1, 1000).First(n => {
            var rng = new System.Random(n);
            rng.Next(1, int.MaxValue);
            return rng.Next(100) < 5;
        });
        void Day(int food = 100)
        {
            army.seed = seed;
            s.food = food;
            for (int i = 0; i < 3; i++) Check(sim.Advance(), "Advance");
            Check(army.militia + army.Professional == 100, "Competing support");
        }

        Day();
        Day();
        Check(army.militia == 70 && !people.Any(p => p.Serving), "No recruitment below 80%");
        Day();
        Check(army.militia == 80 && post.assignedWorkers == 1 && people.Single(p => p.Serving).militiaVolunteer,
            "Direct civilian recruitment at 80%");
        Check(people.Single(p => p.id == reserve).service == ServiceStatus.Reserve && people.Count == s.population,
            "Reserve and identity preserved");
        Day();
        Day();
        Check(ArmyState.Volunteers(s, true) == 3 && army.lastRiotTick == 0, "No riot with fewer than three volunteers");
        Check(army.RiotChance(s, s.tick, 70) == 0 && army.RiotChance(s, s.tick, 80) == 15, "Professional threshold");
        s.frontier.guardUntil = s.tick + 3;
        Check(army.RiotChance(s, s.tick + 3, 80) == 5, "Duty program");
        int stock = s.materials;
        Day();
        Check(army.lastRiotTick == s.tick && s.materials == stock - 1 && s.society.tension >= 12 &&
            s.lastDay.basicOut == 100 - s.food && s.lastDay.materialsOut == 1, "Loot and accounting");
        int riot = s.tick;
        Day();
        Day();
        Check(army.lastRiotTick == riot && people.Count(p => p.Serving) == 4, "Riot cooldown and capacity");
        Check(army.FatiguePercent == 75 && army.SpeedPercent == 90, "Militia effects");

        Check(Plan(military, 0, 1) && Plan(military, 1, 1) && Plan(military, 2, 1), "Professional plan");
        CheckSave(s);
        army.militia = 40;
        Day();
        Check(army.Professional == 70 && army.foodSpent == 2 && army.materialsSpent == 1 &&
            army.Armor == 2 && army.SpeedPercent == 130 && army.OrderSpeed(true) == 130, "Professional threshold");
        Check(s.lastDay.basicOut == s.population + 2 && s.dailyBalance == -s.population - 2 &&
            s.lastDay.materialsOut == 1, "Base meals counted once");
        Day();
        Check(army.OrderSpeed(true) == 90 && army.OrderSpeed(false) == 130, "Only volunteers lose discipline");
        s.materials = 0;
        Day(s.population);
        Check(s.cityShortage == 0 && army.foodMissing && army.armorMissing && army.Armor == 0 &&
            army.foodSpent == 0 && army.SpeedPercent == 110 && s.food == 0, "City first and no unpaid benefits");

        ColonyPerson volunteer = people.First(p => p.militiaVolunteer);
        var order = new ColonyCommand { kind = CommandKind.Discharge, personIds = new[] { volunteer.id }, buildingId = post.id };
        Check(sim.Apply(military, order, out error) && !volunteer.militiaVolunteer, "Discharge");
        order.kind = CommandKind.Mobilize;
        Check(sim.Apply(military, order, out error) && volunteer.Serving && !volunteer.militiaVolunteer, "Remobilization");
        CheckOrders(sim, post, people.First(p => p.militiaVolunteer), volunteer);
        Debug.Log("COLONY_ARMY_PASS");
    }

    private static void CheckOrders(ColonySimulation sim, ColonyBuilding post, ColonyPerson irregular, ColonyPerson regular)
    {
        ColonyState s = sim.State;
        s.food = 100;
        post.foodStock = 12;
        for (int i = 0; i < 400; i++) sim.AdvanceLogistics(0.125f);
        sim.Advance();
        Check(regular.ready && irregular.ready, "Both guards reached the outpost and received rations");
        var move = new ColonyCommand { kind = CommandKind.FieldOrder, value = (int)FieldAction.Move,
            personIds = new[] { irregular.id, regular.id }, x = 62, z = 61 };
        Check(sim.Apply(ColonyRole.Military, move, out string error), error);
        ColonyFighter unit = s.battle.fighters.Single(f => f.id == irregular.id);
        float x = unit.x, z = unit.z;
        sim.AdvanceLogistics(0.5f);
        Check(unit.x == x && unit.z == z && unit.Current.hesitation == 1f &&
            s.battle.fighters.Single(f => f.id == regular.id).Current.hesitation == 0f, "Volunteer hesitates on a real order");
        var copy = JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(s));
        Check(copy.battle.fighters.Single(f => f.id == irregular.id).Current.hesitation == 1f,
            "Snapshot preserves a pending order");
        move.value = (int)FieldAction.Retreat;
        Check(sim.Apply(ColonyRole.Military, move, out error), error);
        sim.AdvanceLogistics(0.125f);
        Check(unit.Current?.hesitation == 0f || !s.battle.fighters.Contains(unit), "No delay on emergency retreat");
    }

    private static void CheckSave(ColonyState state)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ColonyArmy-" + Guid.NewGuid().ToString("N"));
        string path = ColonySaveSystem.GetSlotPath(1, dir);
        try
        {
            var data = new ColonySaveData { colonyState = state };
            Check(ColonySaveSystem.TrySaveSlot(1, data, out string error, dir), error);
            Check(ColonySaveSystem.TryLoadSlot(1, 0, out var saved, out error, dir), error);
            ArmyState copy = saved.colonyState.army;
            Check(copy.seed == state.army.seed && copy.lastRiotTick == state.army.lastRiotTick &&
                copy.active.training == -1 && copy.planned.training == 1 && ArmyState.Volunteers(saved.colonyState, true) == 4,
                "Save preserves plans, origin and events");
            var legacy = new ColonySaveData { saveFormatVersion = 11, colonyState = new ColonySimulation().State };
            legacy.colonyState.army = null;
            legacy.colonyState.frontier.trust[0] = 77;
            File.WriteAllText(path, JsonUtility.ToJson(legacy));
            Check(ColonySaveSystem.TryLoadSlot(1, 0, out saved, out error, dir) &&
                saved.colonyState.army.militia == 50 && saved.colonyState.frontier.trust[0] == 77, "Legacy save");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
