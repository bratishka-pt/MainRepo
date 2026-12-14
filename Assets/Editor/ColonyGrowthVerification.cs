using System;
using System.Linq;
using System.Reflection;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;

public static class ColonyGrowthVerification
{
    [MenuItem("Tools/Colony/Verify population growth")]
    public static void Run()
    {
        CheckInterval(2, 90f);
        CheckInterval(20, 9f);
        CheckInterval(100, 1.8f);
        CheckInterval(20, 18f, 20);
        var sim = Create(1);
        Step(sim, 1000);
        Check(sim.State.population == 1, "one survivor");

        sim = Create(20);
        var state = sim.State;
        state.paused = true;
        Step(sim, 120);
        state.paused = false;
        state.housingCapacity = 20;
        Step(sim, 120);
        state.housingCapacity = 30;
        state.food = 20;
        Step(sim, 120);
        state.food = 21;
        Step(sim, 56);
        Check(state.population == 20, "no banked births while paused, full or short of food");
        Step(sim, 304);
        Check(state.population == 21 && state.today.residentsIn == 1, "food limits growth");
        for (int i = 0; i < 3; i++) sim.Advance();
        Check(state.lastDay.residentsIn == 1 && state.food == 0 && state.cityFed == 21, "daily accounting");
        for (int i = 0; i < 6; i++) sim.Advance();
        Check(state.population == 20 && state.deaths == 1, "two hungry days");

        sim = Create(20);
        state = sim.State;
        state.housingCapacity = 30;
        var home = new ColonyBuilding { id = 1, kind = BuildingKind.Housing, x = 55, z = 55 };
        state.buildings.Add(home);
        for (int i = 0; i < 3; i++)
        {
            Step(sim, 120);
            sim.Advance();
        }
        Check(state.lastDay.residentsIn >= 4 && state.lastDay.residentsIn <= 7, "first day at full rate");
        Step(sim, 600);
        Check(state.population == 30 && home.residents == 10 && state.freeColonists == 30 &&
            state.logistics.people.Select(p => p.id).Distinct().Count() == 30, "beds, staff and identities");

        sim = Create(20);
        Step(sim, 42);
        const BindingFlags hidden = BindingFlags.NonPublic;
        var capture = typeof(ColonySimulation).GetMethod("CaptureRuntimeSnapshot", hidden | BindingFlags.Instance);
        var restore = typeof(ColonySimulation).GetMethod("RestoreFromSave", hidden | BindingFlags.Static);
        var snapshot = JsonUtility.FromJson<ColonySimulationSnapshot>(JsonUtility.ToJson(capture.Invoke(sim, null)));
        var copy = JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(sim.State));
        var loaded = (ColonySimulation)restore.Invoke(null, new object[] { copy, snapshot, null, null, null });
        for (int i = 0; i < 48; i++)
        {
            Step(sim, 1);
            Step(loaded, 1);
            Check(sim.State.population == loaded.State.population, "saved birth timing");
        }
        Check(loaded.State.population == 21, "birth after loading");
        Debug.Log("COLONY_GROWTH_PASS");
    }

    private static ColonySimulation Create(int population)
    {
        var sim = new ColonySimulation();
        sim.State.paused = false;
        sim.State.population = population;
        sim.State.housingCapacity = population + 1;
        sim.State.food = 1000;
        sim.State.nextRaidTick = 0;
        return sim;
    }

    private static void CheckInterval(int population, float mean, int satisfaction = 70)
    {
        var sim = Create(population);
        sim.State.satisfaction = satisfaction;
        int steps = 0;
        while (sim.State.population == population && steps < 1000)
        {
            Step(sim, 1);
            steps++;
        }
        float elapsed = steps * 0.125f;
        Check(sim.State.population == population + 1 && elapsed >= mean * 0.8f - 0.001f &&
            elapsed <= mean * 1.2f + 0.125f, $"interval at {population} residents, {satisfaction}% satisfaction");
        Debug.Log($"Growth at {population} residents, {satisfaction}% satisfaction: {elapsed} s");
    }

    private static void Step(ColonySimulation sim, int count)
    {
        for (int i = 0; i < count; i++) sim.AdvanceLogistics(0.125f);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
