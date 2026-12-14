using System;
using System.Linq;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;

public static class ColonyClayVerification
{
    [MenuItem("Tools/Colony/Verify clay and bricks")]
    public static void Run()
    {
        var sim = new ColonySimulation();
        var state = sim.State;
        Check(state.bricks == 500 && state.clay == 0 && state.deaths == 0, "starting stock");
        ColonyBuilding Place(BuildingKind kind, int x, int z)
        {
            Check(sim.Apply(ColonyRole.Solo, new ColonyCommand { kind = CommandKind.Place, building = kind,
                x = x, z = z }, out string error), error);
            return state.buildings.Last();
        }
        bool Cancel(ColonyBuilding site) => sim.Apply(ColonyRole.Solo, new ColonyCommand {
            kind = CommandKind.Demolish, value = site.id, quotedCost = site.DemolitionCost }, out _);
        void Step(int steps)
        {
            for (int i = 0; i < steps; i++) sim.AdvanceLogistics(0.125f);
        }
        void Until(Func<bool> done, string reason)
        {
            for (int i = 0; i < 6400 && !done(); i++) Step(1);
            Check(done(), reason);
        }

        foreach (var price in new[] { (BuildingKind.Housing, 200), (BuildingKind.Farm, 120),
                     (BuildingKind.Outpost, 500), (BuildingKind.Recreation, 300) })
        {
            var site = Place(price.Item1, 55, 55);
            Check(state.bricks == 500 - price.Item2 && state.population == 20, "price " + price.Item1);
            Check(Cancel(site) && state.bricks == 500 && state.population == 20, "refund");
        }

        // Keep births from replacing miners during the long kiln runs.
        state.food = 0;
        var pit = Place(BuildingKind.ClayPit, 55, 51);
        var kiln = Place(BuildingKind.BrickFactory, 45, 51);
        Check(state.bricks == 500 && pit.HasConstructionSupplies && kiln.HasConstructionSupplies, "first pair");
        var secondPit = Place(BuildingKind.ClayPit, 55, 59);
        Check(state.bricks == 350 && Cancel(secondPit) && state.bricks == 500, "second pit price");
        var other = Place(BuildingKind.BrickFactory, 45, 59);
        Check(state.bricks == 100 && Cancel(other), "second factory price");
        state.paused = false;
        Until(() => pit.IsComplete && kiln.industryWorkersPresent == 4, "automatic staffing");
        Check(state.freeColonists == 16 && state.population == 20, "no double employment");
        var miners = state.logistics.people.Where(p => p.job == ColonyJob.Idle).Take(4).ToArray();
        ColonyCommand Send(params int[] ids) => new ColonyCommand { kind = CommandKind.SendToPit,
            buildingId = pit.id, personIds = ids };
        int first = miners[0].id;
        Check(!sim.Apply(ColonyRole.Military, Send(first), out _), "civilian authority");
        Check(!sim.Apply(ColonyRole.Civilian, Send(first, first), out _) && pit.assignedWorkers == 0, "duplicate IDs");
        Check(sim.Apply(ColonyRole.Civilian, Send(first), out _), "single assignment");
        Until(() => miners[0].insideBuildingId == pit.id, "arrival");
        Step(24);
        state.paused = true;
        Step(80);
        Check(miners[0].miningSeconds == 3 && miners[0].clayYield >= 80 && miners[0].clayYield <= 100, "pause");
        state.paused = false;
        Check(sim.Apply(ColonyRole.Solo, Send(miners[1].id, miners[2].id), out _), "batch assignment");
        Check(!sim.Apply(ColonyRole.Solo, Send(miners[3].id), out _) && !Cancel(pit), "capacity and demolition");
        Step(55);
        Check(state.deaths == 0 && miners[0].miningSeconds == 9.875f, "no early payout");
        Step(1);
        Check(state.deaths == 1 && state.population == 19 && state.landingResidents == 19 &&
            state.logistics.people.All(p => p.id != first) && kiln.clayBatch == miners[0].clayYield, "payout at 10 s");
        int batch = kiln.clayBatch;
        Step(batch * 4 - 1);
        int waiting = miners[1].clayYield + miners[2].clayYield;
        Check(state.bricks == 500 && state.clay == waiting && kiln.clayBatch == batch && state.deaths == 3,
            "isolated batch, independent shifts");
        var copy = JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(state));
        Check(copy.deaths == 3 && copy.clay == waiting && copy.buildings.Last().kilnSeconds == kiln.kilnSeconds,
            "saved death count, queue and progress");
        Step(1);
        Check(state.bricks == 500 + batch && kiln.clayBatch == waiting && state.clay == 0, "next batch");
        Step(waiting * 4);
        Check(state.bricks == 500 + batch + waiting && state.population == 17 && state.freeColonists == 13,
            "one brick per clay and no factory losses");
        Check(Cancel(pit) && Cancel(kiln), "demolish finished buildings");
        Check(Place(BuildingKind.ClayPit, 55, 51).brickCost == 150 &&
            Place(BuildingKind.BrickFactory, 45, 51).brickCost == 400, "no repeat free buildings");

        sim = new ColonySimulation();
        state = sim.State;
        state.food = 0;
        state.population = 3;
        state.paused = false;
        state.clay = 500;
        kiln = Place(BuildingKind.BrickFactory, 45, 51);
        Until(() => kiln.IsComplete, "build with three people");
        Step(100);
        Check(kiln.assignedWorkers == 0 && kiln.clayBatch == 0 && state.clay == 500, "no partial crew");
        state.population = 4;
        Place(BuildingKind.Housing, 56, 55);
        Check(Cancel(state.buildings.Last()), "cancel housing with four residents");
        Until(() => kiln.industryWorkersPresent == 4, "staff after population increase");
        Step(40);
        var project = Place(BuildingKind.Farm, 56, 55);
        Step(4);
        Check(kiln.assignedWorkers == 0 && kiln.kilnSeconds == 5 && kiln.clayBatch == 500,
            "suspend without losing the batch");
        Check(Cancel(project), "cancel project");
        Until(() => kiln.industryWorkersPresent == 4, "replacement crew");
        Until(() => state.bricks == 500, "cargo returned");
        Step(1999 - (int)(kiln.kilnSeconds * 8));
        Check(state.bricks == 500 && kiln.clayBatch == 500, "before 250 s");
        Step(1);
        Check(state.bricks == 1000 && state.population == 4, "500 clay in 250 s");
        Debug.Log("COLONY_CLAY_PASS");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
