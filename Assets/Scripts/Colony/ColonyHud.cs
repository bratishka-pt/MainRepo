using System;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed class ColonyHud
    {
        private const float Margin = 8f;
        private const float CounterHeight = 50f;
        private static readonly Color Panel = new Color(0.11f, 0.15f, 0.17f, 0.97f);
        private static readonly Color Surface = new Color(0.16f, 0.21f, 0.23f);
        private static readonly Color Ink = new Color(0.93f, 0.94f, 0.90f);
        private static readonly Color Muted = new Color(0.74f, 0.81f, 0.82f);
        private static readonly Color Amber = new Color(0.99f, 0.76f, 0.41f);
        private static readonly Color Red = new Color(1f, 0.56f, 0.49f);
        private static readonly Color Green = new Color(0.57f, 0.82f, 0.64f);
        private static readonly string[] SectorNames = { "Север", "Восток", "Запад", "Резерв" };
        private static readonly BuildingKind[] Buildable =
            { BuildingKind.Housing, BuildingKind.Farm, BuildingKind.Outpost, BuildingKind.Recreation, BuildingKind.MeatProcessor };

        private Vector2 leftScroll;
        private Vector2 rightScroll;
        private Vector2 researchScroll;
        private string address = "127.0.0.1";
        private string portText = "7777";
        private bool showingGame;
        private bool showingPerson;
        private bool researchOpen;
        private Action pendingAction;
        private GUIStyle heading;
        private GUIStyle body;
        private GUIStyle quiet;
        private GUIStyle alert;
        private GUIStyle danger;
        private GUIStyle number;
        private GUIStyle button;

        private static int CounterColumns => Screen.width >= 920 ? 8 : 4;
        private static Rect HeaderRect => new Rect(Margin, Margin, Screen.width - Margin * 2f,
            42f + 8 / CounterColumns * CounterHeight);
        private static Rect FooterRect => new Rect(Margin, Mathf.Max(Margin, Screen.height - 66f), Screen.width - Margin * 2f, 58f);
        private static float SidebarY => HeaderRect.yMax + Margin;
        private static float SidebarHeight => Mathf.Max(0f, FooterRect.yMin - Margin - SidebarY);
        private static Rect LeftRect => new Rect(Margin, SidebarY, Mathf.Min(270f, Screen.width * 0.30f), SidebarHeight);
        private static Rect RightRect
        {
            get
            {
                float width = Mathf.Min(310f, Screen.width * 0.32f);
                return new Rect(Screen.width - width - Margin, SidebarY, width, SidebarHeight);
            }
        }
        private static Rect PersonRect
        {
            get
            {
                float width = Mathf.Min(300f, Screen.width - 2f * Margin);
                const float height = 130f;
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
                || LeftRect.Contains(point) || RightRect.Contains(point) || (showingPerson && PersonRect.Contains(point));
        }

        public void Draw(ColonyRuntime game)
        {
            if (heading == null)
                CreateStyles();

            ColonyState state = game.State;
            showingGame = game.IsInGame && state != null;
            ColonyPerson person = game.SelectedPerson;
            showingPerson = showingGame && !researchOpen && person != null;
            pendingAction = null;
            if (!showingGame)
            {
                researchOpen = false;
                DrawSession(game);
            }
            else
            {
                bool wasEnabled = GUI.enabled;
                bool overPersonWindow = showingPerson && PersonRect.Contains(Event.current.mousePosition);
                GUI.enabled = wasEnabled && !researchOpen && !overPersonWindow;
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
                else if (showingPerson)
                    DrawPerson(game, person);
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
            number = LabelStyle(Ink, 17, FontStyle.Bold);
            button = new GUIStyle(GUI.skin.button) { wordWrap = true, fontSize = 12 };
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
            float width = Mathf.Min(360f, Screen.width - 2f * Margin);
            var menu = new Rect((Screen.width - width) * 0.5f, Mathf.Max(Margin, (Screen.height - 260f) * 0.5f), width, 260f);
            Fill(menu, Panel);
            GUILayout.BeginArea(Inset(menu, 12f));
            GUILayout.Label("Колония", heading);
            if (game.IsInGame)
            {
                GUILayout.Label("Ожидаем состояние колонии…", body);
                if (GUILayout.Button("В меню", button))
                    pendingAction = game.Leave;
            }
            else
            {
                if (GUILayout.Button("Играть одному", button))
                    pendingAction = game.StartSolo;
                GUILayout.Space(8f);
                GUILayout.Label("Локальная сеть", heading);
                GUILayout.BeginHorizontal();
                GUILayout.Label("IPv4 хоста", body, GUILayout.Width(90f));
                address = GUILayout.TextField(address, 64);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Порт", body, GUILayout.Width(90f));
                portText = GUILayout.TextField(portText, 5);
                GUILayout.EndHorizontal();

                bool validPort = int.TryParse(portText, out int port) && port > 0 && port <= 65535;
                bool wasEnabled = GUI.enabled;
                GUI.enabled = wasEnabled && validPort;
                if (GUILayout.Button("Создать сессию · гражданский", button))
                    pendingAction = () => game.StartHost(port);
                GUI.enabled = wasEnabled && validPort && !string.IsNullOrWhiteSpace(address);
                if (GUILayout.Button("Подключиться · военный", button))
                    pendingAction = () => game.Join(address.Trim(), port);
                GUI.enabled = wasEnabled;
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
            GUILayout.BeginArea(new Rect(area.x + 7f, area.y + 6f, area.width - 14f, 29f));
            GUILayout.BeginHorizontal();
            string role = game.Role == ColonyRole.Solo ? "Соло" :
                game.Role == ColonyRole.Civilian ? "Гражданский" : "Военный";
            string time = state.paused && !state.ended ? $"Пауза · {state.tick}" : $"Такт {state.tick}";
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
            if (GUILayout.Button("Исследования", button))
                pendingAction = () => researchOpen = !researchOpen;
            if (GUILayout.Button("Меню", button))
                pendingAction = game.Leave;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            DrawCounter(area, 0, ColonySimulation.FoodBrickName, $"{state.food}", multiline: true);
            DrawCounter(area, 1, "Брикеты на фермах", $"{state.farmStock}");
            DrawCounter(area, 2, "Брикеты на постах", $"{state.garrisonStock}");
            DrawCounter(area, 3, "Материалы", $"{state.materials}");
            DrawCounter(area, 4, "Жители / места", $"{state.population}/{state.housingCapacity}");
            DrawCounter(area, 5, "Чертежи", $"{state.blueprints}");
            DrawCounter(area, 6, "Мясо · сыр. / гот.", $"{state.rawAlienMeat}/{state.preparedMeat}");
            DrawSatisfaction(area, state);
        }

        private static Rect CounterRect(Rect header, int index)
        {
            int columns = CounterColumns;
            float width = (header.width - 10f) / columns;
            return new Rect(header.x + 5f + index % columns * width, header.y + 38f + index / columns * CounterHeight,
                width - 4f, CounterHeight - 4f);
        }

        private void DrawCounter(Rect header, int index, string label, string value, bool multiline = false)
        {
            Rect card = CounterRect(header, index);
            Fill(card, Surface);
            float labelHeight = multiline ? 30f : 17f;
            GUI.Label(new Rect(card.x + 6f, card.y, card.width - 12f, labelHeight), label, quiet);
            GUI.Label(new Rect(card.x + 6f, card.y + labelHeight - 4f, card.width - 12f, 22f), value, number);
        }

        private void DrawSatisfaction(Rect header, ColonyState state)
        {
            DrawCounter(header, 7, "Довольство", $"{state.satisfaction}%");
            Rect card = CounterRect(header, 7);
            var meter = new Rect(card.x + 6f, card.yMax - 5f, card.width - 12f, 3f);
            Fill(meter, Panel);
            Color color = state.WorkPercent <= 50 ? Red : state.WorkPercent < 100 ? Amber : Green;
            Fill(new Rect(meter.x, meter.y, meter.width * state.satisfaction / 100f, meter.height), color);
        }

        private void DrawLeft(ColonyRuntime game, ColonyState state)
        {
            Fill(LeftRect, Panel);
            GUILayout.BeginArea(Inset(LeftRect, 7f));
            leftScroll = GUILayout.BeginScrollView(leftScroll);
            if (game.Role != ColonyRole.Military && !state.ended)
            {
                GUILayout.Label("Строительство", heading);
                if (GUILayout.Button(game.SnapToGrid ? "Режим · по сетке" : "Режим · свободно", button))
                    pendingAction = game.ToggleGrid;
                foreach (BuildingKind kind in Buildable)
                {
                    if (kind != BuildingKind.MeatProcessor || state.HasResearch(ResearchKind.MeatProcessing))
                        DrawBuildButton(game, state, kind);
                }
                if (game.IsPlacing && GUILayout.Button("Отменить размещение", button))
                    pendingAction = game.CancelPlacement;
                GUILayout.Space(5f);
            }

            DrawProjects(state);
            GUILayout.Label("Снабжение", heading);
            GUILayout.Label($"Темп работы и роста · {state.WorkPercent}%", state.WorkPercent < 100 ? alert : quiet);
            if (state.restCapacity > 0)
            {
                GUILayout.Label($"На отдыхе {state.restingColonists}/{state.restCapacity}", body);
                GUILayout.Label($"Отдохнули за такт · {state.completedRestVisits}", quiet);
            }
            GUILayout.Label($"На фермах {state.farmWorkersPresent} из {state.farmWorkers} назначенных", body);
            GUILayout.Label($"Носильщик {state.courierWorkers} · свободно {state.freeColonists}", body);
            GUILayout.Label(state.logistics.courierStatus, quiet);
            GUILayout.Label(state.farmStatus, quiet);
            GUILayout.Label(state.cityStatus, quiet);
            GUILayout.Label($"{ColonySimulation.FoodBrickName} за такт · {state.basicFoodEaten}", quiet);
            GUILayout.Label($"Мясные пайки за такт · {state.meatEaten}", quiet);
            if (state.basicFoodEaten > 0 || state.meatEaten > 0)
                GUILayout.Label("Брикеты снижают довольство. Мясные пайки повышают.", quiet);
            if (state.HasResearch(ResearchKind.MeatProcessing))
                GUILayout.Label($"Переработчики · на месте {state.processorWorkersPresent}/{state.processorWorkers} · готово за такт {state.meatPreparedThisTick}", body);

            if (game.Role != ColonyRole.Military && CanSend(game, state))
            {
                DrawAdjustment(game, $"Городу · {state.cityRations}", CommandKind.CityRations,
                    state.cityRations > 0, state.cityRations < ColonySimulation.MaxRations);
                DrawAdjustment(game, $"Брикеты гарнизону · {state.garrisonRationLimit}", CommandKind.GarrisonRations,
                    state.garrisonRationLimit > 0, state.garrisonRationLimit < ColonySimulation.MaxRations);
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawBuildButton(ColonyRuntime game, ColonyState state, BuildingKind kind)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(kind);
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && state.materials >= plan.Materials;
            bool selected = game.IsPlacing && game.SelectedBuilding == kind;
            if (GUILayout.Button($"{(selected ? "• " : "")}{plan.Name} · {plan.Materials} мат.", button))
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
                string stage = project.workLeft > plan.AssemblyWork ? "Фундамент" : "Сборка";
                int percent = Mathf.FloorToInt(100f * (1f - project.workLeft / plan.TotalWork));
                string crew = project.builders == 0 ? "ожидает рабочих" :
                    $"на площадке {project.buildersPresent}/{project.builders}";
                GUILayout.Label($"{plan.Name} · {stage} {percent}%", body);
                Rect progress = GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
                Fill(progress, Surface);
                if (percent > 0)
                    Fill(new Rect(progress.x, progress.y, progress.width * percent / 100f, progress.height), Amber);
                GUILayout.Label(crew, quiet);
            }
            GUILayout.Space(5f);
        }

        private void DrawRight(ColonyRuntime game, ColonyState state)
        {
            Fill(RightRect, Panel);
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
                GUILayout.Label($"Запас по норме · {state.garrisonReserveTicks} полн. такт.", body);
            GUILayout.Label(state.garrisonStatus, state.garrisonShortage > 0 ? alert : quiet);

            if (game.Role != ColonyRole.Civilian && !state.ended)
                DrawDefenseOrders(game, state);

            GUILayout.EndScrollView();
            GUILayout.EndArea();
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
            GUILayout.Label("Кнопка «+» укрепляет сектор.", quiet);
            GUILayout.Space(4f);

            bool away = state.sortieEndsAt > state.tick;
            if (away)
                GUILayout.Label($"Группа вернётся через {state.sortieEndsAt - state.tick} такт.", quiet);
            GUI.enabled = GUI.enabled && !away && !state.battle.active && state.garrisonReady >= 2;
            if (GUILayout.Button("Контратаковать", button))
                Send(game, CommandKind.Counterattack);
            if (GUILayout.Button("Разведка · чертёж", button))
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
            if (!string.IsNullOrWhiteSpace(game.Status))
            {
                hint = game.Status;
                style = alert;
            }
            else if (game.IsPlacing)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(game.SelectedBuilding);
                string mode = game.SnapToGrid ? "по сетке" : "свободно";
                hint = $"«{plan.Name}» · {plan.Materials} мат. · {mode}. ЛКМ — заложить стройку, Esc — отменить.";
                style = alert;
            }

            GUI.Label(Inset(area, 7f), hint, style);
        }

        private void DrawPerson(ColonyRuntime game, ColonyPerson person)
        {
            Rect area = PersonRect;
            Fill(area, Panel);
            GUILayout.BeginArea(Inset(area, 10f));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Житель", quiet);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Закрыть", button, GUILayout.Width(68f)))
                pendingAction = game.ClearPersonSelection;
            GUILayout.EndHorizontal();
            GUILayout.Label($"{person.firstName} {person.lastName}", heading);
            GUILayout.Label($"Возраст (лет) · {person.age}", body);
            if (!string.IsNullOrEmpty(person.workplace))
                GUILayout.Label($"Место работы · {person.workplace}", body);
            GUILayout.EndArea();
        }

        private void DrawResearch(ColonyRuntime game, ColonyState state)
        {
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.02f, 0.04f, 0.05f, 0.66f));
            float width = Mathf.Min(650f, Screen.width - 2f * Margin);
            float height = Mathf.Min(420f, Screen.height - 2f * Margin);
            var area = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            Fill(area, Panel);
            GUI.BeginGroup(area);
            GUI.Label(new Rect(12f, 9f, width - 112f, 22f), "Исследования", heading);
            if (GUI.Button(new Rect(width - 84f, 9f, 72f, 24f), "Закрыть", button))
                pendingAction = () => researchOpen = false;
            GUI.Label(new Rect(12f, 35f, width - 24f, 32f),
                $"Чертежи · {state.blueprints}. Их приносит разведка.", body);

            float contentWidth = Mathf.Max(550f, width - 42f);
            researchScroll = GUI.BeginScrollView(new Rect(12f, 67f, width - 24f, Mathf.Max(0f, height - 79f)),
                researchScroll, new Rect(0f, 0f, contentWidth, 325f));
            float cardWidth = (contentWidth - 20f) / 3f;
            float center = contentWidth * 0.5f;
            var rootNode = new Rect(center - cardWidth * 0.5f, 4f, cardWidth, 145f);
            var leftNode = new Rect(0f, 176f, cardWidth, 145f);
            var middleNode = new Rect(cardWidth + 10f, 176f, cardWidth, 145f);
            var rightNode = new Rect(2f * (cardWidth + 10f), 176f, cardWidth, 145f);
            Fill(new Rect(center - 1f, 149f, 2f, 27f), Muted);
            Fill(new Rect(leftNode.center.x, 162f, rightNode.center.x - leftNode.center.x, 2f), Muted);
            Fill(new Rect(leftNode.center.x - 1f, 162f, 2f, 14f), Muted);
            Fill(new Rect(rightNode.center.x - 1f, 162f, 2f, 14f), Muted);
            DrawResearchNode(game, state, ResearchKind.FortifiedPositions, rootNode);
            DrawResearchNode(game, state, ResearchKind.FieldPacks, leftNode);
            DrawResearchNode(game, state, ResearchKind.ModularAssembly, rightNode);
            DrawResearchNode(game, state, ResearchKind.MeatProcessing, middleNode);
            GUI.EndScrollView();
            GUI.EndGroup();
        }

        private void DrawResearchNode(ColonyRuntime game, ColonyState state, ResearchKind id, Rect card)
        {
            ResearchPlan plan = ColonyDevelopment.GetResearch(id);
            bool unlocked = state.HasResearch(id);
            bool active = state.activeResearch == (int)id;
            string requirement = ColonyDevelopment.ResearchRequirement(state, plan);
            bool prerequisiteMet = requirement == null;
            Fill(card, Surface);
            Fill(new Rect(card.x, card.y, card.width, 3f), unlocked ? Green : active ? Amber : Muted);
            GUI.Label(new Rect(card.x + 7f, card.y + 6f, card.width - 14f, 35f), plan.Name, heading);
            GUI.Label(new Rect(card.x + 7f, card.y + 40f, card.width - 14f, 48f), plan.Effect, quiet);
            string status = unlocked ? "Изучено" : active ? $"Осталось {state.researchEndsAtTick - state.tick} такт." :
                requirement ?? $"{ResearchPlan.BlueprintCost} чертёж · {plan.Duration} такт.";
            GUI.Label(new Rect(card.x + 7f, card.y + 88f, card.width - 14f, 28f), status, active ? alert : quiet);
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && game.Role != ColonyRole.Civilian && CanSend(game, state) && !unlocked &&
                prerequisiteMet && state.activeResearch < 0 && state.blueprints >= ResearchPlan.BlueprintCost;
            if (GUI.Button(new Rect(card.x + 7f, card.yMax - 25f, card.width - 14f, 20f), "Изучить", button))
                Send(game, CommandKind.Research, (int)id);
            GUI.enabled = wasEnabled;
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
            !state.ended && (game.Role != ColonyRole.Military || game.IsConnected);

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
