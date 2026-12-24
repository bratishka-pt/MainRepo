using System;
using System.Linq;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;

public static class ColonySectorVerification
{
    [MenuItem("Tools/Colony/Verify sectors")]
    public static void Run()
    {
        var sim = new ColonySimulation();
        ColonyState state = sim.State;
        var people = state.logistics.people;
        const ColonyRole civil = ColonyRole.Civilian, military = ColonyRole.Military;
        var place = new ColonyCommand { kind = CommandKind.Place, building = BuildingKind.Outpost, x = 53, z = 53 };
        Check(!sim.Apply(civil, place, out _), "Civilian cannot place a unit");
        Check(!sim.Apply(military, new ColonyCommand { kind = CommandKind.Place, building = BuildingKind.Farm,
            x = 53, z = 53 }, out _), "Military cannot place a farm");
        Check(sim.Apply(military, place, out string error), error);
        ColonyBuilding unit = state.buildings.Single();
        var ids = people.Skip(3).Take(6).Select(p => p.id).ToArray();
        bool Order(ColonyRole role, CommandKind kind, params int[] selection)
        {
            var command = new ColonyCommand { kind = kind, buildingId = unit.id, personIds = selection };
            return sim.Apply(role, JsonUtility.FromJson<ColonyCommand>(JsonUtility.ToJson(command)), out _);
        }

        Check(!Order(military, CommandKind.EnlistReserve, ids), "Reserve requires civilian permission");
        Check(Order(civil, CommandKind.EnlistReserve, ids), "Batch enlistment");
        Check(!Order(military, CommandKind.Mobilize, ids), "Construction must finish first");
        state.paused = false;
        for (int i = 0; i < 6400 && !unit.IsComplete; i++) sim.AdvanceLogistics(0.125f);
        Check(unit.IsComplete && unit.assignedWorkers == 0, "No automatic recruits");
        Check(!Order(civil, CommandKind.Mobilize, ids), "Mobilization requires military permission");
        int courier = people.First(p => p.job == ColonyJob.Courier).id;
        Check(Order(civil, CommandKind.EnlistReserve, courier), "Reserve a working resident");
        string profession = people.Single(p => p.id == courier).Profession;
        Check(Order(military, CommandKind.Mobilize, courier, ids[1], ids[1]), "Mobilize by ID");
        Check(people.Count(p => p.Serving) == 2 && unit.assignedWorkers == 2 &&
            people.All(p => p.Serving == (p.job == ColonyJob.Garrison)), "Only selected people staff the unit");
        Check(!Order(civil, CommandKind.EnlistReserve, ids) && people.Count(p => p.service == ServiceStatus.Reserve) == 5,
            "Already enlisted residents cannot join the reserve twice");
        Check(people.Single(p => p.id == ids[1]).Serving, "Civilian cannot demote active personnel");
        Check(!Order(civil, CommandKind.Discharge, courier), "Discharge requires military permission");
        Check(Order(military, CommandKind.Discharge, courier), "Discharge to reserve");
        var released = people.Single(p => p.id == courier);
        Check(released.service == ServiceStatus.Reserve && released.Profession == profession &&
            released.job != ColonyJob.Garrison, "Profession retained");
        Check(Order(ColonyRole.Solo, CommandKind.Mobilize, ids), "Solo batch");
        Check(state.garrisonWorkers == 4 && people.Count(p => p.Serving) == 6 &&
            people.All(p => !p.Serving || p.job == ColonyJob.Garrison || p.job == ColonyJob.Idle), "Capacity");
        var copy = JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(state));
        Check(copy.logistics.CountService(ServiceStatus.Active) == 6 &&
            copy.logistics.CountService(ServiceStatus.Reserve) == 1, "Snapshot counts");
        Check(Order(military, CommandKind.Discharge, ids) && unit.assignedWorkers == 0 &&
            state.logistics.CountService(ServiceStatus.Reserve) == 7, "Return entire batch");
        Check(people.Count == state.population && people.Select(p => p.id).Distinct().Count() == state.population,
            "Population and identity");
        Debug.Log("COLONY_SECTORS_PASS");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
