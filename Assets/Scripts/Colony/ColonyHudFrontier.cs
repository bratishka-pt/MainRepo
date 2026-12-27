using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private readonly Vector2[] frontierScroll = new Vector2[6];
        private int proposedCourse = 1;
        private int selectedCargo = (int)ColonyCargo.Food;
        private static readonly string[] StorageModes = { "Авто", "Резерв", "Выдать" };
        private static readonly string[] HerdModes = { "Бережно", "Интенсивно", "Разведение" };

        private void DrawFrontier(ColonyRuntime game, ColonyState s, Rect area)
        {
            float left = Mathf.Min(510f, area.width * 0.43f);
            for (int i = 0; i < 2; i++)
            {
                Rect part = i == 0 ? new Rect(area.x, area.y, left, area.height) :
                    new Rect(area.x + left + 9, area.y, area.width - left - 9, area.height);
                int index = (cityPage - 3) * 2 + i;
                Fill(part, i == 0 ? Surface : Color.Lerp(Panel, CivilBlue, 0.045f));
                Fill(new Rect(part.x, part.y, part.width, 3f), cityPage == 3 ? Green : cityPage == 4 ? CivilBlue : Amber);
                GUILayout.BeginArea(Inset(part, 11));
                frontierScroll[index] = GUILayout.BeginScrollView(frontierScroll[index]);
                switch (index)
                {
                    case 0: ClimateReport(s); break;
                    case 1: WildlifeReport(game, s); break;
                    case 2: InventoryReport(game, s); break;
                    case 3: FreightReport(game, s); break;
                    case 4: DepartmentReport(game, s); break;
                    case 5: StrategyReport(game, s); break;
                }
                GUILayout.EndScrollView();
                GUILayout.EndArea();
            }
        }

        private void FrontierButton(ColonyRuntime game, string label, bool allowed, CommandKind kind, int value,
            int siteId = 0, int decisionId = 0)
        {
            bool old = GUI.enabled;
            GUI.enabled = old && allowed && CanSend(game, game.State);
            if (GUILayout.Button(label, splitButton, GUILayout.MinHeight(32)))
                pendingAction = () => game.Send(new ColonyCommand { kind = kind, value = value, buildingId = siteId, targetId = decisionId });
            GUI.enabled = old;
        }

        private void JumpProject(ColonyRuntime game, ResearchKind research)
        {
            if (GUILayout.Button("К проекту «" + ColonyDevelopment.GetResearch(research).Name + "»", splitButton))
                pendingAction = () => OpenCity(game, 0, research);
        }

        private void PlaceFromFrontier(ColonyRuntime game, ColonyState s, BuildingKind kind)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(kind);
            if (!ColonyDevelopment.BuildingUnlocked(s, plan))
            {
                if (plan.Requires.HasValue) JumpProject(game, plan.Requires.Value);
                return;
            }
            if (!CivilControl(game, s)) return;
            string cost = BuildCost(ColonyDevelopment.BrickPrice(s, kind), plan.Materials, plan.Metal);
            if (GUILayout.Button("Построить · " + plan.Name + "    " + cost, splitButton))
                pendingAction = () => { CloseResearch(); game.SelectBuilding(kind); };
        }

        private void ClimateReport(ColonyState s)
        {
            FrontierState f = s.frontier;
            int day = FrontierState.Day(s.tick);
            int now = (int)FrontierState.Weather(s.tick);
            GUILayout.Label(FrontierState.Seasons[FrontierState.Season(s.tick)] + " · день " + (day + 1), heading);
            GUILayout.Label(FrontierState.Events[now], now > 1 ? alert : positive);
            GUILayout.Label(FrontierState.Consequences[now], body);
            if (f.crisisSite > 0) GUILayout.Label($"Шахта №{f.crisisSite} остановлена на сутки.", danger);
            if (now == (int)PlanetEvent.Subsidence && f.crisisSite == 0) GUILayout.Label("Шахты не пострадали.", positive);
            GUILayout.Space(8);
            GUILayout.Label("Прогноз на 6 суток", heading);
            for (int i = 1; i <= 6; i++)
            {
                int tick = (day + i) * ColonySimulation.TicksPerDay;
                int weather = (int)FrontierState.Weather(tick);
                GUILayout.Label($"День {day + i + 1}  ·  {FrontierState.Seasons[FrontierState.Season(tick)]}  ·  {FrontierState.Events[weather]}",
                    weather >= 2 ? alert : quiet);
                if (weather != 0) GUILayout.Label(FrontierState.Consequences[weather], quiet);
            }
            GUILayout.Space(10);
            GUILayout.Label("Состояние среды", heading);
            CityMeter("Загрязнение почвы", s.border.contamination + " / 60", s.border.contamination / 60f, Amber);
            CityMeter("Загрязнение реки", s.border.riverPollution + " / 50", s.border.riverPollution / 50f, Amber);
            GUILayout.Label($"Выбросы за сутки · {f.lastEmissions}    Очаги пыли · {s.soil.clouds.Count}", body);
            int mats = s.soil.protectedCells?.Count ?? 0;
            GUILayout.Label($"Вскрыто клеток {s.soil.brokenCells.Count} · защищено от бурь {mats}", body);
            GUILayout.Label("Рекультивация в питомнике пепельных вееров защищает вскрытый грунт от ветра. Глубокая выемка снова поднимет пыль.", quiet);
            GUILayout.Label("Уберите мусор и подключите промышленность к очистным. При загрязнении реки от 20 страдают орошаемые фермы. Загрязнение усиливает трения с соседями.", quiet);
            for (int d = 0; d < 3; d++)
                CityMeter(FrontierState.Regions[d] + " · растительность", f.vegetation[d] + "%", f.vegetation[d] / 100f,
                    f.vegetation[d] < 40 ? Red : Green);
            GUILayout.Label("При растительности ниже 40% урожай падает. Дикие стада переселяются в более здоровые районы.", quiet);
            GUILayout.Label(f.natureReport, f.lostSpecies > 0 ? danger : body);
        }

        private void WildlifeReport(ColonyRuntime game, ColonyState s)
        {
            FrontierState f = s.frontier;
            GUILayout.Label("Дикие популяции", heading);
            bool studied = s.HasResearch(ResearchKind.FieldBiology);
            if (!studied) JumpProject(game, ResearchKind.FieldBiology);
            for (int k = 0; k < 4; k++)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(FrontierState.Animals[k], positive);
                GUILayout.Label(FrontierState.Jobs[k], body);
                if (studied) GUILayout.Label($"Запад   {f.wild[k]}      Долина   {f.wild[4+k]}      Восток   {f.wild[8+k]}",
                    f.WildCount(k) < 6 ? danger : quiet);
                GUILayout.EndVertical();
            }
            GUILayout.Label("Питомники", heading);
            GUILayout.Label($"За сутки · фильтрация {f.filterBonus}, очистка почвы {f.dustBonus}, грузоподъёмность +{f.packBonus}.", body);
            GUILayout.Label("Корм доставляется с корабля из избытка сверх суточной нормы. Если два дня нет ухода, стадо теряет одну особь.", quiet);
            if (studied) PlaceFromFrontier(game, s, BuildingKind.Preserve);
            foreach (ColonyBuilding b in s.buildings)
            {
                if (!b.IsComplete || b.kind != BuildingKind.Preserve) continue;
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(CityGrid.Name(s, b.id), heading);
                HerdPanel(game, s, b);
                GUILayout.EndVertical();
            }
        }

        private void HerdPanel(ColonyRuntime game, ColonyState s, ColonyBuilding b)
        {
            int region = FrontierState.Region(b.Footprint.X);
            bool civil = CivilControl(game, s);
            GUILayout.Label($"{FrontierState.Regions[region]} · смотритель {b.industryWorkersPresent}/1 · корм {b.bins[0]}/6", body);
            if (b.captive == 0)
            {
                GUILayout.Label("Выберите пару из своего района. Две последние особи могут стать последним стадом вида.", quiet);
                for (int k = 0; k < 4; k++)
                {
                    int n = s.frontier.wild[4 * region + k];
                    FrontierButton(game, FrontierState.Animals[k] + " · в природе " + n, civil && n >= 2 &&
                        b.industryWorkersPresent > 0, CommandKind.ManageHabitat, k, b.id);
                }
                return;
            }
            GUILayout.Label($"{FrontierState.Animals[b.species]} · {b.captive}/8    Приручение {b.trained}/2", positive);
            GUILayout.Label(FrontierState.Jobs[b.species], quiet);
            GUILayout.Label($"{b.supplyNote} · корм на сутки {(b.captive + 2) / 3} · без ухода {b.lostFeedDays}/2",
                b.lostFeedDays > 0 ? danger : body);
            GUILayout.Label("Интенсивный режим удваивает отдачу и отнимает одну особь каждые вторые сутки. При разведении стадо растёт без отдачи.", quiet);
            for (int m = 0; m < 3; m++)
                FrontierButton(game, (b.husbandry == m ? "• " : "") + HerdModes[m], civil && b.husbandry != m,
                    CommandKind.ManageHabitat, 4 + m, b.id);
            if (b.species == 2)
            {
                FrontierButton(game, (b.husbandry == 3 ? "• " : "") + "Рекультивация", civil && b.husbandry != 3,
                    CommandKind.ManageHabitat, 8, b.id);
                GUILayout.Label($"Волокно {b.bins[(int)ColonyCargo.Fiber]}/2. Приручённые веера с помощью смотрителя закрепляют до 4 клеток за 1 волокно в сутки. Нужен корм. Сухая добыча по-прежнему опасна.", quiet);
            }
            FrontierButton(game, "Выпустить стадо в этом районе", civil, CommandKind.ManageHabitat, 7, b.id);
        }

        private void InventoryReport(ColonyRuntime game, ColonyState s)
        {
            GUILayout.Label("Склад корабля", heading);
            GUILayout.Label("Выберите ресурс для разбивки по местам хранения.", quiet);
            for (int i = 0; i < CargoStock.Count; i++)
            {
                int choice = i;
                var kind = (ColonyCargo)i;
                int amount = CargoStock.Ship(s, kind);
                int max = CargoStock.Limits[i];
                string count = kind == ColonyCargo.Water ? "местные баки" : $"{amount} / {max}";
                if (GUILayout.Button((choice == selectedCargo ? "• " : "") + CargoStock.Names[i] + "    " + count, splitButton))
                    pendingAction = () => { selectedCargo = choice; frontierScroll[3] = Vector2.zero; };
            }
            GUILayout.Label($"Еда для города · {s.food + s.enrichedFood} на {s.population} жителей", s.cityShortage > 0 ? danger : body);
            GUILayout.Label($"Снабженцы {s.frontier.suppliers} · грузоподъёмность +{s.frontier.packBonus}", body);
            if (!string.IsNullOrEmpty(s.frontier.delivery)) GUILayout.Label(s.frontier.delivery, quiet);
            GUILayout.Label("Районные склады", heading);
            PlaceFromFrontier(game, s, BuildingKind.Warehouse);
            foreach (ColonyBuilding b in s.buildings)
                if (b.IsComplete && b.kind == BuildingKind.Warehouse) WarehousePanel(game, s, b);
        }

        private void WarehousePanel(ColonyRuntime game, ColonyState s, ColonyBuilding b)
        {
            GUILayout.Label(CityGrid.Name(s, b.id) + " · " + StorageModes[b.warehouseMode], positive);
            GUILayout.Label("Авто · забирает излишки свыше 75% и возвращает запасы при падении ниже 50%. Резерв блокирует выдачу. Выдать возвращает всё на корабль по мере освобождения места.", quiet);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 3; i++)
                FrontierButton(game, StorageModes[i], CivilControl(game, s) && i != b.warehouseMode, CommandKind.SetDepotPolicy, i, b.id);
            GUILayout.EndHorizontal();
        }

        private void FreightReport(ColonyRuntime game, ColonyState s)
        {
            int i = selectedCargo;
            var kind = (ColonyCargo)i;
            GUILayout.Label(CargoStock.Names[i], heading);
            GUILayout.Label($"Корабль · {CargoStock.Ship(s, kind)}    Ждёт подбора · {s.frontier.dropped[i]}", body);
            int stored = 0, hauled = 0, committed = 0;
            foreach (ColonyBuilding b in s.buildings)
            {
                int n = b.bins[i];
                if (kind == ColonyCargo.Food) n += b.foodStock;
                if (kind == ColonyCargo.Raw) n += b.rawStock;
                if (kind == ColonyCargo.Water) n += b.waterStock;
                if (kind == ColonyCargo.Clay) n += b.clayBatch;
                if (ColonyDevelopment.IsFactory(b.kind) && ColonyLogistics.ProductKind(b.kind) == kind) n += b.productStock;
                int reserved = !b.IsBlueprint ? 0 : kind == ColonyCargo.Materials ? b.reservedMaterials + b.deliveredMaterials :
                    kind == ColonyCargo.Metal ? b.reservedMetal + b.deliveredMetal :
                    kind == ColonyCargo.Bricks ? b.reservedBricks + b.deliveredBricks : 0;
                stored += n;
                committed += reserved;
                if (n > 0) GUILayout.Label(CityGrid.Name(s, b.id) + " · " + n, quiet);
                if (reserved > 0) GUILayout.Label($"Стройка №{b.id} · в резерве и доставлено {reserved}", quiet);
            }
            foreach (ColonyPerson p in s.logistics.people)
                if (p.cargo > 0 && p.cargoKind == kind)
                {
                    hauled += p.cargo;
                    GUILayout.Label($"{p.firstName} {p.lastName} · в пути {p.cargo}", quiet);
                }
            if (kind == ColonyCargo.Food)
                foreach (ColonyFighter member in s.battle.fighters) committed += member.meals;
            GUILayout.Label($"В зданиях · {stored}    В пути · {hauled}    Выделено · {committed}", positive);
            if (kind == ColonyCargo.Organics)
                GUILayout.Label("Жилые модули → корабль → фермы. На урожай за такт требуется 5 долей. У каждой фермы собственный запас.", quiet);
            if (kind == ColonyCargo.Medicine)
                GUILayout.Label("Для лечения нужен комплект в самом госпитале. Снабженцы пополняют запас до трёх.", quiet);
            GUILayout.Label("Технологическая независимость", heading);
            GUILayout.Label("Металл и стройматериалы → детали → платы → станки и машины. Нужны рабочие, электричество и доставка ко входам.", body);
            FrontierState f = s.frontier;
            GUILayout.Label($"Изготовлено · деталей {f.made[(int)ColonyCargo.Parts]}   плат {f.made[(int)ColonyCargo.Circuits]}   станков {f.made[(int)ColonyCargo.Machines]}   машин {f.made[(int)ColonyCargo.Vehicles]}", quiet);
            int workshops = 0, domestic = 0;
            foreach (ColonyBuilding shop in s.buildings)
            {
                if (!shop.IsComplete || !ColonyDevelopment.IsFactory(shop.kind)) continue;
                workshops++;
                if (shop.retrofitted) domestic++;
            }
            CityMeter("Заменено земных станков", $"{domestic} / {workshops}", domestic / (float)Mathf.Max(1, workshops), Green);
            GUILayout.Label("Снабженцы развозят станки в мастерские и литейные, а машины в депо. Старые предприятия сохраняют ручной режим.", quiet);
            PlaceFromFrontier(game, s, BuildingKind.PrecisionShop);
            PlaceFromFrontier(game, s, BuildingKind.ElectronicsPlant);
            PlaceFromFrontier(game, s, BuildingKind.AssemblyHall);
            foreach (ColonyBuilding b in s.buildings)
            {
                if (!b.IsComplete || (!CargoStock.Factory(b.kind) && !ColonyDevelopment.IsFactory(b.kind) &&
                    b.kind != BuildingKind.Depot && b.kind != BuildingKind.Quarry)) continue;
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(CityGrid.Name(s, b.id), positive);
                DrawFrontierBuilding(game, s, b);
                GUILayout.EndVertical();
            }
        }

        private void DrawFrontierBuilding(ColonyRuntime game, ColonyState s, ColonyBuilding b)
        {
            if (b.kind == BuildingKind.Farm && b.bins[(int)ColonyCargo.Organics] < ColonySimulation.WastePerFarm)
                GUILayout.Label("Для урожая нужно 5 долей органики. Снабженцы доставляют её с корабля.", alert);
            if (b.kind == BuildingKind.Farm)
                GUILayout.Label($"Хранилище {b.foodStock}/{CargoStock.FarmLimit} · урожай с учётом среды {s.frontier.HarvestFactor(s,b):P0}", body);
            if (b.kind == BuildingKind.Quarry)
            {
                GUILayout.Label($"Сырьё {b.rawStock}/{CargoStock.OreLimit}", body);
                if (b.subsidedUntil > s.tick) GUILayout.Label($"Просадка грунта · ещё {b.subsidedUntil - s.tick} такт.", danger);
            }
            if (ColonyDevelopment.IsFactory(b.kind))
            {
                GUILayout.Label($"Готово к вывозу {b.productStock}/{CargoStock.ProductLimit} · " +
                    (!b.retrofitted ? "земная оснастка" : b.ToolReady ? "местный станок, с током +1 ед." : "ручной режим"), body);
                if (b.retrofitted)
                {
                    GUILayout.Label($"Износ станка {b.toolWear}/{ColonyBuilding.ToolLife} · ремонтов {b.repairedTools} · деталей {b.bins[(int)ColonyCargo.Parts]}",
                        b.ToolReady ? quiet : alert);
                    GUILayout.Label(b.ToolReady ? "На половине ресурса снабженцы закажут 1 деталь для ремонта." :
                        "Нужны рабочий и 1 деталь на месте. До ремонта нет прибавки от станка.", quiet);
                }
            }
            if (b.kind == BuildingKind.Preserve) HerdPanel(game, s, b);
            if (b.kind == BuildingKind.Warehouse) WarehousePanel(game, s, b);
            if (b.kind == BuildingKind.Depot) GUILayout.Label($"Местные машины {b.wearCycles}/3 · до {3 + b.wearCycles} участков на вид транспорта.", body);
            if (CargoStock.Factory(b.kind))
            {
                GUILayout.Label(CargoStock.Recipe(b), body);
                GUILayout.Label($"Работник {b.industryWorkersPresent}/1 · " +
                    (b.Served(ServiceKind.Power) ? "есть питание" : "нет питания"), quiet);
                if (!string.IsNullOrEmpty(b.supplyNote)) GUILayout.Label(b.supplyNote, body);
                if (b.kind == BuildingKind.AssemblyHall)
                {
                    if (!s.HasResearch(ResearchKind.MotorWorks)) JumpProject(game, ResearchKind.MotorWorks);
                    else
                    {
                        GUILayout.BeginHorizontal();
                        for (int i = 0; i < 2; i++)
                            FrontierButton(game, i == 0 ? "Станки" : "Машины", CivilControl(game, s) && b.productionMode != i,
                                CommandKind.SetProduction, i, b.id);
                        GUILayout.EndHorizontal();
                    }
                }
            }
            if (!ColonyLogistics.UsesSupplies(b.kind)) return;
            for (int i = 0; i < CargoStock.Count; i++)
            {
                var k = (ColonyCargo)i;
                int waiting = CargoStock.Need(s, b, k);
                int local = b.bins[i];
                if (waiting == 0 && local == 0) continue;
                string status = waiting > 0 ? $" · заказ {waiting}" : "";
                GUILayout.Label($"{CargoStock.Names[i]}  {local}/{CargoStock.LocalLimit(b, k)}" + status, quiet);
            }
        }

        private void DepartmentReport(ColonyRuntime game, ColonyState s)
        {
            FrontierState f = s.frontier;
            GUILayout.Label("Бюджеты ведомств", heading);
            GUILayout.Label("До 20 ед. у каждого. Суточный доход растёт вместе с доверием. Программы стоят 3 ед. и действуют трое суток.", quiet);
            for (int i = 0; i < 2; i++)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(ColonyPaths.Branches[i], heading);
                CityMeter("Доверие", f.trust[i] + "%", f.trust[i] / 100f, i == 0 ? CivilBlue : Amber);
                GUILayout.Label($"Бюджет {f.funds[i]} / 20    +{1 + f.trust[i] / 50} в сутки", body);
                GUILayout.Label(i == 0 ? "Жители оценивают поддержку совета и доступность еды." :
                    "Для гарнизона важны обеспеченность пайками и численность бойцов на дежурстве.", quiet);
                bool allowed = game.Role == ColonyRole.Solo || game.Role == (i == 0 ? ColonyRole.Civilian : ColonyRole.Military);
                for (int k = i * 2; k < i * 2 + 2; k++)
                {
                    int remaining = ColonyPaths.Until(f, k) - s.tick;
                    bool available = k != 0 || s.HasResearch(ResearchKind.FieldBiology);
                    string suffix = remaining > 0 ? $" · {remaining} такт." : " · 3 ед.";
                    FrontierButton(game, ColonyPaths.Programs[k] + suffix, allowed && available && remaining <= 0 && f.funds[i] >= 3, CommandKind.DepartmentFund, k);
                    GUILayout.Label(ColonyPaths.ProgramText[k], quiet);
                    if (!available) JumpProject(game, ResearchKind.FieldBiology);
                }
                GUILayout.EndVertical();
            }
            GUILayout.Label("Действующий курс", heading);
            GUILayout.Label(ColonyPaths.Names[f.path], positive);
            GUILayout.Label(ColonyPaths.Effects[f.path], body);
            if (f.path != 0)
            {
                GUILayout.Label(ColonyPaths.Reactions(f.path), quiet);
                bool onTrack = ColonyPaths.MeetsGoal(s, f.path, out string goal);
                GUILayout.Label(goal, onTrack ? positive : quiet);
                CityMeter("Цель выполнялась", Mathf.Min(3, f.pathDays) + " / 3 дн.", f.pathDays / 3f, Green);
            }
        }

        private void StrategyReport(ColonyRuntime game, ColonyState s)
        {
            FrontierState f = s.frontier;
            GUILayout.Label("Автономия колонии", heading);
            if (f.autonomyDay > 0)
                GUILayout.Label($"Декларация подписана на {f.autonomyDay}-й день. Колония продолжает развиваться.", positive);
            else
            {
                GUILayout.Label($"Целей разных курсов · {ColonyPaths.Completed(f)}/2", body);
                CityMeter("Стабильность", $"{f.stableDays}/5 суток", f.stableDays / 5f, Green);
                string issue = ColonyPaths.StabilityIssue(s);
                GUILayout.Label(issue ?? (f.stableDays == 5 ? "Можно подписать декларацию." : "Все условия выполняются."), issue == null ? positive : quiet);
                GUILayout.Label("Проверка каждые сутки. 30 жителей в модулях, запас еды на сутки без голода, лояльность от 60%, без забастовок и прорывов. При угрозе нужны двое боеспособных и снабжение или перемирие.", quiet);
            }
            GUILayout.Label("Совместные решения", heading);
            GUILayout.Label(f.councilReport, body);
            for (int i = 0; i < s.border.settlements.Count; i++)
            {
                int remaining = s.border.settlements[i].truceUntil - s.tick;
                if (remaining > 0) GUILayout.Label($"Перемирие · поселение {i + 1} · ещё {remaining} такт.", positive);
            }
            bool pending = f.proposal != 0;
            int id = pending ? f.proposal : proposedCourse;
            if (pending)
            {
                bool own = game.Role != ColonyRole.Solo && (game.Role == ColonyRole.Military ? 1 : 0) == f.proposedBy;
                GUILayout.Label($"Инициатор · {ColonyPaths.Branches[f.proposedBy]}    Срок · {f.expires - s.tick} такт.", alert);
                GUILayout.Label(ColonyPaths.Names[id], heading);
                GUILayout.Label(ColonyPaths.Effects[id], body);
                if (id <= 5) GUILayout.Label(ColonyPaths.Reactions(id), quiet);
                GUILayout.Label($"При принятии с каждого бюджета спишется {ColonyPaths.Price(id)} ед. Доверие обоим +3.", quiet);
                string issue = ColonyPaths.Blocker(s, id);
                if (issue != null) GUILayout.Label(issue, danger);
                if (own) GUILayout.Label("Ожидается ответ второго игрока.", quiet);
                GUILayout.BeginHorizontal();
                if (!own) FrontierButton(game, "Подтвердить", issue == null, CommandKind.CouncilResponse, 1, 0, f.decisionId);
                FrontierButton(game, own || game.Role == ColonyRole.Solo ? "Отозвать" : "Отклонить", true,
                    CommandKind.CouncilResponse, 0, 0, f.decisionId);
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label("Вдвоём решение подтверждает второй игрок. В соло обе подписи ваши. На ответ даётся двое суток. При отказе доверие к инициатору −2.", quiet);
                GUILayout.Label("Менять курс можно раз в пять суток. Удержите цель три дня подряд, чтобы впервые получить +10 к довольству.", quiet);
                for (int i = 1; i < ColonyPaths.Names.Length; i++)
                {
                    int option = i;
                    if (i == 6) GUILayout.Label("Разовые программы", heading);
                    if (i == ColonyPaths.FirstTruce && s.border.settlements.Count > 0)
                        GUILayout.Label("Переговоры", heading);
                    if (i == ColonyPaths.Autonomy && f.autonomyDay == 0)
                        GUILayout.Label("Итог экспедиции", heading);
                    if (i >= ColonyPaths.FirstTruce + s.border.settlements.Count && i < ColonyPaths.Autonomy) continue;
                    if (i == ColonyPaths.Autonomy && f.autonomyDay > 0) continue;
                    bool achieved = (f.achieved & (1 << option)) != 0;
                    string item = (id == i ? "• " : "") + ColonyPaths.Names[i] + (achieved ? " · цель достигнута" : f.path == i ? " · действует" : "");
                    if (GUILayout.Button(item, splitButton)) pendingAction = () => proposedCourse = option;
                    if (id != i) continue;
                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.Label(ColonyPaths.Effects[id], body);
                    if (id <= 5)
                    {
                        GUILayout.Label(ColonyPaths.Reactions(id), quiet);
                        ColonyPaths.MeetsGoal(s, id, out string goal);
                        GUILayout.Label(goal, quiet);
                    }
                    string issue = ColonyPaths.Blocker(s, id);
                    if (s.tick < f.nextProposal) issue = "Дождитесь следующего такта.";
                    if (issue != null) GUILayout.Label(issue, alert);
                    FrontierButton(game, "Предложить · по " + ColonyPaths.Price(id) + " ед. с каждого", issue == null,
                        CommandKind.CouncilProposal, id);
                    GUILayout.EndVertical();
                }
            }
        }
    }
}
