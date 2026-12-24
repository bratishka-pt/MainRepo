using System;

namespace ColonyPrototype
{
    // Each line of policy ranges from -1 (militia) through 0 (standard) to +1 (professional).
    [Serializable]
    public struct ArmyPlan
    {
        public int training, rations, equipment;
        public int MilitiaTarget => 50 - 20 * training - 15 * rations - 15 * equipment;
        public int Choice(int line) => line == 0 ? training : line == 1 ? rations : equipment;
        public int RecruitChance => training < 0 ? 25 : 15;

        public int ExtraFood(int troops, int militia) =>
            ((militia <= 30 ? 1 : 0) + (rations > 0 ? 1 : 0)) * ((troops + 3) / 4);
        public int Materials(int troops) => equipment > 0 ? (troops + 7) / 8 : 0;
    }

    [Serializable]
    public sealed class ArmyState
    {
        public ArmyPlan planned, active;
        public int militia = 50;
        public int seed, nextRiotTick, lastRiotTick;
        public string lastRiot, lastRecruit;
        public int foodSpent, materialsSpent;
        public bool foodMissing, armorMissing;

        public int Professional => 100 - militia;
        public int NextMilitia => militia + Math.Clamp(planned.MilitiaTarget - militia, -10, 10);
        public int Armor => materialsSpent > 0 ? 2 : 0;
        public int FatiguePercent => 100 - (militia >= 70 ? 15 : 0) - (active.equipment < 0 ? 10 : 0);
        public int SpeedPercent => 100 + (active.training > 0 ? 10 : 0) +
            (Professional >= 70 && foodSpent > 0 ? 20 : Professional < 30 ? -10 : 0);
        public int OrderSpeed(bool volunteer) => SpeedPercent - (volunteer && militia < 30 ? 40 : 0);
        public bool Hesitates(ColonyPerson p) => p.militiaVolunteer && militia < 30;

        public static int Volunteers(ColonyState s, bool inTown)
        {
            int count = 0;
            foreach (ColonyPerson p in s.logistics.people)
                if (p.Serving && p.militiaVolunteer && (!inTown || !p.detached)) count++;
            return count;
        }

        public int RiotChance(ColonyState s, int tick, int militiaSupport)
        {
            if (militiaSupport <= 70 || tick < nextRiotTick || Volunteers(s, true) < 3) return 0;
            return 15 + (s.garrisonShortage > 0 ? 10 : 0) - (s.frontier.guardUntil >= tick ? 10 : 0);
        }
    }

    public sealed partial class ColonySimulation
    {
        private bool SetArmyPolicy(int line, int choice, out string error)
        {
            if (line < 0 || line > 2 || choice < -1 || choice > 1)
                return Reject("Неизвестный вариант устройства армии.", out error);
            ArmyState army = State.army;
            if (line == 0) army.planned.training = choice;
            else if (line == 1) army.planned.rations = choice;
            else army.planned.equipment = choice;
            return Accept(out error);
        }

        // Only the simulation owner rolls events. Save the next seed so reloading cannot reroll the day.
        private void ArmyDay()
        {
            ArmyState army = State.army;
            army.active = army.planned;
            army.militia = army.NextMilitia;
            var random = new Random(army.seed);
            army.seed = random.Next(1, int.MaxValue);

            int risk = army.RiotChance(State, State.tick, army.militia);
            if (risk > 0 && random.Next(100) < risk) LootCity(army, random);
            if (army.militia >= 80 && State.logistics.CountService(ServiceStatus.Active) < State.garrisonCapacity &&
                random.Next(100) < army.active.RecruitChance)
                RecruitVolunteer(army, random);

            // City meals, garrison rations and field packs have already been counted.
            // These are optional supplements from the ship, never substitutes for a delivery.
            int troops = State.logistics.CountService(ServiceStatus.Active);
            int food = army.active.ExtraFood(troops, army.militia);
            int materials = army.active.Materials(troops);
            army.foodMissing = food > State.food;
            army.armorMissing = materials > State.materials;
            army.foodSpent = army.foodMissing ? 0 : food;
            army.materialsSpent = army.armorMissing ? 0 : materials;
            State.food -= army.foodSpent;
            State.today.basicOut += army.foodSpent;
            State.dailyBalance -= army.foodSpent;
            State.materials -= army.materialsSpent;
            State.today.materialsOut += army.materialsSpent;
            foreach (ColonyPerson p in State.logistics.people)
            {
                if (!p.Serving) continue;
                int morale = army.active.rations > 0 && !army.foodMissing ? 5 :
                    army.active.rations < 0 && p.militiaVolunteer ? 3 : 0;
                p.morale = Math.Min(100, p.morale + morale);
            }
        }

        private void RecruitVolunteer(ArmyState army, Random random)
        {
            var candidates = State.logistics.people.FindAll(p => Volunteer(p) && p.id != State.border.civilian &&
                !p.refusing && !p.resting && p.wound == 0 && p.dustRecovery <= 0 && p.riding == 0);
            if (candidates.Count == 0) return;
            if (candidates.Exists(p => p.job == ColonyJob.Idle))
                candidates.RemoveAll(p => p.job != ColonyJob.Idle);
            ColonyPerson recruit = candidates[random.Next(candidates.Count)];
            recruit.civilianJob = recruit.job;
            recruit.militiaVolunteer = true;
            recruit.service = ServiceStatus.Active;
            ReassignWorkers();
            army.lastRecruit = $"День {State.tick / TicksPerDay + 1} · {recruit.firstName} {recruit.lastName} ({recruit.Profession}) вступает в ополчение.";
        }

        private void LootCity(ArmyState army, Random random)
        {
            int food = Math.Min(State.food, random.Next(2, 5));
            int materials = Math.Min(State.materials, 1);
            State.food -= food;
            State.today.basicOut += food;
            State.dailyBalance -= food;
            State.materials -= materials;
            State.today.materialsOut += materials;
            State.satisfaction = Math.Max(0, State.satisfaction - 5);
            State.society.tension = Math.Min(100, State.society.tension + 12);
            army.lastRiotTick = State.tick;
            army.nextRiotTick = State.tick + 3 * TicksPerDay;
            army.lastRiot = $"День {State.tick / TicksPerDay + 1} · Погром в городе. Разграблен склад корабля. " +
                $"Потеряно брикетов · {food}, стройматериалов · {materials}. Довольство −5, напряжённость +12.";
            State.eventText = army.lastRiot;
        }
    }
}
