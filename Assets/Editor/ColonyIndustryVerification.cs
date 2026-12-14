using System;
using System.IO;
using System.Linq;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;

public static class ColonyIndustryVerification
{
    [MenuItem("Tools/Colony/Verify industry and research")]
    public static void Run()
    {
        var sim = new ColonySimulation();
        var state = sim.State;
        state.paused = false;
        state.food = 2000;
        state.nextRaidTick = 0;
        Check(state.materials == 48 && state.bricks == 500, "separate initial stock");

        void Until(Func<bool> done, string reason)
        {
            for (int i = 0; i < 3200 && !done(); i++) sim.AdvanceLogistics(0.125f);
            Check(done(), reason + " / " + state.logistics.industryCourierStatus);
        }
        ColonyCommand Project(BuildingKind kind, int x, int z) =>
            new ColonyCommand { kind = CommandKind.Place, building = kind, x = x, z = z };
        void Send(ColonyCommand command, ColonyRole role = ColonyRole.Civilian) =>
            Check(sim.Apply(role, command, out string error), error);
        ColonyBuilding Build(BuildingKind kind, int x, int z)
        {
            Send(Project(kind, x, z));
            var site = state.buildings.Last();
            Until(() => site.IsComplete, "build " + kind);
            return site;
        }
        ColonyCommand Research(ResearchKind kind) =>
            new ColonyCommand { kind = CommandKind.Research, value = (int)kind };
        void Draw(ResearchKind kind)
        {
            Send(Research(kind));
            Until(() => state.HasResearch(kind), "draw " + kind);
        }

        Check(!sim.Apply(ColonyRole.Solo, Project(BuildingKind.Quarry, 56, 51), out _) &&
              !sim.Apply(ColonyRole.Solo, Project(BuildingKind.Workshop, 44, 51), out _), "locked before drawing");
        Send(Project(BuildingKind.DesignOffice, 50, 56));
        Until(() => state.logistics.people.Any(p => p.cargoKind == ColonyCargo.Materials && p.cargo == 2),
            "construction cargo in transit");
        Send(new ColonyCommand { kind = CommandKind.Demolish, value = state.buildings.Single().id });
        Until(() => state.materials == 48, "cancelled delivery returned");
        var office = Build(BuildingKind.DesignOffice, 50, 56);
        Send(new ColonyCommand { kind = CommandKind.AssignDesigner, buildingId = office.id,
            value = state.logistics.people.First(p => p.job == ColonyJob.Idle).id });
        Draw(ResearchKind.LocalMining);
        var mine = Build(BuildingKind.Quarry, 56, 51);
        Check(!sim.Apply(ColonyRole.Military, Research(ResearchKind.FieldPacks), out _), "workshop required");
        var shop = Build(BuildingKind.Workshop, 44, 51);
        Until(() => mine.industryWorkersPresent == 1 && shop.industryWorkersPresent == 1, "industry workers");
        Check(state.materials == 40 && state.bricks == 500 && state.today.materialsOut - state.today.materialsIn == 8,
            "office, mine and workshop prices");
        Check(!sim.Apply(ColonyRole.Civilian, Research(ResearchKind.Metallurgy), out _), "samples required");

        // The flat test map has no river. Refill the water tank before each production tick.
        void Tick()
        {
            mine.waterStock = 8;
            Check(sim.Advance() && mine.waterStock == 7, "wet mining");
        }
        void Cycle()
        {
            Tick();
            for (int i = 0; i < 480; i++) sim.AdvanceLogistics(0.125f);
        }
        void Implement(ResearchKind kind, int materials, int metal, ColonyRole role = ColonyRole.Civilian)
        {
            for (int i = 0; i < 40 && state.metal < metal; i++) Cycle();
            int before = state.materials, ingots = state.metal;
            Send(Research(kind), role);
            Check(state.materials == before - materials && state.metal == ingots - metal, "cost " + kind);
            for (int i = 0; i < 6 && !state.HasResearch(kind); i++) Cycle();
            Check(state.HasResearch(kind), "implement " + kind);
        }

        Tick();
        Check(mine.rawStock == 4, "base yield");
        Until(() => state.rawOre == 4, "samples to warehouse");
        Check(shop.rawStock == 0, "samples reserved before processing");
        Draw(ResearchKind.Metallurgy);
        Check(state.rawOre == 0 && state.today.rawOreOut == 4, "samples consumed once");
        Tick();
        Until(() => shop.rawStock == 4, "raw delivery");
        Tick();
        Check(shop.productStock == 3 && shop.rawStock == 2, "base recipe");
        Until(() => state.materials == 43, "workshop products to warehouse");
        var foundry = Build(BuildingKind.Foundry, 50, 44);
        Until(() => foundry.industryWorkersPresent == 1, "foundry worker");
        Implement(ResearchKind.FieldPacks, 2, 0, ColonyRole.Military);
        Implement(ResearchKind.ModularAssembly, 4, 0, ColonyRole.Military);
        Implement(ResearchKind.EnrichedFood, 3, 0, ColonyRole.Military);
        for (int i = 0; i < 20 && state.metal < 3; i++) Cycle();
        Draw(ResearchKind.MachineTools);
        Implement(ResearchKind.Mechanization, 5, 4);
        Implement(ResearchKind.Electrification, 6, 5);
        Check(!sim.Apply(ColonyRole.Solo, Research(ResearchKind.Automation), out string blocked) &&
            blocked.Contains("ветроустановка"), "power required");
        for (int i = 0; i < 20 && state.metal < 4; i++) Cycle();
        var wind = Build(BuildingKind.WindGenerator, 57, 57);
        Until(() => state.industryPower == 2, "power generation");
        Check(wind.deliveredMaterials == 8 && wind.deliveredMetal == 4, "mixed cargo");
        Implement(ResearchKind.Automation, 8, 6);
        for (int i = 0; i < 12 && (shop.rawStock < 2 || foundry.rawStock < 2); i++) Cycle();
        int raw = mine.rawStock, products = shop.productStock, metal = foundry.productStock;
        Tick();
        Check(mine.rawStock == raw + 6 && shop.productStock == products + 6 &&
            foundry.productStock == metal + 2, "mechanization, machine tools and automation");
        Check(state.bricks == 500 && state.clay == 0 && state.deaths == 0, "independent of clay production");

        var copy = JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(state));
        Check(copy.materials == state.materials && copy.researchMask == state.researchMask &&
            copy.buildings.Single(b => b.kind == BuildingKind.Workshop).productStock == shop.productStock,
            "industry snapshot");
        int balance = state.materials;
        Send(new ColonyCommand { kind = CommandKind.Demolish, value = wind.id, quotedCost = 4 });
        Check(state.materials == balance - 4 && state.industryPower == 0 && state.bricks == 500,
            "demolition in original currency");
        for (int i = 0; i < 12 && (shop.rawStock < 2 || foundry.rawStock < 2); i++) Cycle();
        products = shop.productStock;
        metal = foundry.productStock;
        Tick();
        Check(shop.productStock == products + 4 && foundry.productStock == metal + 1,
            "manual operation without power");
        mine.waterStock = 0;
        raw = mine.rawStock;
        Check(sim.Advance() && mine.rawStock == raw + 6 && state.soil.clouds.Count > 0, "dry mining dust");
        Check(sim.Advance() && mine.rawStock == raw + 6, "dust suspends mining");
        VerifyBrickSave();
        Debug.Log("COLONY_INDUSTRY_PASS");
    }

    private static void VerifyBrickSave()
    {
        string directory = Path.Combine(Application.temporaryCachePath, "Industry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string slot = ColonySaveSystem.GetSlotPath(1, directory);
        try
        {
            var data = new ColonySaveData { saveFormatVersion = 7, colonyState = new ColonyState { bricks = 497 } };
            data.colonyState.buildings.Add(new ColonyBuilding { kind = BuildingKind.Quarry,
                brickCost = 3, reservedBricks = 3, workLeft = 8 });
            File.WriteAllText(slot, JsonUtility.ToJson(data).Replace("\"materials\":48,", ""));
            Check(ColonySaveSystem.TryLoadSlot(1, 0, out var saved, out string error, directory), error);
            var site = saved.colonyState.buildings.Single();
            Check(saved.colonyState.materials == 48 && saved.colonyState.bricks == 497 &&
                site.reservedBricks == 3 && !site.HasConstructionSupplies, "legacy brick order");
            saved.colonyState.materials = 0;
            Check(ColonySaveSystem.TrySaveSlot(1, saved, out error, directory), error);
            Check(ColonySaveSystem.TryLoadSlot(1, 0, out var loaded, out error, directory) &&
                loaded.colonyState.materials == 0, "no repeat grant");
        }
        finally
        {
            File.Delete(slot);
            Directory.Delete(directory);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
