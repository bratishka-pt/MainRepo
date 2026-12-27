using System;
using System.Collections.Generic;
using System.Numerics;

namespace ColonyPrototype
{
    internal sealed partial class ColonyCombat
    {
        private void SeedSettlements()
        {
            var path = new List<Vector2>();
            for (int sector = 0; sector < 3; sector++)
            {
                Vector2 direction = sector == 0 ? Vector2.UnitY : sector == 1 ? Vector2.UnitX : -Vector2.UnitX;
                for (int attempt = 0; attempt < 18; attempt++)
                {
                    Vector2 candidate = Base + direction * (40 - attempt) +
                        new Vector2(direction.Y, direction.X) * ((attempt % 5 - 2) * 4);
                    int x = Round(candidate.X), z = Round(candidate.Y);
                    if (!Open(candidate) || !logistics.FieldPath(HomeX, HomeZ, x, z, path)) continue;
                    if (state.buildings.Exists(b => Vector2.DistanceSquared(Door(b), candidate) < 25)) continue;
                    World.settlements.Add(new Settlement { x = x, z = z, riverside = logistics.ByRiver(x, z, 22f), population = 22 + sector * 3 });
                    break;
                }
            }
        }

        internal void DiscoverVein(Settlement town)
        {
            if (town.surveyed) return;
            Vector2 middle = Vector2.Lerp(Base, new Vector2(town.x, town.z), 0.52f);
            var path = new List<Vector2>();
            Vector2 point = Nearby(new Vector2(Round(middle.X), Round(middle.Y)));
            if (logistics.FieldPath(HomeX, HomeZ, town.x, town.z, path) && path.Count > 2)
                point = path[path.Count / 2];
            town.veinX = Round(point.X);
            town.veinZ = Round(point.Y);
            town.oreLeft = 80 + Math.Abs(town.x * 17 + town.z * 31) % 41;
            town.surveyed = true;
        }

        internal void SecureVeins()
        {
            foreach (Settlement town in World.settlements)
            {
                if (!town.surveyed || town.oreLeft <= 0) continue;
                town.contested = town.covered = false;
                foreach (ColonyFighter f in Battle.fighters)
                {
                    if (f.health <= 0 || f.fleeing || !town.InRange(f.x, f.z)) continue;
                    if (f.attacker) town.contested = true;
                    else if (f.health > 50 && !f.admitted && f.Current?.action == FieldAction.Guard &&
                        (f.meals > 0 || f.suppliedUntil > state.tick)) town.covered = true;
                }
                if (!town.covered)
                    foreach (ColonyBuilding post in state.buildings)
                    {
                        if (post.kind != BuildingKind.Outpost || !post.IsComplete ||
                            !town.InRange(post.Footprint.X, post.Footprint.Z)) continue;
                        if (logistics.ReadyAtPost(post)) { town.covered = true; break; }
                    }
                bool secured = town.secured;
                town.hold = town.contested ? 0 : town.covered ? Math.Min(Settlement.HoldTicks, town.hold + 1) :
                    town.secured ? Math.Max(0, town.hold - 1) : 0;
                town.secured = town.hold >= Settlement.HoldTicks || (town.secured && town.hold > 0);
                if (secured != town.secured)
                    World.report = $"Жила {town.veinX}, {town.veinZ} · " +
                        (town.secured ? "добыча усилена." : "охрана потеряна, действует обычная добыча.");
            }
        }

        internal void EconomyTick()
        {
            foreach (ColonyPerson p in state.logistics.people)
            {
                if (p.detached || !p.Serving) continue;
                p.fatigue = Math.Max(0, p.fatigue - (p.resting ? 35 : 12));
                p.morale = Math.Min(100, p.morale + (p.resting ? 20 : 6) + (state.frontier.guardUntil > state.tick ? 4 : 0) + (state.society.charter == 3 ? 5 : 0) + (logistics.PostFor(p)?.Served(ServiceKind.Comms) == true ? 3 : 0));
            }
            if (World.settlements.Count == 0) SeedSettlements();
            int newBreaks = Math.Max(0, state.soil.brokenCells.Count - World.lastBreaks);
            World.lastBreaks = state.soil.brokenCells.Count;
            World.contamination = Math.Clamp(World.contamination + Math.Min(12, newBreaks) +
                state.soil.clouds.Count * 2 - 1, 0, 60);
            World.riverPollution = Math.Max(0, World.riverPollution - (state.society.charter == 1 ? 3 : 1));
            World.storm = FrontierState.Weather(state.tick) == PlanetEvent.SilverStorm;
            int industry = 0;
            foreach (ColonyBuilding b in state.buildings)
                if (b.IsComplete && (ColonyDevelopment.IsIndustry(b.kind) || b.kind == BuildingKind.ClayPit)) industry++;
            World.unrest = Math.Min(100, state.population / 3 + industry * 3 + World.contamination);
            if (state.tick % ColonySimulation.TicksPerDay != 0) return;
            if (!World.trading && !World.storm && World.settlements.Count > 1)
                DispatchCaravan();
            foreach (Settlement s in World.settlements)
            {
                int encroachment = 0;
                foreach (ColonyBuilding site in state.buildings)
                    if (Vector2.DistanceSquared(new Vector2(s.x, s.z), Door(site)) < (s.Radius + 5) * (s.Radius + 5))
                        encroachment += 5;
                int pollution = s.riverside ? World.riverPollution : 0;
                s.food = Math.Clamp(s.food + 9 + s.industry - s.population / 4 - (World.contamination + pollution) / 6, 0, 120);
                s.ore = Math.Min(100, s.ore + 1 + s.population / 12);
                if (s.surveyed && !s.secured && !s.contested && s.oreLeft > 0 && s.ore < 100)
                {
                    int taken = Math.Min(100 - s.ore, Math.Min(2, s.oreLeft));
                    s.oreLeft -= taken;
                    s.ore += taken;
                }
                if (s.ore >= 22 && s.industry < 6) { s.ore -= 18; s.industry++; }
                if (s.food >= 15 && s.population + s.committed < 55) { s.food -= 2; s.population++; }
                else if (s.food == 0) s.population = Math.Max(8, s.population - 1);
                int target = 10 + World.unrest + pollution + encroachment + s.industry * 2 + World.occupation - (state.frontier.path == 4 ? 25 : 0)
                    - (state.society.charter == 2 && state.society.missionUntil >= state.tick ? 12 : 0);
                s.tension = Math.Clamp(s.tension + Math.Clamp(target - s.tension, -3, 5), 0, 100);
            }
        }

        // Local trade transfers finite stock. The caravan can be delayed by blocked terrain and dust.
        private void DispatchCaravan()
        {
            int from = state.tick / ColonySimulation.TicksPerDay % World.settlements.Count;
            int to = (from + 1) % World.settlements.Count;
            Settlement origin = World.settlements[from], destination = World.settlements[to];
            int food = Math.Min(5, Math.Max(0, Math.Min(origin.food - 12, 120 - destination.food)));
            int ore = Math.Min(3, Math.Max(0, Math.Min(origin.ore - 3, 100 - destination.ore)));
            if (food + ore == 0) return;
            origin.food -= food;
            origin.ore -= ore;
            World.trading = true;
            World.tradeFrom = from;
            World.tradeTo = to;
            World.tradeFood = food;
            World.tradeOre = ore;
            World.tradeX = origin.x;
            World.tradeZ = origin.z;
            World.tradeBlocked = 0;
            paths.Remove(int.MinValue);
        }

        internal bool AdvanceCaravan(float seconds)
        {
            if (!World.trading || World.storm) return false;
            Settlement town = World.settlements[World.tradeTo];
            Vector2 at = new Vector2(World.tradeX, World.tradeZ);
            bool arrived = Travel(int.MinValue, ref at, new Vector2(town.x, town.z), seconds * (state.frontier.path == 4 ? 2f : 1.4f), out bool blocked);
            World.tradeX = at.X;
            World.tradeZ = at.Y;
            World.tradeBlocked = blocked ? World.tradeBlocked + seconds : 0;
            if (arrived)
            {
                town.food = Math.Min(120, town.food + World.tradeFood);
                town.ore = Math.Min(100, town.ore + World.tradeOre);
                World.trading = false;
            }
            else if (World.tradeBlocked >= 20f && World.tradeFrom != World.tradeTo)
            {
                World.tradeTo = World.tradeFrom;
                World.tradeBlocked = 0;
            }
            return !blocked || World.tradeBlocked == 0;
        }

        internal void Plan()
        {
            if (World.planned || World.settlements.Count == 0) return;
            int count = state.raidsSurvived + state.raidBreaches;
            int index = -1;
            int best = int.MinValue;
            for (int i = 0; i < World.settlements.Count; i++)
            {
                Settlement candidate = World.settlements[i];
                if (candidate.Mobilizable(state.tick) == 0) continue;
                int score = candidate.tension + candidate.food / 4 + candidate.ore / 3 + (i == count % World.settlements.Count ? 9 : 0);
                if (score > best) { best = score; index = i; }
            }
            if (index < 0)
            {
                state.nextRaidTick = state.tick + ColonySimulation.TicksPerDay + ColonySimulation.RaidWarningTicks;
                state.raidStrength = 0;
                World.report = "На границе тихо. Соседи связаны перемирием или восстанавливают запасы.";
                return;
            }
            World.source = index;
            Settlement source = World.settlements[index];
            state.incomingSector = source.z - HomeZ >= Math.Abs(source.x - HomeX) ? 0 : source.x > HomeX ? 1 : 2;
            World.incident = (Incident)(count % 7);
            if (count > 1 && source.tension >= 80 && count % 3 == 2) World.incident = Incident.Offensive;
            state.raidStrength = Math.Clamp(3 + source.industry + source.tension / 16 + Math.Min(4, count)
                + (World.incident == Incident.Offensive ? 4 : 0) - World.relief, 2, 18);
            state.raidStrength = Math.Min(state.raidStrength, 2 * source.Mobilizable(state.tick));
            World.relief = 0;
            state.raidArea.tiles.Clear();
            if (World.incident != Incident.Offensive)
                logistics.TryMarkRaidArea(state.incomingSector, out _);
            Vector2 point = Nearby(Base + new Vector2(0, 4));
            if (state.raidArea.tiles.Count > 0)
            {
                ColonyTrail tile = state.raidArea.tiles[state.raidArea.tiles.Count / 2];
                point = new Vector2(tile.x, tile.z);
            }
            Vector2 outside = Nearby(Vector2.Lerp(Base, new Vector2(source.x, source.z), 0.53f));
            World.civilian = 0;
            if (World.incident == Incident.Evacuation)
            {
                float farthest = 3;
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if (p.Serving || p.detached || p.pitId != 0 || p.resting || p.cargo != 0 || p.job == ColonyJob.Doctor) continue;
                    float distance = Vector2.Distance(Base, Location(p));
                    if (distance <= farthest) continue;
                    World.civilian = p.id;
                    farthest = distance;
                    point = Nearby(Location(p));
                }
                if (World.civilian == 0) World.incident = Incident.Rescue;
            }
            if (World.incident == Incident.Dispute || World.incident == Incident.Rescue ||
                World.incident == Incident.Convoy) point = outside;
            if (World.incident == Incident.Offensive) point = Nearby(Base, 1);
            if (World.incident != Incident.Raid && World.incident != Incident.Blockade) state.raidArea.tiles.Clear();
            World.x = Round(point.X);
            World.z = Round(point.Y);
            if (state.raidArea.tiles.Count == 0)
                state.raidArea.tiles.Add(new ColonyTrail { x = World.x, z = World.z });
            World.planned = true;
            World.progress = World.waiting = World.contact = 0;
            World.met = World.succeeded = World.retreat = World.moving = false;
            World.report = World.Title + ". " + World.Goal;
        }

        internal bool Begin()
        {
            Plan();
            if (!World.planned) return false;
            Settlement s = World.settlements[World.source];
            int count = Math.Min((state.raidStrength + 1) / 2, s.Mobilizable(state.tick));
            if (count < 1)
            {
                World.planned = false;
                World.civilian = 0;
                state.raidArea.tiles.Clear();
                state.raidStrength = 0;
                World.report = "Выход сорван. Поселение не смогло снарядить отряд.";
                return false;
            }
            s.committed = count;
            s.population -= count;
            foreach (ColonyFighter f in Battle.fighters) f.incidentShots = f.shot;
            Battle.active = true;
            Battle.defenderLosses = Battle.attackerLosses = 0;
            s.food -= count * 2;
            s.ore -= count;
            for (int i = 0; i < count; i++)
            {
                Vector2 origin = Nearby(new Vector2(s.x, s.z), i);
                Battle.fighters.Add(new ColonyFighter { id = --nextRaiderId, attacker = true, health = 80,
                    slot = i, x = origin.X, z = origin.Y, facingZ = -1 });
            }
            if (World.Escort)
            {
                bool outbound = World.incident == Incident.Convoy;
                World.moving = true;
                World.travellerX = outbound ? HomeX : World.x;
                World.travellerZ = outbound ? HomeZ : World.z;
                World.endX = outbound ? World.x : HomeX;
                World.endZ = outbound ? World.z : HomeZ;
                paths.Remove(0);
            }
            if (World.incident == Incident.Blockade)
            {
                state.raidArea.opensAtTick = state.tick + 12;
                logistics.RefreshRaidObstacles();
            }
            RefreshCounts();
            return true;
        }

        private bool StepOpponent(ColonyFighter f, float dt)
        {
            Settlement town = World.settlements[World.source];
            Vector2 target = World.retreat ? new Vector2(town.x, town.z) : Goal;
            bool arrived = Walk(f, Nearby(target, f.slot), 2.15f, dt);
            f.stalled = f.blocked ? f.stalled + dt : 0;
            return World.retreat && (arrived || f.stalled > 8);
        }

        private void Traveller(float dt)
        {
            Vector2 at = new Vector2(World.travellerX, World.travellerZ);
            ColonyPerson civilian = Person(World.civilian);
            if (World.incident == Incident.Evacuation)
            {
                if (civilian == null || civilian.Serving) { World.moving = false; return; }
                at = Location(civilian);
            }
            World.met = Battle.fighters.Exists(f => !f.attacker && !f.Casualty &&
                Vector2.DistanceSquared(f.Position, at) < 25f);
            if (World.met)
            {
                if (World.incident != Incident.Evacuation)
                    Travel(0, ref at, new Vector2(World.endX, World.endZ), dt * 1.65f, out _);
                World.succeeded = Vector2.DistanceSquared(at, new Vector2(World.endX, World.endZ)) <= 2.25f;
            }
            World.travellerX = at.X;
            World.travellerZ = at.Y;
        }

        private BattleResult ResolveIncident(float dt)
        {
            if (World.retreat)
            {
                if (Battle.attackersAlive > 0) return BattleResult.Fighting;
                return (BattleResult)World.outcome;
            }
            if (World.moving) Traveller(dt);
            int guards = 0, rivals = 0;
            foreach (ColonyFighter f in Battle.fighters)
            {
                if (f.Casualty || Vector2.DistanceSquared(f.Position, Goal) > 16f) continue;
                if (f.attacker) rivals++;
                else if (!f.fleeing) guards++;
            }
            World.waiting += dt;
            if (rivals > 0 || Battle.attackerLosses > 0) World.contact += dt;
            float rate = rivals == 0 && guards == 0 ? 0 : Math.Sign(guards - rivals);
            if (rivals > 0 || World.contact > 0 || World.incident == Incident.Blockade || World.incident == Incident.Dispute ||
                World.Escort) World.progress = Math.Clamp(World.progress + rate * dt, -12f, 12f);
            BattleResult result = BattleResult.Fighting;
            if (World.succeeded) result = BattleResult.Repelled;
            else if (World.Escort && (!World.moving || World.waiting > 110))
                result = Battle.attackersAlive == 0 || World.met ? BattleResult.Partial : BattleResult.Breach;
            else if (!World.Escort && Battle.attackersAlive == 0)
                result = BattleResult.Repelled;
            else if (World.progress <= -12)
                result = World.Escort && World.met ? BattleResult.Partial : BattleResult.Breach;
            else if (!World.Escort && World.progress >= 12 &&
                     (World.contact > 4 || World.incident == Incident.Dispute || World.incident == Incident.Blockade))
                result = BattleResult.Repelled;
            else if (World.storm || World.waiting > 140 || (!World.Escort && World.contact > 60))
                result = BattleResult.Partial;
            if (result == BattleResult.Fighting) return result;
            World.moving = false;
            World.retreat = true;
            World.outcome = (int)result;
            World.report = "Столкновение завершено. Местные возвращаются в поселение.";
            foreach (ColonyFighter f in Battle.fighters)
            {
                if (f.attacker) { f.stalled = 0; continue; }
                if (f.Casualty) continue;
                ColonyPerson p = Person(f.id);
                if (p != null && (f.shot > f.incidentShots || Vector2.DistanceSquared(Goal, f.Position) < 36)) p.experience++;
                if (f.automatic) Recall(f);
            }
            return Battle.attackersAlive == 0 ? result : BattleResult.Fighting;
        }

        internal void Finish(BattleResult result)
        {
            Settlement town = World.settlements[World.source];
            // Legacy battles did not remove the deployed population on departure.
            town.population = Math.Max(8, town.population + town.committed - Battle.attackerLosses);
            town.committed = 0;
            town.remobilizeAt = state.tick + ColonySimulation.TicksPerDay + Battle.attackerLosses;
            bool won = result == BattleResult.Repelled;
            bool partial = result == BattleResult.Partial;
            if (partial) World.partialCount++;
            if (won || partial) state.raidsSurvived++;
            else state.raidBreaches++;
            if (World.incident == Incident.Dispute)
            {
                World.occupation = Math.Clamp(World.occupation + (won ? -4 : partial ? 0 : 4), -12, 12);
                World.controlled = won ? 1 : partial ? 0 : -1;
                town.control = Math.Clamp(town.control + World.controlled * 3, -6, 6);
                World.reclaim = 0;
                World.startX = World.x;
                World.startZ = World.z;
            }
            if (World.incident == Incident.Convoy && won)
            {
                logistics.ReceiveShipment(ColonyCargo.Materials, 6);
                state.today.materialsIn += 6;
                World.suppliesDelivered++;
            }
            if (World.incident == Incident.Rescue && won) { state.blueprints++; state.today.blueprintsIn++; }
            if (World.incident == Incident.Evacuation)
                state.satisfaction = Math.Clamp(state.satisfaction + (won ? 4 : partial ? -2 : -8), 0, 100);
            if (World.incident == Incident.Offensive && !won)
            {
                int lost = Math.Min(state.food, partial ? 2 : 8);
                state.food -= lost;
                state.today.basicOut += lost;
            }
            World.report = World.Title + (won ? " · задача выполнена" : partial ? " · частичный успех" : " · прорыв") +
                $" · потери {Battle.defenderLosses} / {Battle.attackerLosses}.";
            World.planned = World.moving = World.retreat = World.met = false;
            World.civilian = 0;
            Battle.active = false;
            state.nextRaidTick = state.tick + Math.Clamp(11 - town.tension / 18 + (town.food < 10 ? 2 : 0), 5, 13);
        }
    }
}
