using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    // One calculation for the host, the explanation in the UI and the previews.
    // Previewing a housing law sorts a copy, never moving a live resident.
    internal static class ColonyOpinion
    {
        internal static readonly string[] Reasons = {
            "Базовая лояльность", "Довольство колонии", "Подключённые городские сети",
            "Жилой модуль или корабль", "Серебряная пыль", "Мусор и стоки",
            "Холод без отопления", "Нехватка еды", "Продолжительность смены", "Экономия еды",
            "Стратегия колонии", "Связь в доме", "Курс администрации", "Загрязнение воды и почвы",
            "Напряжённость соседей", "Готовность и пайки гарнизона", "Жильё местного поколения",
            "Представительство в совете", "Ограничение от 0 до 100", "Семья и жильё", "Утрата близкого"
        };

        internal static int Rank(ColonyPerson p, int policy) => policy switch
        {
            1 => !p.Serving && p.job != ColonyJob.Idle ? 0 : 1,
            2 => p.bornHere ? 0 : 1,
            3 => p.Serving ? 0 : 1,
            4 => p.partnerId > 0 ? 0 : 1,
            _ => 0
        };

        internal static void SortHomes(List<ColonyPerson> residents, int policy)
        {
            residents.Sort((a,b) =>
            {
                int order = Rank(a, policy).CompareTo(Rank(b, policy));
                if (order != 0) return order;
                if (policy == 4 && a.partnerId > 0 && b.partnerId > 0)
                {
                    int household = Math.Min(a.id, a.partnerId).CompareTo(Math.Min(b.id, b.partnerId));
                    if (household != 0) return household;
                }
                return a.id.CompareTo(b.id);
            });
        }

        internal static int Score(ColonyState state, ColonyPerson p, ColonyBuilding home,
            int tension, int[] reasons = null, int law = -1, int choice = -1, int seat = -1, bool? together = null)
        {
            SocietyState s = state.society;
            int group = Math.Clamp(p.civicGroup - 1, 0, 4);
            int hours = law == 0 ? choice : s.hours;
            int meals = law == 1 ? choice : s.meals;
            int charter = law == 3 ? choice : s.charter;
            int delegateId = seat < 0 ? s.represented : seat;
            int value = 0;
            void Add(int factor, int points)
            {
                value += points;
                if (reasons != null) reasons[factor] += points;
            }
            Add(0, 18);
            Add(1, state.satisfaction * 2 / 3);
            int connected = 0;
            for (int i = 0; i < 7; i++) if (home.Served((ServiceKind)i)) connected++;
            Add(2, 2 * connected);
            Add(3, home.id == CityGrid.Ship ? -3 : 5);
            if (p.dustRecovery > 0) Add(4, -8);
            if (home.refuse >= 12 || home.effluent >= 6) Add(5, -12);
            if (state.city.coldDays > 0 && !home.Served(ServiceKind.Heat)) Add(6, -6);
            if (state.cityShortage > 0) Add(7, -15);
            if (hours == 2) Add(8, -6);
            if (meals == 0) Add(9, -5);
            Add(10, ColonyPaths.Reaction(state.frontier.path, group));
            switch (group)
            {
                case 0:
                    if (home.Served(ServiceKind.Comms)) Add(11, 6);
                    if (hours == 0) Add(8, 8);
                    break;
                case 1:
                    if (charter == 1) Add(12, 12);
                    Add(13, -(state.border.riverPollution + state.border.contamination) / 4);
                    break;
                case 2:
                    Add(12, charter == 2 ? 14 : charter == 3 ? -18 : 0);
                    Add(14, -tension / 6);
                    break;
                case 3:
                    Add(12, charter == 3 ? 15 : charter == 2 ? -8 : 0);
                    Add(15, state.garrisonWorkers == 0 || state.garrisonShortage > 0 ? -8 : 5);
                    break;
                case 4:
                    if (charter == 4) Add(12, 12);
                    Add(16, home.id == CityGrid.Ship ? -9 : 6);
                    break;
            }
            if (delegateId > 0) Add(17, delegateId == group + 1 ? 12 : -3);
            if (p.partnerId > 0) Add(19, (together ?? p.sharesHome) ? 6 : -5);
            if (p.mourningUntil > state.tick) Add(20, -8);
            Add(18, Math.Clamp(value, 0, 100) - value);
            return value;
        }

        internal static void Forecast(ColonyState state, int[] result, int focus = -1,
            int[] reasons = null, int law = -1, int choice = -1, int seat = -1)
        {
            Array.Clear(result, 0, result.Length);
            if (reasons != null) Array.Clear(reasons, 0, reasons.Length);
            var residents = state.logistics.people;
            if (law == 2)
            {
                residents = new List<ColonyPerson>(residents);
                SortHomes(residents, choice);
            }
            var homes = state.buildings.FindAll(b => b.IsComplete && b.kind == BuildingKind.Housing);
            var byId = new Dictionary<int, ColonyBuilding>(homes.Count);
            foreach (ColonyBuilding h in homes) byId[h.id] = h;
            Dictionary<int, int> proposed = null;
            if (law == 2)
            {
                proposed = new Dictionary<int, int>(residents.Count);
                for (int j = 0; j < residents.Count; j++) proposed[residents[j].id] = j / ColonySimulation.HousingPlaces;
            }
            int tension = ColonyPaths.Tension(state);
            for (int i = 0; i < residents.Count; i++)
            {
                ColonyPerson p = residents[i];
                int group = Math.Clamp(p.civicGroup - 1, 0, 4);
                int slot = i / ColonySimulation.HousingPlaces;
                ColonyBuilding home;
                if (law == 2) home = slot < homes.Count ? homes[slot] : state.city.ship;
                else if (!byId.TryGetValue(p.home, out home)) home = state.city.ship;
                bool together = proposed == null ? p.sharesHome :
                    slot < homes.Count && proposed.TryGetValue(p.partnerId, out int partnerSlot) && slot == partnerSlot;
                result[group] += Score(state, p, home, tension, group == focus ? reasons : null, law, choice, seat, together);
            }
            for (int g = 0; g < result.Length; g++) result[g] /= Math.Max(1, state.society.people[g]);
        }
    }
}
