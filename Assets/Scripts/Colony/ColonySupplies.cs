using System;

namespace ColonyPrototype
{
    public sealed partial class ColonyLogistics
    {
        private bool TrySupplyTrip(Walker w)
        {
            if (w.Person.cargo > 0) { w.Delivery = Delivery.ReturnToWarehouse; return true; }
            int n = state.buildings.Count;
            for (int pass = 0; pass < 3; pass++)
            for (int j = 0; j < n; j++)
            {
                int index = (j + w.LastSupply) % n;
                ColonyBuilding b = state.buildings[index];
                if (!b.IsComplete || !UsesSupplies(b.kind)) continue;
                bool warehouse = b.kind == BuildingKind.Warehouse;
                for (int i = 0; i < CargoStock.Count; i++)
                {
                    var k = (ColonyCargo)i;
                    int send = CargoStock.Export(state, b, k);
                    bool outgoing = send > 0;
                    if (outgoing)
                    {
                        if (CargoStock.Room(state, k) <= 0) continue;
                    }
                    else if (CargoStock.Need(state, b, k) <= 0 || CargoStock.Available(state, b, k) <= 0) continue;
                    bool food = k == ColonyCargo.Food || k == ColonyCargo.Enriched;
                    bool critical = k == ColonyCargo.Medicine && b.kind == BuildingKind.Hospital && b.bins[i] == 0 ||
                        k == ColonyCargo.Organics && (b.kind == BuildingKind.Farm && b.bins[i] < 10 ||
                            b.kind == BuildingKind.Housing && state.wasteFifths < 10);
                    int priority = critical || food && outgoing && state.food + state.enrichedFood <= state.population ? 0 :
                        warehouse && !outgoing ? 2 : 1;
                    if (priority != pass) continue;
                    if (walkers.Exists(other => other != w && other.DeliverySite == b &&
                        other.SupplyKind == k && (other.Delivery == Delivery.BinPickup ||
                        other.Delivery == Delivery.BinLoad || other.Delivery == Delivery.BinDrop))) continue;
                    var survey = new Walker { Cell = Landing };
                    if (!PrepareRoute(survey, Index(b), b) ||
                        !(outgoing ? PrepareRoute(w, Index(b), b) : PrepareRoute(w, Landing))) continue;
                    w.LastSupply = (index + 1) % n;
                    w.SupplyKind = k;
                    w.DeliverySite = b;
                    w.Delivery = outgoing ? Delivery.BinPickup : Delivery.BinLoad;
                    SetCourierStatus(w, CityGrid.Name(state, b.id) + (outgoing ? " → корабль · " : " ← корабль · ") + CargoName(k));
                    return true;
                }
            }
            return false;
        }

        internal static bool UsesSupplies(BuildingKind kind) =>
            CargoStock.Factory(kind) || ColonyDevelopment.IsFactory(kind) || kind == BuildingKind.Warehouse ||
            kind == BuildingKind.Farm || kind == BuildingKind.Hospital || kind == BuildingKind.Housing ||
            kind == BuildingKind.Preserve || kind == BuildingKind.ClayPit || kind == BuildingKind.BrickFactory ||
            kind == BuildingKind.BrickPress || kind == BuildingKind.Recycling || kind == BuildingKind.Depot;

        private bool FinishSupply(Walker w, int capacity)
        {
            ColonyBuilding b = w.DeliverySite;
            if (b == null || !b.IsComplete) { ResetDelivery(w); return false; }
            ColonyCargo k = w.SupplyKind;
            int index = (int)k;
            if (w.Delivery == Delivery.BinPickup)
            {
                int count = Math.Min(capacity, Math.Min(CargoStock.Export(state, b, k), CargoStock.Room(state, k)));
                b.bins[index] -= count;
                return LoadForWarehouse(w, k, count);
            }
            if (w.Delivery == Delivery.BinLoad)
            {
                int count = Math.Min(capacity, Math.Min(CargoStock.Available(state, b, k), CargoStock.Need(state, b, k)));
                if (count <= 0) { ResetDelivery(w); return false; }
                CargoStock.Change(state, k, -count);
                w.Person.cargoKind = k;
                w.Person.cargo = count;
                w.Delivery = Delivery.BinDrop;
                return true;
            }
            int delivered = Math.Min(w.Person.cargo, CargoStock.Need(state, b, k));
            // The central balance already includes this withdrawal. Complete the reserved
            // shipment even if the remaining stock is now below the export threshold.
            if (b.kind == BuildingKind.Warehouse && b.warehouseMode != 2)
                delivered = Math.Min(w.Person.cargo, Math.Max(0, CargoStock.LocalLimit(b, k) - b.bins[index]));
            b.bins[index] += delivered;
            w.Person.cargo -= delivered;
            if (w.Person.cargo > 0) ResetDelivery(w);
            else ClearBag(w);
            return true;
        }

        internal void ReceiveShipment(ColonyCargo k, int amount)
        {
            int stored = Math.Min(amount, CargoStock.Room(state, k));
            CargoStock.Change(state, k, stored);
            if (amount > stored) DropIndustryCargo(Landing, k, amount - stored);
        }

        internal void LeaveClay(ColonyBuilding pit, int amount) => DropIndustryCargo(Index(pit), ColonyCargo.Clay, amount);

        internal void ReportSalvage()
        {
            Array.Clear(state.frontier.dropped, 0, CargoStock.Count);
            foreach (CargoPile pile in industrySalvage) state.frontier.dropped[(int)pile.Kind] += pile.Amount;
        }
    }
}
