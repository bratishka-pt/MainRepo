using System;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed class ColonyHud
    {
        private const float Margin = 8f;
        private const float SummaryHeight = 82f;
        private bool resourcesOpen;
        private bool defenseOpen;
        private bool creating;
        private bool compactLeft;
        private bool compactRight;
        private Vector2 detailScroll;
        private GUIStyle centered;
        private GUIStyle positive;
        private static readonly Color Panel = new Color(0.11f, 0.15f, 0.17f, 0.97f);
        private static readonly Color Surface = new Color(0.16f, 0.21f, 0.23f);
        private static readonly Color Ink = new Color(0.93f, 0.94f, 0.90f);
        private static readonly Color Muted = new Color(0.74f, 0.81f, 0.82f);
        private static readonly Color Amber = new Color(0.99f, 0.76f, 0.41f);
        private static readonly Color Red = new Color(1f, 0.56f, 0.49f);
        private static readonly Color Green = new Color(0.57f, 0.82f, 0.64f);
        private static readonly string[] SectorNames = { "Север", "Восток", "Запад", "Резерв" };
        private static readonly BuildingKind[] Buildable =
        {
            BuildingKind.Housing, BuildingKind.Farm, BuildingKind.Outpost, BuildingKind.Recreation, BuildingKind.BrickPress,
            BuildingKind.Quarry, BuildingKind.Workshop, BuildingKind.Foundry, BuildingKind.WindGenerator
        };

        private Vector2 leftScroll;
        private Vector2 rightScroll;
        private Vector2 researchScroll;
        private string address = "127.0.0.1";
        private string portText = "7777";
        private bool showingGame;
        private bool showingDetail;
        private bool researchOpen;
        private Action pendingAction;
        private GUIStyle heading;
        private GUIStyle body;
        private GUIStyle quiet;
        private GUIStyle alert;
        private GUIStyle danger;
        private GUIStyle number;
        private GUIStyle button;

        private static Rect HeaderRect => new Rect(Margin, Margin, Screen.width - Margin * 2f, 46f);
        private static Rect FooterRect => new Rect(Margin, Mathf.Max(Margin, Screen.height - 66f), Screen.width - Margin * 2f, 58f);
        private static float SidebarY => HeaderRect.yMax + Margin;
        private static float SidebarHeight => Mathf.Max(0f, FooterRect.yMin - Margin - SidebarY);
        private Rect LeftRect => new Rect(Margin, SidebarY, Mathf.Min(330f, Screen.width * 0.39f),
            compactLeft ? Mathf.Min(SidebarHeight, 162f) : SidebarHeight);
        private Rect RightRect
        {
            get
            {
                float width = Mathf.Min(310f, Screen.width * 0.32f);
                return new Rect(Screen.width - width - Margin, SidebarY, width,
                    compactRight ? Mathf.Min(SidebarHeight, 202f) : SidebarHeight);
            }
        }
        private static Rect DetailRect
        {
            get
            {
                float width = Mathf.Min(374f, Screen.width - 2f * Margin);
                float height = Mathf.Min(266f, SidebarHeight);
                float y = Mathf.Max(Margin, FooterRect.yMin - height - Margin);
                return new Rect((Screen.width - width) * 0.5f, y, width, height);
            }
        }

        public bool IsOverPanel(Vector2 pointer)
        {
            if (!showingGame)
                return false;

            var point = new Vector2(pointer.x, Screen.height - pointer.y);
            return researchOpen || HeaderRect.Contains(point) || FooterRect.Contains(point)
                || LeftRect.Contains(point) || RightRect.Contains(point) || (showingDetail && DetailRect.Contains(point));
        }

        public void Draw(ColonyRuntime game)
        {
            if (heading == null)
                CreateStyles();

            ColonyState state = game.State;
            showingGame = game.IsInGame && state != null;
            ColonyPerson person = game.SelectedPerson;
            showingDetail = showingGame && !researchOpen && (person != null || game.InspectingLanding || game.InspectedBuilding != null);
            pendingAction = null;
            if (!showingGame)
            {
                researchOpen = resourcesOpen = defenseOpen = false;
                DrawSession(game);
            }
            else
            {
                compactLeft = !resourcesOpen && (game.Role == ColonyRole.Military || state.ended)
                    && !state.buildings.Exists(building => !building.IsComplete);
                compactRight = !defenseOpen && (game.Role == ColonyRole.Civilian || state.ended);
                bool wasEnabled = GUI.enabled;
                bool overDetail = showingDetail && DetailRect.Contains(Event.current.mousePosition);
                GUI.enabled = wasEnabled && !researchOpen && !overDetail;
                DrawHeader(game, state);
                if (SidebarHeight > 30f)
                {
                    DrawLeft(game, state);
                    DrawRight(game, state);
                }

                DrawFooter(game, state);
                GUI.enabled = wasEnabled;
                if (researchOpen)
                    DrawResearch(game, state);
                else if (showingDetail)
                    DrawDetail(game, person, game.InspectedBuilding);
            }

            // Apply UI actions after drawing, so role and session changes cannot invalidate an IMGUI layout.
            pendingAction?.Invoke();
        }

        private void CreateStyles()
        {
            heading = LabelStyle(Ink, 15, FontStyle.Bold);
            body = LabelStyle(Ink, 12, FontStyle.Normal);
            quiet = LabelStyle(Muted, 11, FontStyle.Normal);
            alert = LabelStyle(Amber, 12, FontStyle.Bold);
            danger = LabelStyle(Red, 12, FontStyle.Bold);
            number = LabelStyle(Ink, 23, FontStyle.Bold);
            number.alignment = TextAnchor.MiddleCenter;
            centered = LabelStyle(Muted, 12, FontStyle.Normal);
            centered.alignment = TextAnchor.MiddleCenter;
            positive = LabelStyle(Green, 13, FontStyle.Bold);
            button = new GUIStyle(GUI.skin.button)
            {
                wordWrap = true, fontSize = 13, padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(3, 3, 3, 3)
            };
            button.normal.textColor = Ink;
            button.hover.textColor = Green;
        }

        private static GUIStyle LabelStyle(Color color, int size, FontStyle weight)
        {
            var style = new GUIStyle(GUI.skin.label)
            {
                wordWrap = true,
                fontSize = size,
                fontStyle = weight,
                clipping = TextClipping.Clip
            };
            style.normal.textColor = color;
            return style;
        }

        private void DrawSession(ColonyRuntime game)
        {
            float width = Mathf.Min(456f, Screen.width - 2f * Margin);
            var menu = new Rect((Screen.width - width) * 0.5f, Mathf.Max(Margin, (Screen.height - 404f) * 0.5f), width, Mathf.Min(404f, Screen.height - 2f * Margin));
            Frame(menu);
            GUILayout.BeginArea(Inset(menu, 12f));
            GUILayout.Label("Колония", number);
            GUILayout.Space(10f);
            if (game.IsInGame)
            {
                GUILayout.Label("Ожидаем состояние колонии…", body);
                if (GUILayout.Button("В меню", button))
                    pendingAction = game.Leave;
            }
            else
            {
                if (GUILayout.Button("Играть одному", button))
                    pendingAction = () => { creating = false; game.StartSolo(); };
                GUILayout.Space(8f);
                GUILayout.Label("Локальная сеть", heading);
                if (!creating)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("IPv4 хоста", body, GUILayout.Width(90f));
                    address = GUILayout.TextField(address, 64);
                    GUILayout.EndHorizontal();
                }
                GUILayout.BeginHorizontal();
                GUILayout.Label("Порт", body, GUILayout.Width(90f));
                portText = GUILayout.TextField(portText, 5);
                GUILayout.EndHorizontal();

                bool validPort = int.TryParse(portText, out int port) && port > 0 && port <= 65535;
                bool wasEnabled = GUI.enabled;
                if (creating)
                {
                    GUILayout.Label("Выберите свою роль для создания сессии", quiet);
                    GUI.enabled = wasEnabled && validPort;
                    if (GUILayout.Button("Министр распоряжения людскими ресурсами", button))
                        pendingAction = () => { creating = false; game.StartHost(port, ColonyRole.Civilian); };
                    if (GUILayout.Button("Министр войны", button))
                        pendingAction = () => { creating = false; game.StartHost(port, ColonyRole.Military); };
                    GUI.enabled = wasEnabled;
                    if (GUILayout.Button("Назад", button))
                        pendingAction = () => creating = false;
                }
                else
                {
                    if (GUILayout.Button("Создать сессию", button))
                        pendingAction = () => creating = true;
                    GUI.enabled = wasEnabled && validPort && !string.IsNullOrWhiteSpace(address);
                    if (GUILayout.Button("Подключиться", button))
                        pendingAction = () => game.Join(address.Trim(), port);
                    GUI.enabled = wasEnabled;
                    GUILayout.Label("При подключении вы получите свободную роль.", quiet);
                }
                if (!validPort)
                    GUILayout.Label("Диапазон портов — 1–65535.", alert);
            }

            if (!string.IsNullOrWhiteSpace(game.Status))
                GUILayout.Label(game.Status, alert);
            GUILayout.EndArea();
        }

        private void DrawHeader(ColonyRuntime game, ColonyState state)
        {
            Rect area = HeaderRect;
            Fill(area, Panel);
            GUILayout.BeginArea(new Rect(area.x + 7f, area.y + 6f, area.width - 14f, 35f));
            GUILayout.BeginHorizontal();
            string role = game.Role == ColonyRole.Solo ? "Соло" :
                game.Role == ColonyRole.Civilian ? "Людские ресурсы" : "Министр войны";
            int ticks = ColonySimulation.TicksPerDay;
            string time = $"День {state.tick / ticks + 1}  ·  такт {state.tick % ticks + 1}/{ticks}";
            GUILayout.Label($"{role}  /  {time}", heading);
            GUILayout.FlexibleSpace();
            bool wasEnabled = GUI.enabled;
            float resumeLock = game.ResumeLockedSeconds;
            GUI.enabled = wasEnabled && CanSend(game, state) && resumeLock <= 0f;
            string pauseLabel = resumeLock > 0f ? $"Пауза · {Mathf.CeilToInt(resumeLock)} с" :
                state.paused ? "Продолжить" : "Пауза";
            if (GUILayout.Button(pauseLabel, button))
                Send(game, CommandKind.TogglePause);
            GUI.enabled = wasEnabled;
            if (GUILayout.Button("Технологии", button))
                pendingAction = () => researchOpen = !researchOpen;
            if (GUILayout.Button("Меню", button))
                pendingAction = game.Leave;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawSummary(ColonyState state)
        {
            Rect area = GUILayoutUtility.GetRect(0f, SummaryHeight, GUILayout.ExpandWidth(true));
            Fill(area, Surface);
            float width = area.width / 3f;
            bool complete = state.tick >= ColonySimulation.TicksPerDay;
            string balance = complete ? state.dailyBalance.ToString("+0;−0;0") : "—";
            Color tone = !complete || state.dailyBalance == 0 ? Ink : state.dailyBalance > 0 ? Green : Red;
            DrawMetric(area.x, "Жители", state.population.ToString(), $"Мест {state.housingCapacity}", Ink);
            DrawMetric(area.x + width, "Баланс", balance, "за сутки", tone);
            DrawMetric(area.x + 2 * width, "Брикеты", state.TotalFood.ToString(),
                complete ? $"{state.foodProduced} в сутки" : "на складе", Ink);

            void DrawMetric(float x, string label, string value, string caption, Color color)
            {
                GUI.Label(new Rect(x, area.y + 3f, width, 20f), label, centered);
                number.normal.textColor = color;
                GUI.Label(new Rect(x, area.y + 21f, width, 33f), value, number);
                number.normal.textColor = Ink;
                GUI.Label(new Rect(x, area.y + 54f, width, 23f), caption, centered);
            }
        }

        private void DrawResources(ColonyState state)
        {
            bool complete = state.tick >= ColonySimulation.TicksPerDay;
            DailyResources totals = complete ? state.lastDay : state.today;
            GUILayout.Label(complete ? "За последние полные сутки" : "С начала первых суток", quiet);
            Row("Ресурс", "Запас", "Приход / расход", true);
            Row("Жители", state.population.ToString(), $"{totals.residentsIn} / {totals.residentsOut}");
            Row("Свободные материалы", state.materials.ToString(), $"{totals.materialsIn} / {totals.materialsOut}");
            if (state.HasResearch(ResearchKind.LocalMaterials))
            {
                int totalRaw = state.rawMaterials + state.localRawStock + state.rawInTransit;
                Row("Сырьё всего", totalRaw.ToString(), $"{totals.rawMaterialsIn} / {totals.rawMaterialsOut}");
                GUILayout.Label($"Сырьё на складе · {state.rawMaterials}, в пути · {state.rawInTransit}", quiet);
                Row("Свободный металл", state.metal.ToString(), $"{totals.metalIn} / {totals.metalOut}");
            }
            if (state.industryCourierWorkers > 0 || state.buildings.Exists(building => !building.HasConstructionSupplies))
                GUILayout.Label(state.logistics.industryCourierStatus, quiet);
            if (state.HasResearch(ResearchKind.Electrification))
                GUILayout.Label($"Доступная мощность · {state.industryPower} ед. за такт", quiet);
            Row("Данные разведки", state.blueprints.ToString(), $"{totals.blueprintsIn} / {totals.blueprintsOut}");
            Row(ColonySimulation.WasteName, $"{state.wasteFifths / 5f:0.##}",
                $"{totals.wasteInFifths / 5f:0.##} / {totals.wasteOutFifths / 5f:0.##}");
            Row(ColonySimulation.FoodBrickName, (state.TotalFood - state.enrichedFood).ToString(),
                $"{totals.basicIn} / {totals.basicOut}");
            if (state.HasResearch(ResearchKind.EnrichedFood))
                Row(ColonySimulation.EnrichedName, state.enrichedFood.ToString(),
                    $"{totals.enrichedIn} / {totals.enrichedOut}");
            GUILayout.Space(8f);

            void Row(string resource, string quantity, string flows, bool header = false)
            {
                float width = LeftRect.width - 36f;
                float stockWidth = Mathf.Max(44f, width * 0.18f);
                float flowWidth = Mathf.Max(70f, width * 0.34f);
                float nameWidth = width - stockWidth - flowWidth;
                GUIStyle label = header ? alert : body;
                float height = Mathf.Max(34f, label.CalcHeight(new GUIContent(resource), nameWidth - 8f) + 10f,
                    centered.CalcHeight(new GUIContent(flows), flowWidth - 4f) + 8f);
                Rect row = GUILayoutUtility.GetRect(width, height, GUILayout.ExpandWidth(false));
                if (header)
                    Fill(row, Surface);
                Fill(new Rect(row.x, row.yMax - 1f, width, 1f), Surface);
                GUI.Label(new Rect(row.x + 4f, row.y + 4f, nameWidth - 8f, height - 8f), resource, label);
                GUI.Label(new Rect(row.x + nameWidth, row.y, stockWidth, height), quantity, centered);
                GUI.Label(new Rect(row.x + nameWidth + stockWidth, row.y, flowWidth, height), flows, centered);
            }
        }

        private bool DemolitionButton(string text)
        {
            Color previous = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.38f, 0.28f);
            bool pressed = GUILayout.Button(text, button, GUILayout.MinHeight(32f));
            GUI.backgroundColor = previous;
            return pressed;
        }

        private void DrawLeft(ColonyRuntime game, ColonyState state)
        {
            Frame(LeftRect);
            GUILayout.BeginArea(Inset(LeftRect, 7f));
            DrawSummary(state);
            if (state.cityShortage > 0)
                GUILayout.Label(state.cityStatus, danger);
            if (GUILayout.Button(resourcesOpen ? "−  Скрыть ресурсы" : "+  Ресурсы и снабжение", button))
                pendingAction = () => { resourcesOpen = !resourcesOpen; leftScroll = Vector2.zero; };
            leftScroll = GUILayout.BeginScrollView(leftScroll);
            if (resourcesOpen)
                DrawResources(state);
            if (game.Role != ColonyRole.Military && !state.ended)
            {
                GUILayout.Label("Строительство", heading);
                if (GUILayout.Button(game.SnapToGrid ? "Режим · по сетке" : "Режим · свободно", button))
                    pendingAction = game.ToggleGrid;
                foreach (BuildingKind kind in Buildable)
                {
                    if (ColonyDevelopment.BuildingUnlocked(state, ColonyDevelopment.GetBuilding(kind)))
                        DrawBuildButton(game, state, kind);
                }
                if (game.IsPlacing && GUILayout.Button("Отменить размещение", button))
                    pendingAction = game.CancelPlacement;
                GUILayout.Space(8f);
                if (DemolitionButton(game.IsDemolishing ? "Отменить снос" : "Снести постройку"))
                    pendingAction = game.ToggleDemolition;
                GUILayout.Space(5f);
            }

            DrawProjects(state);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawBuildButton(ColonyRuntime game, ColonyState state, BuildingKind kind)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(kind);
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && state.materials >= plan.Materials && state.metal >= plan.Metal &&
                (kind != BuildingKind.Housing || ColonyDevelopment.HousingError(state) == null);
            bool selected = game.IsPlacing && game.SelectedBuilding == kind;
            string residents = kind == BuildingKind.Housing ? $" + {ColonySimulation.HousingResidents} жителей" : "";
            string metal = plan.Metal > 0 ? $" · {plan.Metal} металла" : "";
            if (GUILayout.Button($"{(selected ? "• " : "")}{plan.Name} · {plan.Materials} мат.{metal}{residents}", button))
                pendingAction = () => game.SelectBuilding(kind);
            GUI.enabled = wasEnabled;
        }

        private void DrawProjects(ColonyState state)
        {
            if (!state.buildings.Exists(building => !building.IsComplete))
                return;

            GUILayout.Label($"Строители · {state.constructionWorkers}", heading);
            foreach (ColonyBuilding project in state.buildings)
            {
                if (project.IsComplete)
                    continue;

                BuildingPlan plan = ColonyDevelopment.GetBuilding(project.kind);
                string stage = project.IsBlueprint ? "Чертёж" : project.workLeft > plan.AssemblyWork ? "Фундамент" : "Сборка";
                int percent = Mathf.FloorToInt(100f * (1f - project.workLeft / plan.TotalWork));
                GUILayout.Label($"{plan.Name} · {stage} {percent}%", body);
                Rect progress = GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
                Fill(progress, Surface);
                if (percent > 0)
                    Fill(new Rect(progress.x, progress.y, progress.width * percent / 100f, progress.height), Amber);
                DrawConstructionStatus(project, plan);
            }
            GUILayout.Space(5f);
        }

        private void DrawConstructionStatus(ColonyBuilding site, BuildingPlan plan)
        {
            if (site.IsBlueprint)
            {
                string metal = plan.Metal > 0 ? $" · металл {site.deliveredMetal}/{plan.Metal}" : "";
                GUILayout.Label($"Доставлено · материалы {site.deliveredMaterials}/{plan.Materials}{metal}", body);
            }
            if (!site.HasConstructionSupplies)
                GUILayout.Label("Ожидает доставку со склада.", alert);
            else if (site.buildersPresent == 0)
                GUILayout.Label(site.builders == 0 ? "Ожидает свободных строителей." : "Строители в пути.", alert);
            else
                GUILayout.Label($"Строители на площадке · {site.buildersPresent}/{site.builders}", quiet);
        }

        private void DrawRight(ColonyRuntime game, ColonyState state)
        {
            Frame(RightRect);
            GUILayout.BeginArea(Inset(RightRect, 7f));
            rightScroll = GUILayout.BeginScrollView(rightScroll);
            GUILayout.Label("Обстановка", heading);
            if (state.ended)
                GUILayout.Label(state.won ? "Колония выстояла" : "Плацдарм потерян", state.won ? heading : danger);
            else if (state.battle.active)
                GUILayout.Label($"Бой · {SectorName(state.incomingSector)}", danger);
            else if (state.raidArea.IsClosed)
                GUILayout.Label($"Тропа перекрыта ещё на {state.raidArea.opensAtTick - state.tick} такт. Красный участок на карте.", danger);
            else if (state.raidArea.tiles.Count > 0)
                GUILayout.Label($"Под ударом — {SectorName(state.incomingSector)}. Жёлтый участок на карте.", alert);

            if (!state.ended && state.nextRaidTick > state.tick)
                GUILayout.Label($"Налёт через {state.nextRaidTick - state.tick} такт. · сила {state.raidStrength}", body);
            if (GUILayout.Button(defenseOpen ? "−  Скрыть подробности" : "+  Сводка и снабжение постов", button))
                pendingAction = () => defenseOpen = !defenseOpen;
            if (defenseOpen)
                DrawDefenseDetails(game, state);
            GUILayout.Label($"Готовы к бою · {state.garrisonReady} из {state.garrisonWorkers}", body);
            if (game.Role != ColonyRole.Civilian && !state.ended)
                DrawDefenseOrders(game, state);

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawDefenseDetails(ColonyRuntime game, ColonyState state)
        {
            GUILayout.Label($"Отбито {state.raidsSurvived} · прорывов {state.raidBreaches}", quiet);
            if (state.battle.active)
                GUILayout.Label($"В бою · гарнизон {state.battle.defendersAlive} · нападающие {state.battle.attackersAlive}", body);
            if (state.battle.active || state.raidsSurvived + state.raidBreaches > 0)
                GUILayout.Label($"Потери · гарнизон {state.battle.defenderLosses} · нападающие {state.battle.attackerLosses}", quiet);
            GUILayout.Space(5f);
            GUILayout.Label("Гарнизон", heading);
            GUILayout.Label($"Позиция · {SectorName(state.protectedSector)}", body);
            GUILayout.Label($"На постах {state.garrisonWorkersPresent}/{state.garrisonWorkers} · готовы к бою {state.garrisonReady}", body);
            if (!state.ended && !state.battle.active && state.restCapacity > 0 && state.garrisonWorkers > 0)
            {
                if (state.GarrisonOnAlert)
                    GUILayout.Label(state.garrisonReturning > 0
                        ? $"Тревога · возвращаются {state.garrisonReturning}"
                        : "Тревога · смены остаются на постах", alert);
                else
                    GUILayout.Label($"На перерыве {state.garrisonOnBreak} · возвращаются {state.garrisonReturning}", quiet);
            }
            if (state.garrisonWorkersPresent > 0 && state.garrisonRationLimit > 0)
                GUILayout.Label($"Запас по норме · {state.garrisonReserveDays} полн. сут.", body);
            GUILayout.Label(state.garrisonStatus, state.garrisonShortage > 0 ? alert : quiet);
            if (game.Role != ColonyRole.Military && CanSend(game, state))
                DrawAdjustment(game, $"Гарнизону · {state.garrisonRationLimit}", CommandKind.GarrisonRations,
                    state.garrisonRationLimit > 0, state.garrisonRationLimit < ColonySimulation.MaxRations);
        }

        private void DrawDefenseOrders(ColonyRuntime game, ColonyState state)
        {
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && CanSend(game, state);
            for (int sector = 0; sector < SectorNames.Length - 1; sector++)
            {
                GUILayout.BeginHorizontal();
                string sectorLabel = SectorName(sector);
                if (state.protectedSector == sector)
                    sectorLabel = "• " + sectorLabel;
                if (GUILayout.Button(sectorLabel, button, GUILayout.ExpandWidth(true)))
                    Send(game, CommandKind.Guard, sector);
                bool canMove = GUI.enabled;
                GUI.enabled = canMove && !state.battle.active && state.garrisonReady > 0;
                if (GUILayout.Button($"+ {state.fortifications[sector]}", button, GUILayout.Width(44f)))
                    Send(game, CommandKind.Fortify, sector);
                GUI.enabled = canMove;
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button(state.protectedSector == 3 ? "• Резерв" : "В резерв", button))
                Send(game, CommandKind.Guard, 3);
            GUILayout.Label("«+» укрепляет выбранный сектор.", quiet);
            GUILayout.Space(4f);

            bool away = state.sortieEndsAt > state.tick;
            if (away)
                GUILayout.Label($"Группа вернётся через {state.sortieEndsAt - state.tick} такт.", quiet);
            GUI.enabled = GUI.enabled && !away && !state.battle.active && state.garrisonReady >= 2;
            if (GUILayout.Button("Контратаковать", button))
                Send(game, CommandKind.Counterattack);
            if (GUILayout.Button("Разведка · укрепления", button))
                Send(game, CommandKind.Recon, 0);
            if (GUILayout.Button("Разведка · брикеты и материалы", button))
                Send(game, CommandKind.Recon, 1);
            GUI.enabled = wasEnabled;
        }

        private void DrawFooter(ColonyRuntime game, ColonyState state)
        {
            Rect area = FooterRect;
            Fill(area, Panel);
            string hint = state.eventText;
            GUIStyle style = body;
            if (game.IsDemolishing)
            {
                hint = "Снос · выберите постройку левой кнопкой и подтвердите стоимость в окне. ПКМ — отмена.";
                style = danger;
            }
            else if (!string.IsNullOrWhiteSpace(game.Status))
            {
                hint = game.Status;
                style = alert;
            }
            else if (game.IsPlacing)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(game.SelectedBuilding);
                string mode = game.SnapToGrid ? "по сетке" : "свободно";
                string people = game.SelectedBuilding == BuildingKind.Housing ? $" и {ColonySimulation.HousingResidents} жителей" : "";
                string metal = plan.Metal > 0 ? $" · {plan.Metal} металла" : "";
                hint = $"«{plan.Name}» · {plan.Materials} мат.{metal}{people} · {mode}. ЛКМ — заложить стройку, ПКМ — отменить.";
                style = alert;
            }

            GUI.Label(new Rect(area.x + 8f, area.y + 3f, area.width - 16f, 34f), hint, style);
            GUI.Label(new Rect(area.x + 8f, area.y + 36f, area.width - 16f, 20f),
                "WASD  движение   ·   Shift / Ctrl  высота   ·   Пробел  пауза   ·   ПКМ  отмена стройки или вращение   ·   Esc  отмена", quiet);
        }

        private void DrawDetail(ColonyRuntime game, ColonyPerson person, ColonyBuilding building)
        {
            Rect area = DetailRect;
            Frame(area);
            GUILayout.BeginArea(Inset(area, 12f));
            GUILayout.BeginHorizontal();
            GUILayout.Label(person != null ? "Паспорт жителя" : "Сведения о постройке", quiet);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Закрыть", button, GUILayout.Width(84f)))
                pendingAction = game.ClearSelection;
            GUILayout.EndHorizontal();
            detailScroll = GUILayout.BeginScrollView(detailScroll);
            if (game.IsDemolishing && building != null)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(building.kind);
                int price = building.DemolitionCost;
                GUILayout.Label(plan.Name, heading);
                if (building.IsBlueprint)
                {
                    GUILayout.Label("Резерв на складе освободится сразу. Груз со стройки и из пути носильщик вернёт на склад.", body);
                    if (building.kind == BuildingKind.Housing)
                        GUILayout.Label("Жители вернутся в пределах свободных мест.", quiet);
                }
                else
                    GUILayout.Label($"За снос будет списано материалов · {price}.", alert);
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && !game.State.ended && game.State.materials >= price;
                if (DemolitionButton(building.IsBlueprint ? "Отменить чертёж" : $"Подтвердить снос · {price} мат."))
                    pendingAction = () => game.ConfirmDemolition(building.id, price);
                GUI.enabled = enabled;
                if (game.State.materials < price)
                    GUILayout.Label("Недостаточно материалов для сноса.", danger);
            }
            else if (person != null)
            {
                GUILayout.Label($"{person.firstName} {person.lastName}", heading);
                GUILayout.Label($"Возраст (лет) · {person.age}", body);
                GUILayout.Label($"Место работы · {person.workplace ?? "нет"}", body);
                if (person.cargo > 0)
                    GUILayout.Label($"Груз · {ColonyLogistics.CargoName(person.cargoKind)} ({person.cargo} ед.)", body);
            }
            else if (game.InspectingLanding)
            {
                int residents = game.State.landingResidents;
                GUILayout.Label("Корабль и склад", heading);
                GUILayout.Label("Место высадки, начальное жильё и приём поставок.", body);
                GUILayout.Label($"Заселено · {residents} из {ColonySimulation.InitialResidents}", body);
                GUILayout.Label($"Расход · {residents} пищевых брикетов в сутки", body);
                GUILayout.Label($"Выпуск · {ColonySimulation.WasteName} · {residents / 5f:0.00} за такт", positive);
                GUILayout.Label($"Продовольственные носильщики · {game.State.courierWorkers}", body);
                GUILayout.Label(game.State.logistics.courierStatus, quiet);
                if (game.State.industryCourierWorkers > 0 || game.State.HasResearch(ResearchKind.LocalMaterials) ||
                    game.State.buildings.Exists(building => !building.HasConstructionSupplies))
                {
                    GUILayout.Label($"Носильщики стройки и производства · {game.State.industryCourierWorkers}", body);
                    GUILayout.Label(game.State.logistics.industryCourierStatus, quiet);
                }
                GUILayout.Label($"Довольство {game.State.satisfaction}% · темп {game.State.WorkPercent}% · свободно {game.State.freeColonists}", quiet);
            }
            else
                DrawBuilding(game, building);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawBuilding(ColonyRuntime game, ColonyBuilding building)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(building.kind);
            GUILayout.Label(plan.Name, heading);
            if (!building.IsComplete)
                DrawConstructionStatus(building, plan);
            if (ColonyDevelopment.IsIndustry(building.kind))
            {
                DrawIndustryDetails(game.State, building, plan);
                return;
            }

            string purpose;
            string input = "нет";
            string output = "нет";
            bool staffed = false;
            switch (building.kind)
            {
                case BuildingKind.Housing:
                    purpose = $"Жильё · занято {building.residents} из {ColonySimulation.HousingPlaces} мест.";
                    input = "1 пищевой брикет на жителя в сутки";
                    output = $"{ColonySimulation.WasteName} · {building.residents / 5f:0.00} за такт (0,20 на жителя)";
                    break;
                case BuildingKind.Farm:
                    purpose = "Снабжает колонию пищей. Нужен хотя бы один работник на месте.";
                    input = $"{ColonySimulation.WasteName} · 1 за такт";
                    output = $"{ColonySimulation.FoodBrickName} · {ColonySimulation.FarmYield} за такт";
                    staffed = true;
                    break;
                case BuildingKind.Outpost:
                    purpose = "Размещает гарнизон и принимает поставки со склада.";
                    input = "1 пищевой брикет на бойца в сутки из общей нормы";
                    staffed = true;
                    break;
                case BuildingKind.BrickPress:
                    purpose = "Обогащает еду со склада для повышения довольства.";
                    input = $"{ColonySimulation.FoodBrickName} · до {ColonySimulation.PressBatch} за такт";
                    output = $"{ColonySimulation.EnrichedName} · 1 за каждый обычный";
                    staffed = true;
                    break;
                case BuildingKind.Recreation:
                    purpose = $"Восстанавливает довольство жителей. Мест для отдыха · {ColonySimulation.RestPlacesPerModule}.";
                    break;
                default:
                    purpose = "Открытый участок для прохода жителей.";
                    break;
            }
            GUILayout.Label(purpose, body);
            string price = building.kind == BuildingKind.Housing ? $" и {ColonySimulation.HousingResidents} жителей" : "";
            GUILayout.Label($"Строительство · {plan.Materials} ед. материалов{price}", quiet);
            if (!building.IsComplete)
                GUILayout.Label("Нормы ниже действуют после завершения стройки.", quiet);
            else if (staffed)
                GUILayout.Label($"Назначено работников · {building.assignedWorkers}", body);
            GUILayout.Label($"Расход · {input}", body);
            GUILayout.Label($"Выпуск · {output}", positive);
        }

        private static void Frame(Rect area)
        {
            Fill(area, Panel);
            Fill(new Rect(area.x, area.y, area.width, 3f), Green);
        }

        private void DrawIndustryDetails(ColonyState state, ColonyBuilding building, BuildingPlan plan)
        {
            string metal = plan.Metal > 0 ? $" и {plan.Metal} ед. металла" : "";
            GUILayout.Label($"Строительство · {plan.Materials} ед. материалов{metal}", quiet);
            if (!building.IsComplete)
                return;

            string process;
            switch (building.kind)
            {
                case BuildingKind.Quarry:
                    process = $"Сырьё · {ColonyDevelopment.QuarryOutput(state)} ед. за такт";
                    break;
                case BuildingKind.Workshop:
                    process = $"{ColonyDevelopment.WorkshopRawCost} ед. сырья → {ColonyDevelopment.WorkshopOutput(state)} ед. материалов за такт.";
                    break;
                case BuildingKind.Foundry:
                    process = $"{ColonyDevelopment.FoundryRawCost} ед. сырья → 1 ед. металла за такт.";
                    break;
                default:
                    process = $"Мощность · {ColonyDevelopment.PowerPerGenerator} ед. за такт";
                    break;
            }
            GUILayout.Label(process, body);
            if (building.kind == BuildingKind.Quarry)
                GUILayout.Label($"Сырьё ждёт вывоза · {building.rawStock}", body);
            else if (ColonyLogistics.IsFactory(building.kind))
            {
                GUILayout.Label($"Привезено сырья · {building.rawStock}", body);
                GUILayout.Label($"Ждёт вывоза · {ColonyLogistics.CargoName(ColonyLogistics.ProductKind(building.kind))} ({building.productStock} ед.)", body);
                if (building.rawStock < (building.kind == BuildingKind.Workshop
                    ? ColonyDevelopment.WorkshopRawCost : ColonyDevelopment.FoundryRawCost))
                    GUILayout.Label("Ожидает доставку сырья.", alert);
            }
            GUILayout.Label($"Рабочие на месте · {building.industryWorkersPresent}/{building.assignedWorkers}", body);
            if (building.industryWorkersPresent == 0)
                GUILayout.Label(building.assignedWorkers == 0 ? "Не хватает свободных работников." : "Ожидает работника.", alert);
            if (state.HasResearch(ResearchKind.Automation) &&
                (building.kind == BuildingKind.Workshop || building.kind == BuildingKind.Foundry))
            {
                int bonus = building.kind == BuildingKind.Workshop
                    ? ColonyDevelopment.AutomationWorkshopBonus : ColonyDevelopment.AutomationFoundryBonus;
                GUILayout.Label($"При выделенной мощности выпуск выше на {bonus} ед. за такт.", quiet);
            }
        }

        private void DrawResearch(ColonyRuntime game, ColonyState state)
        {
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.02f, 0.04f, 0.05f, 0.66f));
            float width = Mathf.Min(700f, Screen.width - 2f * Margin);
            float height = Mathf.Min(660f, Screen.height - 2f * Margin);
            var area = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            Frame(area);
            GUILayout.BeginArea(Inset(area, 12f));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Внедрение технологий", heading);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Закрыть", button))
                pendingAction = () => researchOpen = false;
            GUILayout.EndHorizontal();
            GUILayout.Label("База знаний прибыла с кораблём. Внедрение требует местного сырья, оборудования и работы специалистов.", body);
            GUILayout.Label($"Промышленность · {ColonyDevelopment.IndustryStage(state)}", positive);
            GUILayout.Label($"Свободно на складе · материалы {state.materials}, сырьё {state.rawMaterials}, металл {state.metal}   Мощность {state.industryPower}", quiet);
            if (state.activeResearch >= 0)
                GUILayout.Label($"Текущий проект · {ColonyDevelopment.GetResearch((ResearchKind)state.activeResearch).Name}", alert);
            GUILayout.Space(6f);

            researchScroll = GUILayout.BeginScrollView(researchScroll);
            DrawResearchSection(game, state, ColonyRole.Civilian, "Промышленность · гражданский");
            DrawResearchSection(game, state, ColonyRole.Military, "Прикладные проекты · военный");
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawResearchSection(ColonyRuntime game, ColonyState state, ColonyRole role, string title)
        {
            GUILayout.Label(title, heading);
            for (int i = 0; i < ColonyDevelopment.ResearchCount; i++)
            {
                var id = (ResearchKind)i;
                ResearchPlan plan = ColonyDevelopment.GetResearch(id);
                if (plan.Role == role)
                    DrawResearchNode(game, state, id, plan);
            }
            GUILayout.Space(8f);
        }

        private void DrawResearchNode(ColonyRuntime game, ColonyState state, ResearchKind id, ResearchPlan plan)
        {
            bool unlocked = state.HasResearch(id);
            bool active = state.activeResearch == (int)id;
            string requirement = unlocked ? null : ColonyDevelopment.ResearchRequirement(state, plan);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(plan.Name, unlocked ? positive : heading);
            GUILayout.Label(plan.Effect, body);
            if (plan.Requires.HasValue)
                GUILayout.Label($"Предыдущий этап · {ColonyDevelopment.GetResearch(plan.Requires.Value).Name}", quiet);

            if (active)
            {
                string blocker = ColonyDevelopment.ResearchWorkBlocker(state, plan);
                GUILayout.Label(blocker == null
                    ? $"Внедрение · осталось {Mathf.Max(1, state.researchEndsAtTick - state.tick)} такт."
                    : $"Пауза внедрения · {blocker}", alert);
            }
            else if (unlocked)
            {
                GUILayout.Label("Внедрено", positive);
            }
            else
            {
                GUILayout.Label($"{plan.CostText} · {plan.Duration} такт.", quiet);
                if (requirement != null)
                    GUILayout.Label(requirement, alert);
                bool wasEnabled = GUI.enabled;
                GUI.enabled = wasEnabled && plan.CanStart(game.Role) && CanSend(game, state)
                    && state.activeResearch < 0 && requirement == null;
                if (GUILayout.Button("Внедрить", button))
                    Send(game, CommandKind.Research, (int)id);
                GUI.enabled = wasEnabled;
            }
            GUILayout.EndVertical();
            GUILayout.Space(5f);
        }

        private void DrawAdjustment(ColonyRuntime game, string label, CommandKind kind, bool canReduce, bool canIncrease)
        {
            bool wasEnabled = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, body);
            GUI.enabled = wasEnabled && canReduce;
            if (GUILayout.Button("−", button, GUILayout.Width(25f)))
                Send(game, kind, -1);
            GUI.enabled = wasEnabled && canIncrease;
            if (GUILayout.Button("+", button, GUILayout.Width(25f)))
                Send(game, kind, 1);
            GUI.enabled = wasEnabled;
            GUILayout.EndHorizontal();
        }

        private static bool CanSend(ColonyRuntime game, ColonyState state) =>
            !state.ended && (game.Role == ColonyRole.Solo || game.IsConnected);

        private static string SectorName(int sector) => SectorNames[Mathf.Clamp(sector, 0, SectorNames.Length - 1)];

        private void Send(ColonyRuntime game, CommandKind kind, int value = 0)
        {
            pendingAction = () => game.Send(new ColonyCommand { kind = kind, value = value });
        }

        private static Rect Inset(Rect rect, float padding) => new Rect(rect.x + padding, rect.y + padding,
            Mathf.Max(0f, rect.width - padding * 2f), Mathf.Max(0f, rect.height - padding * 2f));

        private static void Fill(Rect area, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
