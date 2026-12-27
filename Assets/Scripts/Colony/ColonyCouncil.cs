using System;

namespace ColonyPrototype
{
    internal static class ColonyPaths
    {
        internal static readonly string[] Names = { "Курс не выбран", "Вторая Земля", "Адаптация", "Симбиоз", "Интеграция", "Индустриализация",
            "Совместная помощь", "Восстановление реки", "Чрезвычайное положение",
            "Перемирие · поселение 1", "Перемирие · поселение 2", "Перемирие · поселение 3", "Декларация автономии" };
        internal const int FirstTruce = 9, Autonomy = 12;
        private const string PactText = "На 4 суток поселение прекращает налёты. Нельзя изымать грузы и проводить диверсии. Нужна свежая разведка. Враждебность −10.";
        internal static readonly string[] Effects = {
            "Согласуйте долгосрочный курс. Достигнутые цели сохраняются при смене курса.",
            "Урожай +20%. Задача — обеспечить жителей домами, водой, теплом и стабильным питанием.",
            "Холода не снижают урожай. Колонисты вдвое быстрее восстанавливаются после воздействия пыли.",
            "Восстановление растительности +3 в сутки. Каждое активное стадо даёт ещё 2 ед. пользы.",
            "Напряжённость соседей стремится к более низкому уровню. Торговые караваны ускоряются.",
            "Выпуск мастерских и литейных +25%. Загрязнение почвы +3 в сутки.",
            "Передать 6 брикетов с корабля нуждающимся. Довольство +8, напряжённость совета −12.",
            "Израсходовать 3 стройматериала. Загрязнение реки −15, недоверие соседей −5.",
            "На 2 суток отозвать смены с отдыха и ускорить носильщиков на 30%. Довольство −6. Повторно через 5 суток.",
            PactText, PactText, PactText,
            "Подписать декларацию и закрепить результат экспедиции. Игра продолжится, дата автономии сохранится в стратегии."
        };
        internal static readonly string[] Programs = { "Восстановить растительность", "Поддержать семьи", "Организовать дежурства", "Выделить транспорт" };
        internal static readonly string[] ProgramText = { "+6 к восстановлению флоры в каждом районе за сутки. Нужна полевая биология.",
            "+2 к довольству ежедневно.", "Боевой дух восстанавливается быстрее. Риск погрома ниже на 10 п. п.", "Скорость грузовиков и автобусов +25%." };
        internal static readonly string[] Branches = { "Администрация", "Гарнизон" };
        internal static int Until(FrontierState f, int program) => program == 0 ? f.civicUntil :
            program == 1 ? f.reliefUntil : program == 2 ? f.guardUntil : f.logisticsUntil;
        // Each course favours one constituency and strains relations with another.
        private static readonly int[] Supports = { -1, 0, 4, 1, 2, 3 };
        private static readonly int[] Opposes = { -1, 4, 0, 3, 3, 1 };
        internal static int Reaction(int path, int group) => path < 1 || path > 5 ? 0 :
            Supports[path] == group ? 10 : Opposes[path] == group ? -8 : 0;
        internal static string Reactions(int path) => path < 1 || path > 5 ? "" :
            SocietyState.Groups[Supports[path]] + " +10   ·   " + SocietyState.Groups[Opposes[path]] + " −8";
        internal static int Price(int id) => id == Autonomy ? 6 : id <= 5 ? 4 : 2;

        internal static int Completed(FrontierState f)
        {
            int n = 0;
            for (int i = 1; i <= 5; i++) if ((f.achieved & (1 << i)) != 0) n++;
            return n;
        }

        internal static string StabilityIssue(ColonyState s)
        {
            if (Completed(s.frontier) < 2) return "Выполните цели двух разных курсов.";
            if (s.population < 30 || s.landingResidents > 0) return "Нужно от 30 жителей и место в модуле для каждого.";
            if (s.cityShortage > 0 || s.food + s.enrichedFood < s.population)
                return "Не допускайте голода и оставляйте на корабле запас еды на сутки.";
            if (s.society.approval < 60 || s.society.refusing > 0) return "Нужны лояльность к совету от 60% и отсутствие забастовок.";
            if (s.raidBreaches != s.frontier.breachesAtReview || s.raidArea.IsClosed)
                return "Прорыв или блокада. Восстановите снабжение.";
            int defenders = s.garrisonReady;
            foreach (ColonyFighter f in s.battle.fighters)
                if (!f.attacker && f.health > 50 && !f.fleeing && !f.admitted &&
                    (f.meals > 0 || f.suppliedUntil > s.tick)) defenders++;
            if (s.border.settlements.Exists(t => t.tension > 35 && t.truceUntil <= s.tick) &&
                (s.garrisonWorkers == 0 || s.garrisonShortage > 0 || defenders < 2))
                return "Нужны двое готовых бойцов и пайки либо мир со всеми враждебными поселениями.";
            return null;
        }
        internal static string Blocker(ColonyState s, int id)
        {
            FrontierState f = s.frontier;
            if (id < 1 || id >= Names.Length) return "Неизвестная инициатива.";
            if (id <= 5 && id == f.path) return "Курс уже действует.";
            if (id <= 5 && s.tick < f.nextPath) return $"Смена курса через {f.nextPath - s.tick} такт.";
            if (id == 6 && s.food < 6) return "Нужно 6 брикетов на корабле.";
            if (id == 7 && s.materials < 3) return "Нужно 3 стройматериала на корабле.";
            if (id == 8 && f.nextEmergency > s.tick)
                return $"Следующий режим ЧП через {f.nextEmergency - s.tick} такт.";
            if (id == Autonomy)
            {
                if (f.autonomyDay > 0) return "Декларация уже подписана.";
                string issue = StabilityIssue(s);
                if (issue != null) return issue;
                if (f.stableDays < 5) return "Удерживайте условия пять суток подряд.";
            }
            else if (id >= FirstTruce)
            {
                int index = id - FirstTruce;
                if (index >= s.border.settlements.Count) return "Поселение недоступно.";
                Settlement town = s.border.settlements[index];
                if (town.truceUntil > s.tick) return $"Уже действует · ещё {town.truceUntil - s.tick} такт.";
                if (s.border.planned && s.border.source == index)
                    return "Поселение уже выдвинуло отряд. Дождитесь окончания столкновения.";
                if (town.scoutedUntil <= s.tick || !town.surveyed)
                    return "Нужна разведка. Откройте «Отряды» → «Вылазки».";
                if (town.tension >= 80) return "Враждебность слишком высока. Снизьте её до 79% или ниже.";
            }
            if (Math.Min(f.funds[0], f.funds[1]) < Price(id)) return "Недостаточно средств у одного из ведомств.";
            return null;
        }

        internal static int Tension(ColonyState s)
        {
            int tension = 0;
            foreach (Settlement town in s.border.settlements) tension = Math.Max(tension, town.tension);
            return tension;
        }

        internal static bool MeetsGoal(ColonyState s, int id, out string text)
        {
            FrontierState f = s.frontier;
            switch (id)
            {
                case 1:
                    int served = Math.Min(s.society.coverage[(int)ServiceKind.Water], s.society.coverage[(int)ServiceKind.Heat]);
                    text = $"Жильё для всех, вода и тепло у всех, без голода · в модулях {s.population - s.landingResidents}/{s.population}, охват слабейшей сети {served}/{s.population}.";
                    return s.landingResidents == 0 && served == s.population && s.cityShortage == 0;
                case 2:
                    int adapted = s.logistics.people.FindAll(p => p.dustRecovery > 0).Count;
                    text = $"Вентиляция у половины жителей, никто не восстанавливается после пыли · охват {s.society.coverage[4]}/{s.population}, пострадало {adapted}.";
                    return s.society.coverage[4] * 2 >= s.population && adapted == 0;
                case 3:
                    int kinds = 0;
                    for (int k = 0; k < 4; k++)
                        if (s.buildings.Exists(b => b.kind == BuildingKind.Preserve && b.species == k &&
                            b.captive > 0 && b.lastAnimalYield > 0)) kinds++;
                    text = $"Активных видов {kinds}/3, растительность {f.Green}% из 75%. Сохраните все четыре вида.";
                    return kinds >= 3 && f.Green >= 75 && f.lostSpecies == 0;
                case 4:
                    int high = Tension(s);
                    text = $"Курс администрации «Соседство», миссия снабжается, напряжённость каждого поселения до 35%. Максимум {high}%.";
                    return s.border.settlements.Count > 0 && high <= 35 && s.society.charter == 2 && s.society.missionUntil > s.tick;
                case 5:
                    int plants = 0, upgraded = 0, cars = 0;
                    foreach (ColonyBuilding b in s.buildings)
                    {
                        if (!b.IsComplete) continue;
                        if (ColonyDevelopment.IsFactory(b.kind)) { plants++; if (b.ToolReady) upgraded++; }
                        if (b.kind == BuildingKind.Depot) cars += b.wearCycles;
                    }
                    text = $"Обеспечить все мастерские и литейные исправными местными станками · {upgraded}/{plants}, минимум 2. Машины в депо · {cars}/1.";
                    return plants >= 2 && upgraded == plants && cars > 0;
                default: text = ""; return false;
            }
        }
    }

    public sealed partial class ColonySimulation
    {
        private bool FrontierCommand(ColonyRole role, ColonyCommand cmd, out string error)
        {
            FrontierState f = State.frontier;
            int id = cmd.value;
            int side = role == ColonyRole.Military ? 1 : 0;
            if (cmd.kind == CommandKind.DepartmentFund)
            {
                if (id < 0 || id >= 4 || (role != ColonyRole.Solo && side != id / 2))
                    return Reject("Эта программа принадлежит другому ведомству.", out error);
                int department = id / 2;
                if (f.funds[department] < 3 || ColonyPaths.Until(f, id) > State.tick)
                    return Reject("Программа уже действует или бюджет исчерпан.", out error);
                if (id == 0 && !State.HasResearch(ResearchKind.FieldBiology))
                    return Reject("Сначала завершите полевую биологию.", out error);
                f.funds[department] -= 3;
                int until = State.tick + TicksPerDay * 3;
                if (id == 0) f.civicUntil = until;
                if (id == 1) f.reliefUntil = until;
                if (id == 2) f.guardUntil = until;
                if (id == 3) f.logisticsUntil = until;
                f.councilReport = ColonyPaths.Branches[department] + " · " + ColonyPaths.Programs[id];
            }
            else if (cmd.kind == CommandKind.CouncilProposal)
            {
                if (f.proposal > 0 || State.tick < f.nextProposal)
                    return Reject("Предыдущее решение ещё обсуждается или действует перерыв.", out error);
                string blocker = ColonyPaths.Blocker(State, id);
                if (blocker != null) return Reject(blocker, out error);
                f.proposedBy = side;
                f.decisionId++;
                f.proposal = id;
                f.expires = State.tick + 2 * TicksPerDay;
                f.councilReport = "Ожидает согласования · " + ColonyPaths.Names[id];
            }
            else if (cmd.kind == CommandKind.CouncilResponse)
            {
                int request = f.proposal;
                if (request <= 0 || cmd.targetId != f.decisionId || State.tick >= f.expires || (id != 0 && id != 1))
                    return Reject("Предложение уже недействительно.", out error);
                if (role != ColonyRole.Solo && side == f.proposedBy && id == 1)
                    return Reject("Подтвердить должен второй игрок.", out error);
                if (id == 1)
                {
                    string blocker = ColonyPaths.Blocker(State, request);
                    if (blocker != null) return Reject(blocker, out error);
                    for (int i = 0; i < 2; i++)
                    {
                        f.funds[i] -= ColonyPaths.Price(request);
                        f.trust[i] = Math.Min(100, f.trust[i] + 3);
                    }
                    if (request <= 5)
                    {
                        f.path = request;
                        f.nextPath = State.tick + 5 * TicksPerDay;
                        f.pathDays = 0;
                    }
                    else if (request == 6)
                    {
                        State.food -= 6;
                        State.today.basicOut += 6;
                        State.satisfaction = Math.Min(100, State.satisfaction + 8);
                        State.society.tension = Math.Max(0, State.society.tension - 12);
                    }
                    else if (request == 7)
                    {
                        State.materials -= 3;
                        State.today.materialsOut += 3;
                        State.border.riverPollution = Math.Max(0, State.border.riverPollution - 15);
                        foreach (Settlement town in State.border.settlements) town.tension = Math.Max(0, town.tension - 5);
                    }
                    else if (request == 8)
                    {
                        f.emergencyUntil = State.tick + 2 * TicksPerDay;
                        f.nextEmergency = State.tick + 5 * TicksPerDay;
                        State.satisfaction = Math.Max(0, State.satisfaction - 6);
                        logistics.RecallGarrisonRest();
                    }
                    else if (request == ColonyPaths.Autonomy)
                    {
                        f.autonomyDay = FrontierState.Day(State.tick) + 1;
                    }
                    else
                    {
                        Settlement town = State.border.settlements[request - ColonyPaths.FirstTruce];
                        town.truceUntil = State.tick + 4 * TicksPerDay;
                        town.tension = Math.Max(0, town.tension - 10);
                    }
                    f.councilReport = "Согласовано · " + ColonyPaths.Names[request];
                }
                else
                {
                    bool veto = role != ColonyRole.Solo && side != f.proposedBy;
                    if (veto) f.trust[f.proposedBy] = Math.Max(0, f.trust[f.proposedBy] - 2);
                    f.councilReport = (veto ? "Отклонено · " : "Отозвано · ") + ColonyPaths.Names[request];
                }
                f.proposal = 0;
                f.nextProposal = State.tick + 1;
            }
            else
            {
                ColonyBuilding b = State.buildings.Find(site => site.id == cmd.buildingId && site.IsComplete);
                if (b == null) return Reject("Постройка недоступна.", out error);
                if (cmd.kind == CommandKind.ManageHabitat) return ManageHerd(b, id, out error);
                if (cmd.kind == CommandKind.SetDepotPolicy && b.kind == BuildingKind.Warehouse && id >= 0 && id <= 2)
                    b.warehouseMode = id;
                else if (cmd.kind == CommandKind.SetProduction && b.kind == BuildingKind.AssemblyHall &&
                    (id == 0 || id == 1 && State.HasResearch(ResearchKind.MotorWorks))) b.productionMode = id;
                else return Reject("Недоступный режим постройки.", out error);
                State.eventText = "Изменён режим · " + CityGrid.Name(State, b.id);
                return Accept(out error);
            }
            State.eventText = f.councilReport;
            return Accept(out error);
        }

        private void CouncilDay()
        {
            FrontierState f = State.frontier;
            int civil = State.society.approval - (State.cityShortage > 0 ? 20 : 0);
            int guards = State.garrisonWorkers == 0 ? 45 : State.garrisonShortage > 0 ? 25 :
                65 + Math.Min(25, State.garrisonReady * 3);
            f.trust[0] = Math.Clamp(f.trust[0] + Math.Clamp((civil - f.trust[0]) / 3, -8, 6), 0, 100);
            f.trust[1] = Math.Clamp(f.trust[1] + Math.Clamp((guards - f.trust[1]) / 3, -8, 6), 0, 100);
            for (int i = 0; i < 2; i++) f.funds[i] = Math.Min(20, f.funds[i] + 1 + f.trust[i] / 50);
            if (f.autonomyDay == 0)
            {
                f.stableDays = ColonyPaths.StabilityIssue(State) == null ? Math.Min(f.stableDays + 1, 5) : 0;
                f.breachesAtReview = State.raidBreaches;
            }
            if (f.path == 0) return;
            f.pathDays = ColonyPaths.MeetsGoal(State, f.path, out _) ? f.pathDays + 1 : 0;
            if (f.pathDays >= 3 && (f.achieved & (1 << f.path)) == 0)
            {
                f.achieved |= 1 << f.path;
                State.satisfaction = Math.Min(100, State.satisfaction + 10);
                State.eventText = f.councilReport = "Цель достигнута · " + ColonyPaths.Names[f.path] + ". Довольство +10.";
            }
        }

        private void ExpireDecision()
        {
            FrontierState f = State.frontier;
            f.proposal = 0;
            State.eventText = f.councilReport = "Срок предложения истёк. Бюджеты сохранены.";
        }
    }
}
