using System;

namespace ColonyPrototype
{
    public sealed partial class ColonySimulation
    {
        private void AdvanceWeather()
        {
            if (State.tick % TicksPerDay != 0) return;
            FrontierState f = State.frontier;
            PlanetEvent weather = FrontierState.Weather(State.tick);
            f.crisisSite = 0;
            if (weather == PlanetEvent.SilverStorm)
            {
                var exposed = State.soil.brokenCells.FindAll(cell => !State.soil.IsProtected(cell));
                int count = Math.Min(5, exposed.Count);
                for (int i = 0; i < count; i++)
                {
                    long cell = exposed[exposed.Count - 1 - i * exposed.Count / count];
                    State.soil.clouds.Add(new SilverDust { x = (int)cell, z = (int)(cell >> 32),
                        radius = 2.8f, secondsLeft = 24f });
                }
                if (count > 0) NotifyDust("Буря подняла серебряную пыль.");
            }
            if (weather != PlanetEvent.Subsidence) return;
            ColonyBuilding site = State.buildings.Find(b => b.IsComplete && b.kind == BuildingKind.Quarry &&
                !b.surfaceFoundation && b.industryWorkersPresent > 0);
            if (site == null) return;
            f.crisisSite = site.id;
            f.crisisX = site.x;
            f.crisisZ = site.z;
            site.subsidedUntil = State.tick + TicksPerDay;
            var survey = new SoilSurvey();
            survey.Clear();
            survey.Sample(State.soil, terrain, site.x, site.z, 1.2f);
            if (survey.Hazard) { ReleaseDust(survey); RefreshPlannedCuts(); }
            else
            {
                State.soil.EmitMiningDust(site.Footprint);
                NotifyDust("Просадка грунта в шахте.");
            }
            State.eventText = $"В шахте №{site.id} просел грунт. Работы остановлены на сутки.";
        }

        private void AdvanceFrontier()
        {
            FrontierState f = State.frontier;
            bool daily = State.tick % TicksPerDay == 0;
            if (daily)
            {
                f.packBonus = f.dustBonus = f.filterBonus = 0;
                f.natureReport = "";
            }
            foreach (ColonyBuilding b in State.buildings)
            {
                if (!b.IsComplete) continue;
                if (ColonyDevelopment.IsFactory(b.kind) || CargoStock.Factory(b.kind) || b.kind == BuildingKind.Depot)
                    AdvanceManufacturing(b);
                if (daily && b.kind == BuildingKind.Preserve) TendHerd(b);
            }
            if (!daily) return;
            f.packBonus = Math.Min(20, f.packBonus);
            f.dustBonus = Math.Min(6, f.dustBonus);
            f.filterBonus = Math.Min(12, f.filterBonus);
            State.border.riverPollution = Math.Max(0, State.border.riverPollution - f.filterBonus);
            State.border.contamination = Math.Max(0, State.border.contamination - f.dustBonus);
            f.lastEmissions = f.emissions;
            f.emissions = 0;
            int newCuts = Math.Max(0, State.soil.brokenCells.Count - f.lastCuts);
            f.lastCuts = State.soil.brokenCells.Count;
            int pollution = Math.Min(16, f.lastEmissions / 3 + newCuts / 3);
            if (State.society.charter == 1) pollution /= 2;
            if (f.path == 5) pollution += 3;
            State.border.contamination = Math.Min(60, State.border.contamination + pollution);
            int dirty = 0;
            foreach (ColonyBuilding b in State.buildings)
            {
                if (!b.IsComplete) continue;
                int region = FrontierState.Region(b.Footprint.X);
                if (b.refuse >= 12) f.residue[region]++;
                if (b.industryWorkersPresent <= 0 || !(CargoStock.Factory(b.kind) ||
                    ColonyDevelopment.IsFactory(b.kind) || b.kind == BuildingKind.Quarry)) continue;
                f.residue[region] += b.Served(ServiceKind.Refuse) ? 1 : 2;
                if (logistics.ByRiver(b.x, b.z, 6f) && !b.Served(ServiceKind.Sewer)) dirty++;
            }
            State.border.riverPollution = Math.Min(50, State.border.riverPollution + dirty * 4);
            CycleHabitats();
        }

        private void CycleHabitats()
        {
            FrontierState f = State.frontier;
            PlanetEvent weather = FrontierState.Weather(State.tick);
            int years = FrontierState.Day(State.tick) / 12;
            f.migrations = 0;
            if (weather == PlanetEvent.Bloom) f.bloomCycles++;
            int[] movement = new int[12];
            for (int d = 0; d < 3; d++)
            {
                int recovery = 4 + (weather == PlanetEvent.Bloom ? 13 : 0) +
                    (f.path == 3 ? 3 : 0) + (State.tick < f.civicUntil ? 6 : 0) +
                    (State.society.charter == 1 ? 2 : 0);
                int harm = Math.Min(14, f.residue[d]) + State.border.riverPollution / 8 +
                    State.border.contamination / 12 + (weather == PlanetEvent.SilverStorm ? 3 : 0);
                f.vegetation[d] = Math.Clamp(f.vegetation[d] + recovery - harm, 0, 100);
                f.residue[d] = 0;
            }
            for (int d = 0; d < 3; d++)
            for (int k = 0; k < 4; k++)
            {
                int index = d * 4 + k;
                int count = f.wild[index];
                if (count == 0) continue;
                int quality = f.vegetation[d] - (k == 1 ? State.border.riverPollution : 0);
                if (quality < 25) count = Math.Max(0, count - 2);
                else if (count >= 2 && count < 4 + quality / 5 && quality > 50)
                    count += weather == PlanetEvent.Bloom ? 2 : 1;
                f.wild[index] = count;
                if (count < 2 || (weather != PlanetEvent.Migration && quality >= 45)) continue;
                int dest = weather == PlanetEvent.Migration ? (years + k + 1) % 3 : d;
                if (quality < 45)
                    for (int i = 0; i < 3; i++)
                        if (f.vegetation[i] > f.vegetation[dest]) dest = i;
                if (dest == d) continue;
                int moving = Math.Max(1, count / 3);
                movement[index] -= moving;
                movement[dest * 4 + k] += moving;
                f.migrations += moving;
            }
            for (int i = 0; i < movement.Length; i++) f.wild[i] += movement[i];
            f.lostSpecies = 0;
            for (int k = 0; k < 4; k++)
                if (f.WildCount(k) == 0 && !State.buildings.Exists(b => b.kind == BuildingKind.Preserve &&
                    b.captive > 0 && b.species == k)) f.lostSpecies++;
            if (f.migrations > 0) f.natureReport += $" Сменили район · {f.migrations} особей.";
            if (f.lostSpecies > 0) f.natureReport += $" Исчезло видов · {f.lostSpecies}.";
            if (f.natureReport.Length == 0) f.natureReport = "За сутки миграций и потерь стад нет.";
        }

        private void ReleaseHerd(ColonyBuilding b)
        {
            int index = FrontierState.Region(b.Footprint.X) * 4 + b.species;
            State.frontier.wild[index] += b.captive;
            b.captive = b.trained = b.lostFeedDays = b.lastAnimalYield = b.husbandry = 0;
            b.supplyNote = "Питомник свободен";
        }

        private bool ManageHerd(ColonyBuilding b, int option, out string error)
        {
            if (b.kind != BuildingKind.Preserve) return Reject("Нужен питомник.", out error);
            if (option >= 0 && option < 4)
            {
                if (b.captive > 0) return Reject("Сначала выпустите текущее стадо.", out error);
                if (b.industryWorkersPresent == 0) return Reject("Дождитесь смотрителя.", out error);
                if (option == 1 && !logistics.ByRiver(b.x, b.z, 8f) && !b.Served(ServiceKind.Water))
                    return Reject("Речным гребням нужен берег в 8 клетках или водопровод.", out error);
                int index = FrontierState.Region(b.Footprint.X) * 4 + option;
                if (State.frontier.wild[index] < 2) return Reject("В этом районе не осталось пары.", out error);
                State.frontier.wild[index] -= 2;
                b.species = option;
                b.captive = 2;
                b.husbandry = b.trained = b.lostFeedDays = b.lastAnimalYield = 0;
                b.supplyNote = "Пара в питомнике. Нужен корм.";
            }
            else if (b.captive <= 0) return Reject("Питомник пуст.", out error);
            else if (option == 7) ReleaseHerd(b);
            else if (option == 8 && b.species == 2) b.husbandry = 3;
            else if (option >= 4 && option <= 6) b.husbandry = option - 4;
            else return Reject("Неизвестный режим питомника.", out error);
            State.eventText = $"Питомник №{b.id} · " + (b.captive == 0 ? "стадо выпущено" : FrontierState.Animals[b.species]);
            return Accept(out error);
        }

        private void TendHerd(ColonyBuilding b)
        {
            b.lastAnimalYield = 0;
            if (b.captive == 0) return;
            FrontierState f = State.frontier;
            bool river = b.species != 1 || b.Served(ServiceKind.Water) || logistics.ByRiver(b.x, b.z, 8f);
            int feed = (b.captive + 2) / 3;
            if (b.industryWorkersPresent == 0 || !river || b.bins[(int)ColonyCargo.Food] < feed)
            {
                b.supplyNote = b.industryWorkersPresent == 0 ? "Нет смотрителя" : !river ? "Нет воды" : "Нет корма";
                if (++b.lostFeedDays >= 2)
                {
                    b.lostFeedDays = 0;
                    b.captive--;
                    f.natureReport += $" Питомник №{b.id} потерял особь.";
                }
                return;
            }
            b.lostFeedDays = 0;
            b.bins[(int)ColonyCargo.Food] -= feed;
            State.today.basicOut += feed;
            if (b.trained < 2)
            {
                b.trained++;
                b.supplyNote = b.trained == 2 ? "Приручены" : "Привыкание · 1/2";
                return;
            }
            int output = b.captive * (b.husbandry == 1 ? 2 : 1) + (f.path == 3 ? 2 : 0);
            if (b.husbandry == 3 && b.species == 2)
            {
                int fiber = (int)ColonyCargo.Fiber;
                int n = b.bins[fiber] == 0 ? 0 : State.soil.CoverGround(b, Math.Min(4, output * 2));
                if (n == 0)
                {
                    b.supplyNote = b.bins[fiber] == 0 ? "Ждём волокно" : "Нет открытых участков без пыли";
                    return;
                }
                b.bins[fiber]--;
                b.lastAnimalYield = n;
                int region = FrontierState.Region(b.Footprint.X);
                f.vegetation[region] = Math.Min(100, f.vegetation[region] + n);
                f.dustBonus += 1;
                b.supplyNote = $"Защищено от ветра · {n} клеток";
                f.natureReport += $" {FrontierState.Regions[region]} · укрыто клеток {n}.";
                return;
            }
            if (b.husbandry == 2) output = 0;
            if (b.species == 0)
            {
                output = Math.Min(output, Math.Max(0, 12 - b.bins[(int)ColonyCargo.Fiber]));
                b.bins[(int)ColonyCargo.Fiber] += output;
                f.made[(int)ColonyCargo.Fiber] += output;
            }
            else if (b.species == 1) f.filterBonus += output;
            else if (b.species == 2) f.dustBonus += output;
            else f.packBonus += output * 2;
            b.lastAnimalYield = output;
            b.supplyNote = b.husbandry == 2 ? "Разведение" : output == 0 ? "Заполнен склад" : "Стадо активно";
            int day = FrontierState.Day(State.tick);
            if (b.husbandry == 1 && day % 2 == 0 && output > 0)
            {
                b.captive--;
                f.natureReport += $" Перегрузка в питомнике №{b.id} · потеря особи.";
            }
            else if (b.husbandry != 1 && b.captive >= 2 && b.captive < 8 &&
                (b.husbandry == 2 || day % 4 == 0)) b.captive++;
        }
    }
}
