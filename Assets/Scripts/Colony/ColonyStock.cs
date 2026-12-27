using System;

namespace ColonyPrototype
{
    // Bins are indexed by the stable cargo enum. Existing ship counters remain the
    // authoritative stock for construction, meals and the original research costs.
    internal static class CargoStock
    {
        internal const int Count = (int)ColonyCargo.Medicine + 1;
        internal const int FarmLimit = 64, OreLimit = 48, ProductLimit = 48;
        internal static readonly int[] Limits = { 160, 64, 600, 96, 0, 192, 120, 120, 64, 64, 48, 12, 12, 600, 48 };
        internal static readonly string[] Names = { "Пищевые брикеты", "Сырьё", "Кирпичи", "Металл", "Вода",
            "Стройматериалы", "Глина", "Обогащённая еда", "Волокно", "Детали", "Платы", "Станки", "Машины", "Органика (доли по 0,2)", "Медкомплекты" };

        internal static bool Factory(BuildingKind k) => k == BuildingKind.PrecisionShop ||
            k == BuildingKind.ElectronicsPlant || k == BuildingKind.AssemblyHall;

        internal static int Ship(ColonyState s, ColonyCargo k) => k switch
        {
            ColonyCargo.Food => s.food,
            ColonyCargo.Bricks => s.bricks,
            ColonyCargo.Materials => s.materials,
            ColonyCargo.Metal => s.metal,
            ColonyCargo.Raw => s.rawOre,
            ColonyCargo.Enriched => s.enrichedFood,
            ColonyCargo.Clay => s.clay,
            ColonyCargo.Organics => s.wasteFifths,
            ColonyCargo.Medicine => s.medicine,
            _ => s.frontier.stock[(int)k]
        };

        internal static void Change(ColonyState s, ColonyCargo k, int delta)
        {
            switch (k)
            {
                case ColonyCargo.Food: s.food += delta; break;
                case ColonyCargo.Bricks: s.bricks += delta; break;
                case ColonyCargo.Materials: s.materials += delta; break;
                case ColonyCargo.Metal: s.metal += delta; break;
                case ColonyCargo.Raw: s.rawOre += delta; break;
                case ColonyCargo.Enriched: s.enrichedFood += delta; break;
                case ColonyCargo.Clay: s.clay += delta; break;
                case ColonyCargo.Organics: s.wasteFifths += delta; break;
                case ColonyCargo.Medicine: s.medicine += delta; break;
                default: s.frontier.stock[(int)k] += delta; break;
            }
        }

        internal static int Room(ColonyState s, ColonyCargo k) => Math.Max(0, Limits[(int)k] - Ship(s, k));
        internal static int LocalLimit(ColonyBuilding b, ColonyCargo k)
        {
            if (b.kind == BuildingKind.Warehouse) return k == ColonyCargo.Water ? 0 : Math.Max(6, Limits[(int)k] / 2);
            if (k == ColonyCargo.Organics) return b.kind == BuildingKind.Farm ? 40 : 100;
            if (k == ColonyCargo.Medicine) return 3;
            if (b.kind == BuildingKind.ClayPit || b.kind == BuildingKind.BrickFactory) return 100;
            return k == ColonyCargo.Food || k == ColonyCargo.Enriched ? 24 : 12;
        }

        internal static int Need(ColonyState s, ColonyBuilding b, ColonyCargo k)
        {
            int target = 0;
            switch (b.kind)
            {
                case BuildingKind.Farm:
                    if (k == ColonyCargo.Organics && b.bins[(int)k] <= 15) target = 40;
                    break;
                case BuildingKind.Hospital:
                    if (k == ColonyCargo.Medicine && b.assignedWorkers > 0) target = 3;
                    break;
                case BuildingKind.Preserve:
                    if (k == ColonyCargo.Food && b.captive > 0) target = 6;
                    if (k == ColonyCargo.Fiber && b.captive > 0 && b.husbandry == 3 && b.species == 2)
                        target = 2;
                    break;
                case BuildingKind.BrickPress:
                    if (k == ColonyCargo.Food && b.assignedWorkers > 0 && b.bins[(int)ColonyCargo.Enriched] < 16) target = 12;
                    break;
                case BuildingKind.BrickFactory:
                    if (k == ColonyCargo.Clay) target = 40;
                    break;
                case BuildingKind.PrecisionShop:
                    if (k == ColonyCargo.Materials || k == ColonyCargo.Metal) target = 4;
                    break;
                case BuildingKind.ElectronicsPlant:
                    if (k == ColonyCargo.Parts) target = 6;
                    if (k == ColonyCargo.Metal) target = 3;
                    break;
                case BuildingKind.AssemblyHall:
                    if (k == ColonyCargo.Parts) target = 6;
                    if (k == ColonyCargo.Circuits || k == ColonyCargo.Metal) target = 4;
                    break;
                case BuildingKind.Workshop:
                case BuildingKind.Foundry:
                    if (k == ColonyCargo.Machines && !b.retrofitted) target = 1;
                    if (k == ColonyCargo.Parts && b.retrofitted && b.toolWear >= ColonyBuilding.ToolLife / 2)
                        target = 1;
                    if (k == ColonyCargo.Fiber && b.kind == BuildingKind.Workshop) target = 4;
                    break;
                case BuildingKind.Depot:
                    if (k == ColonyCargo.Vehicles && b.wearCycles < 3) target = 1;
                    break;
                case BuildingKind.Warehouse:
                    if (b.warehouseMode != 2 && Ship(s, k) > Limits[(int)k] * 3 / 4)
                        target = LocalLimit(b, k);
                    break;
            }
            return Math.Max(0, target - b.bins[(int)k]);
        }

        internal static int Available(ColonyState s, ColonyBuilding b, ColonyCargo k)
        {
            int count = Ship(s, k);
            if (b.kind == BuildingKind.Warehouse)
                return Math.Max(0, count - Limits[(int)k] * 3 / 4);
            // Do not feed a preserve or process food before the colony has a full day's reserve.
            if (k == ColonyCargo.Food) return Math.Max(0, count - s.population);
            return count;
        }

        internal static int Export(ColonyState s, ColonyBuilding b, ColonyCargo k)
        {
            int n = b.bins[(int)k];
            if (n <= 0) return 0;
            if (b.kind == BuildingKind.Warehouse)
            {
                if (b.warehouseMode == 1) return 0;
                int goal = b.warehouseMode == 2 ? Limits[(int)k] : Limits[(int)k] / 2;
                return Math.Clamp(goal - Ship(s, k), 0, n);
            }
            bool export = b.kind == BuildingKind.Housing && k == ColonyCargo.Organics && (n >= 15 || s.wasteFifths < 20) ||
                b.kind == BuildingKind.ClayPit && k == ColonyCargo.Clay ||
                b.kind == BuildingKind.BrickFactory && k == ColonyCargo.Bricks ||
                b.kind == BuildingKind.BrickPress && k == ColonyCargo.Enriched ||
                b.kind == BuildingKind.Preserve && (k == ColonyCargo.Fiber && (b.captive == 0 || b.husbandry != 3) ||
                    k == ColonyCargo.Food && b.captive == 0) ||
                b.kind == BuildingKind.PrecisionShop && k == ColonyCargo.Parts ||
                b.kind == BuildingKind.ElectronicsPlant && k == ColonyCargo.Circuits ||
                b.kind == BuildingKind.AssemblyHall && (k == ColonyCargo.Machines || k == ColonyCargo.Vehicles) ||
                b.kind == BuildingKind.Recycling && k == ColonyCargo.Materials;
            return export ? n : 0;
        }

        internal static string Recipe(ColonyBuilding b) => b.kind switch
        {
            BuildingKind.PrecisionShop => "1 металл + 1 стройматериал → 4 детали",
            BuildingKind.ElectronicsPlant => "2 детали + 1 металл → 2 платы",
            BuildingKind.AssemblyHall => b.productionMode == 0 ? "2 детали + 1 плата + 1 металл → 1 станок" :
                "3 детали + 2 платы + 2 металла → 1 машина",
            _ => ""
        };
    }

    public sealed partial class ColonySimulation
    {
        private void AdvanceManufacturing(ColonyBuilding b)
        {
            int[] bins = b.bins;
            if (b.industryWorkersPresent == 0) { b.supplyNote = "Ждёт работника"; return; }
            if (b.kind == BuildingKind.Depot)
            {
                if (b.Served(ServiceKind.Power) && bins[(int)ColonyCargo.Vehicles] > 0 && b.wearCycles < 3)
                {
                    bins[(int)ColonyCargo.Vehicles]--;
                    b.wearCycles++;
                    gridDirty = true;
                }
                return;
            }
            if (ColonyDevelopment.IsFactory(b.kind))
            {
                if (!b.retrofitted && bins[(int)ColonyCargo.Machines] > 0)
                {
                    bins[(int)ColonyCargo.Machines]--;
                    b.retrofitted = true;
                    b.toolWear = 0;
                }
                if (b.retrofitted && b.toolWear >= ColonyBuilding.ToolLife && bins[(int)ColonyCargo.Parts] > 0)
                {
                    bins[(int)ColonyCargo.Parts]--;
                    b.toolWear = 0;
                    b.repairedTools++;
                }
                if (b.kind == BuildingKind.Workshop && bins[(int)ColonyCargo.Fiber] >= 2 &&
                    b.productStock + 2 <= CargoStock.ProductLimit)
                {
                    bins[(int)ColonyCargo.Fiber] -= 2;
                    b.productStock += 2;
                    State.today.materialsIn += 2;
                }
                return;
            }
            if (!b.Served(ServiceKind.Power)) { b.supplyNote = "Нет электричества"; return; }
            bool parts = b.kind == BuildingKind.PrecisionShop;
            bool chips = b.kind == BuildingKind.ElectronicsPlant;
            bool vehicle = !parts && !chips && b.productionMode != 0;
            ColonyCargo output = parts ? ColonyCargo.Parts : chips ? ColonyCargo.Circuits :
                vehicle ? ColonyCargo.Vehicles : ColonyCargo.Machines;
            int units = parts ? 4 : chips ? 2 : 1;
            if (bins[(int)output] + units > CargoStock.LocalLimit(b, output))
            { b.supplyNote = "Заполнен выходной склад"; return; }
            int metal = vehicle ? 2 : 1;
            int components = parts ? 0 : vehicle ? 3 : 2;
            int boards = parts || chips ? 0 : vehicle ? 2 : 1;
            if (bins[(int)ColonyCargo.Metal] < metal || bins[(int)ColonyCargo.Parts] < components ||
                bins[(int)ColonyCargo.Circuits] < boards || (parts && bins[(int)ColonyCargo.Materials] < 1))
            { b.supplyNote = "Ожидает поставку"; return; }
            if (parts) { bins[(int)ColonyCargo.Materials]--; State.today.materialsOut++; }
            bins[(int)ColonyCargo.Metal] -= metal;
            State.today.metalOut += metal;
            bins[(int)ColonyCargo.Parts] -= components;
            bins[(int)ColonyCargo.Circuits] -= boards;
            bins[(int)output] += units;
            State.frontier.made[(int)output] += units;
            b.supplyNote = "Выпуск за такт · " + units;
            State.frontier.emissions += vehicle ? 2 : 1;
        }
    }
}
