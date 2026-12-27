using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    [Serializable]
    public sealed class SocietyState
    {
        public int hours = 1, meals = 1, housing, charter;
        public bool extraServed;
        // Zero means no priority. Positive values use the same IDs as civicGroup.
        public int represented, nextSeat;
        public int nextVote, nextTalk, approval = 65, tension, refusing, daysLow, lastChange;
        public int strikeUntil, crisisUntil, truceUntil, missionUntil;
        public int[] people = new int[5], support = new int[5];
        public int[] coverage = new int[7];
        public string notice;
        public int WorkRate => hours == 0 ? 85 : hours == 2 ? 115 : 100;
        public static readonly string[] Groups = { "Земное наследие", "Адаптация", "Сосуществование", "Сторонники гарнизона", "Поколение Аргиреи" };
        public static readonly string[] Wishes = {
            "Ценят жильё, связь и время для отдыха.",
            "Требуют чистой воды, вентиляции и бережного обращения с грунтом.",
            "Поддерживают сотрудничество и снижение напряжённости с поселениями.",
            "Ожидают снабжения воинских частей и защиты колонии.",
            "Добиваются доступа к жилью и участия в управлении." };
        public static readonly string[] Laws = { "Рабочий день", "Питание гражданских", "Распределение жилья", "Курс администрации" };
        public static readonly string[][] Options =
        {
            new[] { "8 часов", "10 часов", "12 часов" },
            new[] { "Экономия", "Норма", "Усиленное" },
            new[] { "По очереди", "Работникам", "Местным", "Гарнизону", "Семьям" },
            new[] { "Баланс", "Экология", "Соседство", "Гарнизон", "Самоуправление" }
        };
        public static readonly string[][] Effects =
        {
            new[] { "Темп 85%, довольство +3 в сутки.", "Обычный темп и отдых.", "Темп 115%, довольство −5 в сутки." },
            new[] { "На 20% меньше еды, рост замедлен, довольство −5.", "Один брикет на человека в сутки.", "До 20% добавки, довольство +3 при наличии еды." },
            new[] { "Сначала получают модули заселившиеся раньше.", "Работающие гражданские получают модули первыми.", "Приоритет родившимся на Аргирее.", "Приоритет военнослужащим.", "Сначала вместе селятся семьи. Общий модуль даёт обоим +6 к лояльности, раздельное жильё даёт −5." },
            new[] { "Общие правила для всех групп.", "Загрязнение реки убывает быстрее, ручная добыча и стройка замедлены на 10%.",
                "Снижает враждебность соседей, содержание миссии стоит один брикет в сутки.",
                "Ускоряет восстановление духа гарнизона, вызывает протесты сторонников мира.",
                "Снижает напряжённость в обществе, следующий закон можно принять через двое суток." }
        };
        public int Law(int i) => i == 0 ? hours : i == 1 ? meals : i == 2 ? housing : charter;
        internal void Recover()
        {
            if (people == null || people.Length != 5) people = new int[5];
            if (support == null || support.Length != 5) support = new int[5];
            if (coverage == null || coverage.Length != 7) coverage = new int[7];
        }
    }

    public sealed partial class ColonySimulation
    {
        private static void RefreshHouseholds(ColonyState state)
        {
            var residents = state.logistics.people;
            var index = new Dictionary<int, ColonyPerson>(residents.Count);
            foreach (ColonyPerson p in residents) index[p.id] = p;
            foreach (ColonyPerson p in residents)
            {
                p.sharesHome = false;
                if (p.partnerId <= 0) continue;
                if (!index.TryGetValue(p.partnerId, out ColonyPerson partner) || partner.partnerId != p.id)
                {
                    p.partnerId = 0;
                    p.mourningUntil = state.tick + TicksPerDay * 3;
                    p.settledDays = 0;
                }
                else p.sharesHome = p.home > 0 && p.home == partner.home;
            }
        }

        private void HouseholdDay()
        {
            // Stable IDs keep families intact through transfers, mobilisation and changes of job.
            var candidates = new Dictionary<int, ColonyPerson>();
            var formed = new HashSet<int>();
            var residents = new List<ColonyPerson>(State.logistics.people);
            residents.Sort((a, b) => a.id.CompareTo(b.id));
            foreach (ColonyPerson p in residents)
            {
                if (++p.daysOfLife >= 365) { p.age++; p.daysOfLife = 0; }
                if (p.home != p.settledHome) { p.settledDays = 0; p.settledHome = p.home; }
                if (p.partnerId > 0 || p.age < 18 || p.home <= 0 || p.mourningUntil > State.tick ||
                    p.detached || p.wound > 0 || State.cityShortage > 0) continue;
                p.settledDays = Math.Min(3, p.settledDays + 1);
                if (p.settledDays < 3 || formed.Contains(p.home)) continue;
                if (!candidates.TryGetValue(p.home, out ColonyPerson other))
                {
                    candidates.Add(p.home, p);
                    continue;
                }
                p.partnerId = other.id;
                other.partnerId = p.id;
                p.sharesHome = other.sharesHome = true;
                formed.Add(p.home);
            }
            if (formed.Count > 0 && State.society.housing == 4) AssignHomes();
        }

        private void AssignHomes()
        {
            var homes = State.buildings.FindAll(b => b.IsComplete && b.kind == BuildingKind.Housing);
            foreach (ColonyBuilding b in homes) b.residents = 0;
            State.landingResidents = 0;
            int policy = State.society.housing;
            var residents = new List<ColonyPerson>(State.logistics.people);
            foreach (ColonyPerson p in residents)
            {
                if (p.civicGroup > 0) continue;
                p.bornHere = p.id > InitialResidents;
                p.civicGroup = p.bornHere && p.id % 3 != 0 ? 5 : 1 + (p.id * 7 % 4);
            }
            RefreshHouseholds(State);
            ColonyOpinion.SortHomes(residents, policy);
            for (int i = 0; i < residents.Count; i++)
            {
                ColonyPerson p = residents[i];
                if (i / HousingPlaces < homes.Count)
                {
                    ColonyBuilding home = homes[i / HousingPlaces];
                    p.home = home.id;
                    home.residents++;
                }
                else { p.home = CityGrid.Ship; State.landingResidents++; }
            }
            RefreshHouseholds(State);
            logistics.UpdateHomes();
            gridDirty = true;
        }

        private int CivilianMeals(int people) => State.society.meals == 0 ? people - people / 5 :
            State.society.meals == 2 ? people + people / 5 : people;

        private bool Govern(ColonyCommand cmd, out string error)
        {
            SocietyState s = State.society;
            if (cmd.kind == CommandKind.CouncilSeat)
            {
                int seat = cmd.value;
                if (seat < 0 || seat > s.people.Length || (seat > 0 && s.people[seat - 1] == 0))
                    return Reject("В группе нет жителей.", out error);
                if (State.tick < s.nextSeat) return Reject("Место можно передать после окончания заседания.", out error);
                if (seat == s.represented) return Reject("Представительство уже назначено.", out error);
                s.represented = seat;
                s.nextSeat = State.tick + TicksPerDay;
                s.notice = seat == 0 ? "Особое место в совете свободно." :
                    "Место в совете получила группа «" + SocietyState.Groups[seat - 1] + "».";
            }
            else if (cmd.kind == CommandKind.Negotiate)
            {
                if (State.tick < s.nextTalk || (s.tension < 20 && s.refusing == 0))
                    return Reject("Переговоры пока недоступны.", out error);
                int price = Math.Max(1, (State.population + 9) / 10);
                if (State.food < price) return Reject($"Нужно {price} обычных брикетов на складе.", out error);
                State.food -= price;
                State.today.basicOut += price;
                s.tension = Math.Max(0, s.tension - 30);
                s.truceUntil = State.tick + TicksPerDay * 2;
                s.nextTalk = State.tick + TicksPerDay * 4;
                s.strikeUntil = s.crisisUntil = s.daysLow = 0;
                foreach (ColonyPerson p in State.logistics.people) p.refusing = false;
                State.satisfaction = Math.Min(100, State.satisfaction + 5);
                s.notice = "Собрание завершено. Работа возобновлена, действует перемирие.";
            }
            else
            {
                int law = cmd.targetId, choice = cmd.value;
                if (law < 0 || law >= SocietyState.Laws.Length || choice < 0 || choice >= SocietyState.Options[law].Length)
                    return Reject("Неизвестная редакция закона.", out error);
                if (State.tick < s.nextVote) return Reject("Заседание совета ещё не завершено.", out error);
                if (choice == s.Law(law)) return Reject("Этот закон уже действует.", out error);
                switch (law)
                {
                    case 0: s.hours = choice; break;
                    case 1: s.meals = choice; break;
                    case 2: s.housing = choice; AssignHomes(); break;
                    case 3: s.charter = choice; break;
                }
                s.nextVote = State.tick + TicksPerDay * (s.charter == 4 ? 2 : 1);
                s.notice = SocietyState.Laws[law] + " · " + SocietyState.Options[law][choice];
            }
            gridDirty = true;
            State.eventText = s.notice;
            return Accept(out error);
        }

        private readonly Dictionary<int, ColonyBuilding> civicHomes = new Dictionary<int, ColonyBuilding>();
        private void RefreshSociety()
        {
            SocietyState s = State.society;
            Array.Clear(s.people, 0, 5);
            Array.Clear(s.support, 0, 5);
            Array.Clear(s.coverage, 0, 7);
            s.refusing = 0;
            int total = 0;
            civicHomes.Clear();
            civicHomes[CityGrid.Ship] = State.city.ship;
            foreach (ColonyBuilding b in State.buildings)
                if (b.kind == BuildingKind.Housing && b.IsComplete) civicHomes[b.id] = b;
            int friction = ColonyPaths.Tension(State);
            if (s.represented > 0 && !State.logistics.people.Exists(p => p.civicGroup == s.represented))
                s.represented = 0;
            foreach (ColonyPerson p in State.logistics.people)
            {
                if (!civicHomes.TryGetValue(p.home, out ColonyBuilding home)) home = State.city.ship;
                int group = Math.Clamp(p.civicGroup - 1, 0, 4);
                s.people[group]++;
                if (p.Striking) s.refusing++;
                for (int k = 0; k < 7; k++)
                    if (home.Served((ServiceKind)k)) s.coverage[k]++;
                p.approval = ColonyOpinion.Score(State, p, home, friction);
                total += p.approval;
                s.support[group] += p.approval;
            }
            for (int k = 0; k < 5; k++) s.support[k] /= Math.Max(1, s.people[k]);
            s.approval = total / Math.Max(1, State.population);
        }

        private void CivicDay()
        {
            HouseholdDay();
            SocietyState s = State.society;
            foreach (ColonyPerson p in State.logistics.people) p.refusing = false;
            if (s.charter == 2 && State.food > 0)
            {
                State.food--;
                State.today.basicOut++;
                s.missionUntil = State.tick + TicksPerDay;
            }
            RefreshSociety();
            int population = Math.Max(1, State.population);
            int housed = 0;
            foreach (int coverage in s.coverage) housed += coverage;
            int change = (s.hours == 0 ? 3 : s.hours == 2 ? -5 : 0) + (s.meals == 0 ? -5 :
                s.meals == 2 && s.extraServed ? 3 : 0);
            if (State.tick <= State.frontier.reliefUntil && State.frontier.reliefUntil > 0) change += 2;
            change += housed / population;
            if (State.city.coldDays > 0) change -= 4 * (population - s.coverage[(int)ServiceKind.Heat]) / population;
            if (State.border.storm) change -= 4 * (population - s.coverage[(int)ServiceKind.Air]) / population;
            change -= (100 - State.city.sanitation) / 20;
            s.lastChange = change;
            State.satisfaction = Math.Clamp(State.satisfaction + change, 0, 100);
            RefreshSociety();
            int pressure = (51 - s.approval) / 2 + (State.cityShortage > 0 ? 10 : 0)
                - 4 * s.coverage[(int)ServiceKind.Comms] / population - (s.charter == 4 ? 5 : 0);
            s.tension = Math.Clamp(s.tension + Math.Clamp(pressure, -15, 25), 0, 100);
            s.daysLow = s.approval < 35 ? s.daysLow + 1 : 0;
            bool truce = State.tick < s.truceUntil;
            if (!truce && s.tension >= 80) s.crisisUntil = State.tick + TicksPerDay;
            bool crisis = s.crisisUntil > State.tick;
            if (!truce && (s.tension >= 55 || s.daysLow >= 2))
            {
                s.strikeUntil = State.tick + TicksPerDay;
                s.notice = crisis ? "Кризис совета. Часть жителей прекратила работу, рост населения остановлен."
                    : "Забастовка на сутки. Проверьте условия и проведите собрание.";
            }
            else if (!truce && s.tension >= 30) s.notice = "Петиция жителей. Недовольные работники могут отказаться от смены.";
            else if (State.tick >= s.truceUntil) s.notice = "Совет работает в обычном режиме.";
            if (!truce && (s.tension >= 30 || s.strikeUntil > State.tick))
            {
                int quota = Math.Max(1, population / (crisis ? 3 : s.strikeUntil > State.tick ? 5 : 12));
                var candidates = State.logistics.people.FindAll(p => !p.Serving && p.job != ColonyJob.Idle &&
                    p.job != ColonyJob.Doctor && p.approval < 50 && p.pitId == 0 && p.cargo == 0);
                candidates.Sort((a,b) => a.approval == b.approval ? a.id.CompareTo(b.id) : a.approval.CompareTo(b.approval));
                for (int i = 0; i < Math.Min(quota, candidates.Count); i++) candidates[i].refusing = true;
            }
            if (s.tension >= 30 || crisis) State.eventText = s.notice;
            gridDirty = true;
        }
    }
}
