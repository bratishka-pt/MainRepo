using System;
using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private enum EscapeMenuPage { Main, SaveSlots, LoadSlots }

        private const float Margin = 8f;
        private const float SummaryHeight = 94f;
        private const float BuildIconSize = 76f;
        private Rect alertRect;
        private GUIStyle actionText;
        private GUIStyle clockText;
        private GUIStyle alertText;
        private string lastHint;
        private float hintSince;
        private bool resourcesOpen;
        private bool defenseOpen;
        private bool creating;
        private bool civilBuildOpen;
        private bool militaryBuildOpen;
        private Vector2 detailScroll;
        private int lastPersonId;
        private int lastBuildingId;
        private bool expandedDetail;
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
            BuildingKind.Housing, BuildingKind.Farm, BuildingKind.Recreation, BuildingKind.BrickPress,
            BuildingKind.ClayPit, BuildingKind.BrickFactory,
            BuildingKind.Hospital, BuildingKind.DesignOffice, BuildingKind.Quarry, BuildingKind.Workshop, BuildingKind.Foundry, BuildingKind.WindGenerator,
            BuildingKind.Junction, BuildingKind.Pump, BuildingKind.Treatment, BuildingKind.HeatingPlant,
            BuildingKind.AirPlant, BuildingKind.Exchange, BuildingKind.Recycling, BuildingKind.Depot,
            BuildingKind.Warehouse, BuildingKind.Preserve, BuildingKind.PrecisionShop,
            BuildingKind.ElectronicsPlant, BuildingKind.AssemblyHall
        };

        private Vector2 leftScroll;
        private Vector2 rightScroll;
        private Vector2 researchScroll;
        private string address = "127.0.0.1";
        private string portText = "7777";
        private bool showingGame;
        private bool showingDetail;
        private bool researchOpen;
        private bool escapeMenuOpen;
        private bool menuLoadOpen;
        private EscapeMenuPage escapePage;
        private Vector2 slotScroll;
        private List<SaveSlotSummary> slotSummaries = new List<SaveSlotSummary>();
        private int selectedLoadSlot = -1;
        private int pendingOverwriteSlot = -1;
        private string escapeFeedback = "";
        private bool escapeFeedbackIsError;
        private Action pendingAction;
        private GUIStyle heading;
        private GUIStyle body;
        private GUIStyle quiet;
        private GUIStyle alert;
        private GUIStyle danger;
        private GUIStyle number;
        private GUIStyle button;
        private GUIStyle splitButton;

        public bool IsResearchOpen => researchOpen;
        public void CloseResearch() => researchOpen = false;

        public void OnOpenEscapeMenu(ColonyRuntime game)
        {
            escapeMenuOpen = true;
            escapePage = EscapeMenuPage.Main;
            selectedLoadSlot = -1;
            pendingOverwriteSlot = -1;
            escapeFeedback = "";
            escapeFeedbackIsError = false;
            RefreshSlots(game);
        }

        public void OnCloseEscapeMenu()
        {
            escapeMenuOpen = false;
            escapePage = EscapeMenuPage.Main;
            selectedLoadSlot = -1;
            pendingOverwriteSlot = -1;
            escapeFeedback = "";
            escapeFeedbackIsError = false;
        }

        public bool TryStepBackEscapeMenu()
        {
            if (pendingOverwriteSlot > 0)
            {
                pendingOverwriteSlot = -1;
                return true;
            }
            if (escapePage != EscapeMenuPage.Main)
            {
                escapePage = EscapeMenuPage.Main;
                selectedLoadSlot = -1;
                escapeFeedback = "";
                return true;
            }
            return false;
        }

        private void RefreshSlots(ColonyRuntime game)
        {
            int genVer = game.TerrainSystem != null ? game.TerrainSystem.GeneratorVersion :
                (game.WorldSettings != null ? game.WorldSettings.generatorVersion : 2);
            slotSummaries = ColonySaveSystem.GetSlotSummaries(game.SaveSlotCount, genVer);
        }

        private static bool NarrowHeader => Screen.width < 1080;
        private static Rect HeaderRect => new Rect(Margin, Margin, Screen.width - Margin * 2f, NarrowHeader ? 84f : 46f);
        private bool fieldMode;
        private float FooterHeight => fieldMode ? 122f : 58f;
        private Rect FooterRect => new Rect(Margin, Mathf.Max(Margin, Screen.height - FooterHeight - Margin),
            Screen.width - Margin * 2f, FooterHeight);
        private bool LeftExpanded => resourcesOpen || civilBuildOpen;
        private bool RightExpanded => defenseOpen || militaryBuildOpen;
        private static float SectorWidth(bool expanded) => Mathf.Min(expanded ? 330f : 282f, Screen.width * 0.39f);
        private float CenterGap => Screen.width - 2f * SectorWidth(LeftExpanded || RightExpanded) - 4f * Margin;
        private float AlertWidth => CenterGap >= 254f ? CenterGap : Screen.width - 2f * Margin;
        private float SidebarY => CenterGap < 254f && alertRect.height > 0f
            ? alertRect.yMax + 5f : HeaderRect.yMax + Margin;
        private float SidebarHeight => Mathf.Max(0f, FooterRect.yMin - Margin - SidebarY);
        private float SectorHeight(bool expanded) => expanded ? SidebarHeight :
            Mathf.Min(SidebarHeight, SummaryHeight + BuildIconSize + 20f);
        private Rect LeftRect => new Rect(Margin, SidebarY, SectorWidth(LeftExpanded), SectorHeight(LeftExpanded));
        private Rect RightRect => new Rect(Screen.width - SectorWidth(RightExpanded) - Margin, SidebarY,
            SectorWidth(RightExpanded), SectorHeight(RightExpanded));

        private Rect DetailRect
        {
            get
            {
                float width = Mathf.Min(374f, Screen.width - 2f * Margin);
                float height = Mathf.Min(expandedDetail ? 425f : 280f, SidebarHeight);
                float y = Mathf.Max(Margin, FooterRect.yMin - height - Margin);
                return new Rect((Screen.width - width) * 0.5f, y, width, height);
            }
        }

        public bool IsOverPanel(Vector2 pointer)
        {
            if (!showingGame)
                return false;

            var point = new Vector2(pointer.x, Screen.height - pointer.y);
            return escapeMenuOpen || researchOpen || IsRosterOpen || HeaderRect.Contains(point) || FooterRect.Contains(point)
                || alertRect.Contains(point) || LeftRect.Contains(point) || RightRect.Contains(point) || (showingDetail && DetailRect.Contains(point));
        }

        public void Draw(ColonyRuntime game)
        {
            if (heading == null)
                CreateStyles();

            ColonyState state = game.State;
            showingGame = game.IsInGame && state != null && (!game.InternetWaiting || game.IsEscapeMenuOpen);
            fieldMode = showingGame && game.OrdersMode;
            escapeMenuOpen = showingGame && game.IsEscapeMenuOpen;
            ColonyPerson person = game.SelectedPerson;
            expandedDetail = game.InspectedBuilding?.kind is BuildingKind.DesignOffice or BuildingKind.ClayPit or BuildingKind.BrickFactory;
            int personId = person?.id ?? 0;
            int buildingId = game.InspectedBuilding?.id ?? 0;
            if (lastPersonId != personId || lastBuildingId != buildingId)
            {
                detailScroll = Vector2.zero;
                lastPersonId = personId;
                lastBuildingId = buildingId;
            }
            if (IsRosterOpen && (!showingGame || !RosterAvailable(game)))
                CloseRoster();
            showingDetail = showingGame && !IsRosterOpen && !researchOpen && !escapeMenuOpen && (person != null || game.InspectingLanding || game.InspectedBuilding != null);
            pendingAction = null;
            if (!showingGame)
            {
                CloseSidePanels();
                researchOpen = escapeMenuOpen = false;
                DrawSession(game);
            }
            else
            {
                if (Event.current.type == EventType.Repaint)
                    GUI.tooltip = "";
                bool wasEnabled = GUI.enabled;
                bool overDetail = showingDetail && DetailRect.Contains(Event.current.mousePosition);
                GUI.enabled = wasEnabled && !IsRosterOpen && !researchOpen && !escapeMenuOpen && !overDetail;
                if (!IsRosterOpen && !researchOpen && !escapeMenuOpen) game.DrawFieldOverlay();
                DrawHeader(game, state);
                DrawCriticalAlerts(game, state);
                if (SidebarHeight > 30f)
                {
                    DrawSector(game, state, false);
                    DrawSector(game, state, true);
                }

                DrawFooter(game, state);
                GUI.enabled = wasEnabled;
                if (escapeMenuOpen)
                    DrawEscapeMenu(game, state);
                else if (researchOpen)
                    DrawResearch(game, state);
                else if (IsRosterOpen)
                    DrawRoster(game);
                else if (showingDetail)
                    DrawDetail(game, person, game.InspectedBuilding);
                if (!IsRosterOpen && !researchOpen && !escapeMenuOpen)
                    DrawTooltip();
                else
                    lastHint = null;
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
            actionText = LabelStyle(Ink, 12, FontStyle.Bold);
            actionText.alignment = TextAnchor.MiddleCenter;
            clockText = new GUIStyle(heading) { alignment = TextAnchor.MiddleCenter };
            alertText = LabelStyle(new Color(1f, 0.87f, 0.81f), 12, FontStyle.Bold);
            alertText.alignment = TextAnchor.MiddleCenter;
            positive = LabelStyle(Green, 13, FontStyle.Bold);
            button = new GUIStyle(GUI.skin.button)
            {
                wordWrap = true, fontSize = 13, padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(3, 3, 3, 3)
            };
            button.normal.textColor = Ink;
            button.hover.textColor = Green;
            splitButton = new GUIStyle(button)
            {
                fontSize = 12,
                padding = new RectOffset(4, 4, 6, 6),
                margin = new RectOffset(2, 2, 3, 3)
            };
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
            if (menuLoadOpen)
            {
                float loadW = Mathf.Min(560f, Screen.width - 2f * Margin);
                float loadH = Mathf.Min(520f, Screen.height - 2f * Margin);
                var loadRect = new Rect((Screen.width - loadW) * 0.5f, Mathf.Max(Margin, (Screen.height - loadH) * 0.5f), loadW, loadH);
                Frame(loadRect);
                GUILayout.BeginArea(Inset(loadRect, 14f));
                DrawEscapeSlotPage(game, isLoad: true, fromMainMenu: true);
                GUILayout.EndArea();
                return;
            }

            float width = Mathf.Min(530f, Screen.width - 2f * Margin);
            float height = Mathf.Min(game.InternetWaiting ? (game.InternetHost && game.OnlineInvite.LocalRoom ? 635f : 440f) :
                creating && networkPage == NetworkPage.Internet ? 630f : 545f,
                Screen.height - 2f * Margin);
            var menu = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
            Frame(menu);
            GUILayout.BeginArea(Inset(menu, 12f));
            sessionScroll = GUILayout.BeginScrollView(sessionScroll);
            GUILayout.Label("Колония", number);
            GUILayout.Space(10f);
            if (game.InternetWaiting) DrawOnlineLobby(game);
            else if (game.IsInGame)
            {
                GUILayout.Label("Ожидаем состояние колонии…", body);
                if (GUILayout.Button("В меню", button))
                    pendingAction = game.Leave;
            }
            else
            {
                if (GUILayout.Button("Играть одному", button))
                    pendingAction = () => { creating = false; menuLoadOpen = false; game.StartSolo(); };
                if (GUILayout.Button("Тестовый мир  ·  Полигон разрушений", button))
                    pendingAction = () => { creating = false; game.StartRange(); };
                if (GUILayout.Button("Загрузить игру", button))
                    pendingAction = () =>
                    {
                        creating = false;
                        RefreshSlots(game);
                        selectedLoadSlot = -1;
                        escapeFeedback = "";
                        escapeFeedbackIsError = false;
                        menuLoadOpen = true;
                    };
                GUILayout.Space(8f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button((networkPage == NetworkPage.Room ? "• " : "") + "Комната по коду", button))
                    pendingAction = () => SwitchNetwork(NetworkPage.Room);
                if (GUILayout.Button((networkPage == NetworkPage.Internet ? "• " : "") + "Интернет", button))
                    pendingAction = () => SwitchNetwork(NetworkPage.Internet);
                if (GUILayout.Button((networkPage == NetworkPage.Lan ? "• " : "") + "Локальная сеть", button))
                    pendingAction = () => SwitchNetwork(NetworkPage.Lan);
                GUILayout.EndHorizontal();
                if (networkPage == NetworkPage.Room) DrawRoomMenu(game);
                else if (networkPage == NetworkPage.Internet) DrawOnlineMenu(game);
                else DrawLanMenu(game);
            }

            if (!string.IsNullOrWhiteSpace(game.Status))
                GUILayout.Label(game.Status, game.InternetWaiting && !game.InternetFinished ? body : alert);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawHeader(ColonyRuntime game, ColonyState state)
        {
            Rect area = HeaderRect;
            Fill(area, Panel);
            bool narrow = NarrowHeader;
            float y = area.y + 7f;
            float menuX = area.xMax - 68;
            float tabWidth = Mathf.Min(810f, area.width - 428f);
            float pauseX = narrow ? menuX - 107 : menuX - 112 - tabWidth;
            float clockWidth = Mathf.Min(174, pauseX - area.x - 12);
            float clockX = pauseX - clockWidth - 5;
            string role = game.Role == ColonyRole.Solo ? "Соло" :
                game.Role == ColonyRole.Civilian ? "Администрация" : "Министр обороны";
            if (clockX > area.x + 82f)
                GUI.Label(new Rect(area.x + 6, y, clockX - area.x - 9, 32), role, actionText);
            int ticks = ColonySimulation.TicksPerDay;
            Rect clock = new Rect(clockX, y, clockWidth, 32);
            Fill(clock, Surface);
            if (game.OnlineInvite != null)
                Fill(new Rect(clock.x, clock.yMax - 3, clock.width, 3), game.IsConnected ? Green : Amber);
            GUI.Label(clock, new GUIContent($"День {state.tick / ticks + 1}  ·  такт {state.tick % ticks + 1}/{ticks}",
                (game.OnlineInvite != null ? game.NetworkName + (game.InternetHost ? " · хост · 2/2\n" : " · второй игрок · 2/2\n") : "") +
                "Пробел ставит игру на паузу и возобновляет её."), actionText);
            bool wasEnabled = GUI.enabled;
            float resumeLock = game.ResumeLockedSeconds;
            GUI.enabled = wasEnabled && CanSend(game, state) && resumeLock <= 0f;
            string pauseLabel = game.HostInMenu ? "Меню хоста" : resumeLock > 0f ? $"Пауза · {Mathf.CeilToInt(resumeLock)} с" :
                state.paused ? "Продолжить" : "Пауза";
            if (GUI.Button(new Rect(pauseX, y, 103f, 32f), new GUIContent(pauseLabel, "Пробел · пауза"), splitButton))
                Send(game, CommandKind.TogglePause);
            GUI.enabled = wasEnabled;
            Rect tabs = narrow ? new Rect(area.x + 5, y + 37, area.width - 8, 32) :
                new Rect(menuX - tabWidth, y, tabWidth, 32);
            CityNavigation(game, state, tabs, false);
            if (GUI.Button(new Rect(menuX, y, area.xMax - menuX - 7f, 32f),
                new GUIContent("Меню", "Выйти в главное меню. Для сохранения нажмите Esc."), splitButton))
                pendingAction = game.Leave;
        }

        // Derive warnings from current conditions so a routine event cannot overwrite a crisis.
        private void DrawCriticalAlerts(ColonyRuntime game, ColonyState state)
        {
            alertRect = default;
            string text = "";
            if (state.ended)
            {
                if (!state.won) text = "Колония потеряна";
            }
            else
            {
                if (state.battle.active)
                    text = state.border.Title + (state.border.retreat ? " · отход местных" : $" · контроль {state.border.progress:+0;-0;0} / 12");
                else if (state.raidArea.IsClosed)
                    text = $"Снабжение перекрыто · ещё {TicksLeft(state.raidArea.opensAtTick)}";
                else if (state.GarrisonOnAlert)
                    text = $"{state.border.Title} через {TicksLeft(state.nextRaidTick)}";
                int urgent = 0;
                foreach (ColonyFighter f in state.battle.fighters)
                    if (f.Casualty && !f.admitted && !f.carried) urgent++;
                if (urgent > 0) text += (text.Length == 0 ? "" : "\n") + $"Ждут эвакуации · {urgent}. Нужен госпиталь с врачом.";
                if (state.border.request > 0)
                    text += (text.Length == 0 ? "" : "\n") + RequestCaption(state) +
                        (game.Role == ColonyRole.Military ? " · ждём ответа" : " · Ресурсы и снабжение");
                else if (state.border.answerUntil > state.tick)
                    text += (text.Length == 0 ? "" : "\n") + state.border.message;
                if (state.frontier.autonomyDay > 0 && FrontierState.Day(state.tick) + 1 == state.frontier.autonomyDay)
                    text += (text.Length == 0 ? "" : "\n") + "Подписана декларация автономии. Экспедиция достигла цели.";
                if (state.frontier.emergencyUntil > state.tick)
                    text += (text.Length == 0 ? "" : "\n") + $"Чрезвычайное положение · ещё {state.frontier.emergencyUntil - state.tick} такт.";
                if (state.society.refusing > 0 || state.society.crisisUntil > state.tick)
                    text += (text.Length == 0 ? "" : "\n") + $"Общество · отказались работать {state.society.refusing} чел.";
                if (state.army.lastRiotTick > 0 && state.tick - state.army.lastRiotTick < ColonySimulation.TicksPerDay)
                    text += (text.Length == 0 ? "" : "\n") + "Погром в городе · разграблен склад корабля";
                if (state.city.repairsDue > 0)
                    text += (text.Length == 0 ? "" : "\n") + $"Отключено из-за износа · {state.city.repairsDue}";
                if (state.frontier.proposal > 0)
                    text += (text.Length == 0 ? "" : "\n") + $"Стратегия · {ColonyPaths.Names[state.frontier.proposal]} · осталось {state.frontier.expires - state.tick} такт.";
                if (state.cityShortage > 0)
                    text += (text.Length == 0 ? "" : "\n") + $"Без еды за сутки · {state.cityShortage} чел.";
                if (state.soil.clouds.Count > 0)
                    text += (text.Length == 0 ? "" : "\n") + "Серебряная пыль · опасная зона";
            }
            if (game.HostInMenu) text = "Хост открыл меню · время и приказы приостановлены" +
                (text.Length > 0 ? "\n" + text : "");
            if (text.Length == 0) return;

            string TicksLeft(int until)
            {
                int count = until - state.tick;
                return count == 1 ? "1 такт" : $"{count} такта";
            }

            var content = new GUIContent(text);
            float width = Mathf.Min(alertText.CalcSize(content).x + 38f, AlertWidth);
            float height = alertText.CalcHeight(content, width - 32f) + 12f;
            alertRect = new Rect(Mathf.Round((Screen.width - width) / 2f), HeaderRect.yMax + 5f, width, height);
            Fill(alertRect, new Color(0.27f, 0.095f, 0.08f, 0.98f));
            Fill(new Rect(alertRect.x, alertRect.y, 3f, height), Red);
            GUI.Label(new Rect(alertRect.x + 4f, alertRect.y, 22f, height), "!", clockText);
            GUI.Label(new Rect(alertRect.x + 24f, alertRect.y, width - 32f, height), content, alertText);
        }

        private void DrawTooltip()
        {
            if (Event.current.type != EventType.Repaint) return;
            string hint = GUI.tooltip;
            if (hint != lastHint)
            {
                lastHint = hint;
                hintSince = Time.unscaledTime;
            }
            if (string.IsNullOrEmpty(hint) || Time.unscaledTime - hintSince < 0.3f) return;
            var content = new GUIContent(hint);
            float width = Mathf.Min(body.CalcSize(content).x + 20f, 290f, Screen.width - Margin * 2f);
            float height = body.CalcHeight(content, width - 20f) + 16f;
            Vector2 mouse = Event.current.mousePosition;
            float x = Mathf.Clamp(mouse.x + 14f, Margin, Screen.width - width - Margin);
            float y = mouse.y + 22f;
            if (y + height > Screen.height - Margin) y = mouse.y - height - 12f;
            Rect box = new Rect(x, Mathf.Max(Margin, y), width, height);
            Fill(box, Muted);
            Fill(Inset(box, 1f), new Color(0.06f, 0.09f, 0.11f));
            GUI.Label(new Rect(box.x + 10f, box.y + 8f, width - 20f, height - 16f), content, body);
        }

        private void DrawResources(ColonyState state)
        {
            bool complete = state.tick >= ColonySimulation.TicksPerDay;
            DailyResources totals = complete ? state.lastDay : state.today;
            GUILayout.Label(complete ? "За последние полные сутки" : "С начала первых суток", quiet);
            Row("Ресурс", "Запас", "Приход / расход", true);
            Row("Жители", state.population.ToString(), $"{totals.residentsIn} / {totals.residentsOut}");
            Row("Глина на корабле", state.clay.ToString(), $"{totals.clayIn} / {totals.clayOut}");
            int processing = 0;
            foreach (ColonyBuilding kiln in state.buildings) processing += kiln.clayBatch;
            if (processing > 0) GUILayout.Label($"Глина в обжиге · {processing}", quiet);
            Row("Кирпичи", state.bricks.ToString(), $"{totals.bricksIn} / {totals.bricksOut}");
            Row("Стройматериалы", state.materials.ToString(), $"{totals.materialsIn} / {totals.materialsOut}");
            if (state.HasResearch(ResearchKind.LocalMining))
            {
                int totalRaw = state.rawOre + state.localRawStock + state.rawInTransit;
                Row("Сырьё всего", totalRaw.ToString(), $"{totals.rawOreIn} / {totals.rawOreOut}");
                GUILayout.Label($"Сырьё на складе · {state.rawOre}, в пути · {state.rawInTransit}", quiet);
                Row("Свободный металл", state.metal.ToString(), $"{totals.metalIn} / {totals.metalOut}");
                int storedWater = 0, carriedWater = 0;
                foreach (ColonyBuilding site in state.buildings)
                    if (site.kind == BuildingKind.Quarry)
                        storedWater += site.waterStock;
                foreach (ColonyPerson person in state.logistics.people)
                    if (person.cargoKind == ColonyCargo.Water)
                        carriedWater += person.cargo;
                Row("Вода в шахтах", storedWater.ToString(), $"{totals.waterIn} / {totals.waterOut}");
                GUILayout.Label($"Носильщики воды · {state.waterCouriers}   В пути · {carriedWater} ед.", quiet);
            }
            if (state.industryCourierWorkers > 0 || state.buildings.Exists(building => !building.HasConstructionSupplies))
                GUILayout.Label(state.logistics.industryCourierStatus, quiet);
            if (state.HasResearch(ResearchKind.Electrification))
                GUILayout.Label($"Энергия · занято {state.city.served[0]} из {state.industryPower} ед. за такт", quiet);
            GUILayout.Label($"Подано воды по сети · {state.city.deliveredWater} ед. за такт", quiet);
            GUILayout.Label($"Стоки {state.city.effluent} · мусор {state.city.refuse} · переработано в материалы {state.city.recycled}", quiet);
            Row("Данные разведки", state.blueprints.ToString(), $"{totals.blueprintsIn} / {totals.blueprintsOut}");
            Row(ColonySimulation.WasteName, $"{state.wasteFifths / 5f:0.##}",
                $"{totals.wasteInFifths / 5f:0.##} / {totals.wasteOutFifths / 5f:0.##}");
            Row(ColonySimulation.FoodBrickName, state.food.ToString(),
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

        private void DrawConstruction(ColonyRuntime game, ColonyState state, bool military)
        {
            if (!state.ended)
            {
                if (GUILayout.Button(game.SnapToGrid ? "Режим · по сетке" : "Режим · свободно", button))
                    pendingAction = game.ToggleGrid;
                if (military)
                {
                    DrawBuildButton(game, state, BuildingKind.Outpost);
                    DrawBuildButton(game, state, BuildingKind.Stronghold);
                }
                else
                    foreach (BuildingKind kind in Buildable)
                        if (ColonyDevelopment.BuildingUnlocked(state, ColonyDevelopment.GetBuilding(kind)))
                            DrawBuildButton(game, state, kind);
                if (game.IsPlacing && ColonySimulation.IsMilitarySite(game.SelectedBuilding) == military &&
                    GUILayout.Button("Отменить размещение", button))
                    pendingAction = game.CancelPlacement;
                if (!military)
                {
                    GUILayout.Space(8f);
                    if (DemolitionButton(game.IsDemolishing ? "Отменить снос" : "Снести постройку"))
                        pendingAction = game.ToggleDemolition;
                    GUILayout.Space(4f);
                    DrawTerraformCell(game);
                }
                GUILayout.Space(5f);
            }
            DrawProjects(state, military);
        }

        private void DrawTerraformCell(ColonyRuntime game)
        {
            GUILayout.BeginHorizontal();
            Color previous = GUI.backgroundColor;

            bool raiseActive = game.ActiveTerraform == TerraformMode.Raise;
            if (raiseActive) GUI.backgroundColor = new Color(0.45f, 0.85f, 0.65f);
            if (GUILayout.Button(raiseActive ? "• Поднять рельеф" : "Поднять рельеф", splitButton, GUILayout.MinHeight(32f)))
                pendingAction = () => game.ToggleTerraform(true);
            GUI.backgroundColor = previous;

            bool lowerActive = game.ActiveTerraform == TerraformMode.Lower;
            if (lowerActive) GUI.backgroundColor = new Color(0.95f, 0.72f, 0.35f);
            if (GUILayout.Button(lowerActive ? "• Опустить рельеф" : "Опустить рельеф", splitButton, GUILayout.MinHeight(32f)))
                pendingAction = () => game.ToggleTerraform(false);
            GUI.backgroundColor = previous;

            GUILayout.EndHorizontal();
        }

        private static string BuildCost(int bricks, int materials, int metal)
        {
            string cost = materials > 0 ? $"{materials} строймат." : bricks > 0 ? $"{bricks} кирп." : "бесплатно";
            if (materials > 0 && bricks > 0) cost = $"{bricks} кирп. · {cost}";
            return metal > 0 ? $"{cost} · {metal} металла" : cost;
        }

        private void DrawBuildButton(ColonyRuntime game, ColonyState state, BuildingKind kind)
        {
            BuildingPlan plan = ColonyDevelopment.GetBuilding(kind);
            bool wasEnabled = GUI.enabled;
            int price = ColonyDevelopment.BrickPrice(state, kind);
            GUI.enabled = wasEnabled && state.bricks >= price && state.materials >= plan.Materials && state.metal >= plan.Metal;
            bool selected = game.IsPlacing && game.SelectedBuilding == kind;
            string cost = BuildCost(price, plan.Materials, plan.Metal);
            string label = $"{(selected ? "• " : "")}{plan.Name} · {plan.Width}×{plan.Depth} · {cost}";
            string hint = state.bricks < price ? $"Не хватает кирпичей · {price - state.bricks}" :
                state.materials < plan.Materials ? $"Не хватает стройматериалов · {plan.Materials - state.materials}" :
                state.metal < plan.Metal ? $"Не хватает металла · {plan.Metal - state.metal}" :
                $"Разместить на карте · {plan.Name}. R — повернуть, ПКМ — отменить.";
            if (GUILayout.Button(new GUIContent(label, hint), button))
                pendingAction = () => game.SelectBuilding(kind);
            GUI.enabled = wasEnabled;
            if (selected)
            {
                if (kind == BuildingKind.Hospital)
                    GUILayout.Label("1 врач, 3 койки и автоматическая эвакуация раненых. На лечение нужен медкомплект.", quiet);
                else if (kind == BuildingKind.Stronghold)
                    GUILayout.Label("Защита действует в радиусе 3,5 клетки от входа после завершения строительства.", quiet);
                else if (kind == BuildingKind.Quarry)
                    GUILayout.Label("Рабочий добывает сырьё, носильщик пополняет бак из реки. Без воды даже на платформе поднимется пыль.", quiet);
                else if (kind == BuildingKind.Workshop)
                    GUILayout.Label("Один рабочий перерабатывает сырьё из шахты в стройматериалы и внедряет технологии.", quiet);
                else if (kind == BuildingKind.ClayPit)
                    GUILayout.Label("До 3 человек. Каждый добудет 80–100 глины за 10 с работы и погибнет.", alert);
                else if (kind == BuildingKind.BrickFactory)
                    GUILayout.Label("Для работы нужны 4 свободных жителя. Обжиг 1 кирпича занимает 0,5 с.", quiet);
                DrawFoundationChoice(game, state, plan);
            }
        }

        private void DrawFoundationChoice(ColonyRuntime game, ColonyState state, BuildingPlan plan)
        {
            if (!state.HasResearch(plan.SurfaceDrawing))
            {
                string name = ColonyDevelopment.GetResearch(plan.SurfaceDrawing).Name;
                GUILayout.Label($"Обычный фундамент · выемка {plan.ExcavationCm} см", quiet);
                if (GUILayout.Button($"Без выемки · чертёж «{name}»", splitButton))
                    pendingAction = () => OpenCity(game, 0, plan.SurfaceDrawing);
                return;
            }

            bool surface = game.SurfaceFoundation;
            GUILayout.Label("Фундамент · сменить клавишей F", quiet);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(surface ? "Обычный" : "• Обычный", splitButton) && surface)
                pendingAction = game.ToggleFoundation;
            if (GUILayout.Button(surface ? "• Без выемки" : "Без выемки", splitButton) && !surface)
                pendingAction = game.ToggleFoundation;
            GUILayout.EndHorizontal();
            if (surface)
                GUILayout.Label($"{plan.SurfaceName} · 0 см · +{plan.ExtraWork} чел.·с", positive);
            else
                GUILayout.Label($"Выемка {plan.ExcavationCm} см · обычный срок", quiet);
        }

        private void DrawProjects(ColonyState state, bool military)
        {
            if (!state.buildings.Exists(b => !b.IsComplete && ColonySimulation.IsMilitarySite(b.kind) == military))
                return;

            GUILayout.Label($"Строители · {state.constructionWorkers}", heading);
            foreach (ColonyBuilding project in state.buildings)
            {
                if (project.IsComplete || ColonySimulation.IsMilitarySite(project.kind) != military)
                    continue;

                BuildingPlan plan = ColonyDevelopment.GetBuilding(project.kind);
                string stage = project.IsBlueprint ? "Подготовка" : project.workLeft > plan.AssemblyWork ? "Фундамент" : "Сборка";
                int percent = Mathf.FloorToInt(100f * (1f - project.workLeft / project.TotalWork));
                GUILayout.Label($"{plan.Name} · {stage} {percent}%", body);
                if (project.surfaceFoundation)
                    GUILayout.Label($"{plan.SurfaceName} · без выемки", positive);
                Rect progress = GUILayoutUtility.GetRect(0f, 4f, GUILayout.ExpandWidth(true));
                Fill(progress, Surface);
                if (percent > 0)
                    Fill(new Rect(progress.x, progress.y, progress.width * percent / 100f, progress.height), Amber);
                DrawConstructionStatus(project, plan, state);
            }
            GUILayout.Space(5f);
        }

        private void DrawConstructionStatus(ColonyBuilding site, BuildingPlan plan, ColonyState state)
        {
            if (site.IsBlueprint)
            {
                if (site.silverRisk)
                    GUILayout.Label($"Фундамент вскроет корку · пыль на {SilverDust.Lifetime:0} с", alert);
                string metal = plan.Metal > 0 ? $" · металл {site.deliveredMetal}/{plan.Metal}" : "";
                if (site.materialCost > 0 && site.brickCost > 0)
                    GUILayout.Label($"Кирпичи · {site.deliveredBricks}/{site.brickCost}", body);
                if (site.materialCost > 0)
                    GUILayout.Label($"Доставлено · стройматериалы {site.deliveredMaterials}/{site.materialCost}{metal}", body);
                else if (site.brickCost > 0)
                    GUILayout.Label($"Доставлено · кирпичи {site.deliveredBricks}/{site.brickCost}{metal}", body);
            }
            float dust = state.soil.DustAt(site.Footprint);
            if (dust > 0f)
                GUILayout.Label($"Стройка приостановлена · пыль ещё {Mathf.CeilToInt(dust)} с", danger);
            else if (!site.HasConstructionSupplies)
                GUILayout.Label("Ожидает доставку со склада.", alert);
            else if (site.buildersPresent == 0)
                GUILayout.Label(site.builders == 0 ? "Ожидает свободных строителей." : "Строители в пути.", alert);
            else
                GUILayout.Label($"Строители на площадке · {site.buildersPresent}/{site.builders}", quiet);
        }

        private void DrawSituation(ColonyRuntime game, ColonyState state)
        {
            if (game.OrdersMode) { DrawSquadPanel(game, state); return; }
            DrawOperations(game, state);
            DrawDefenseDetails(game, state);
            DrawEnvironment(state);
        }

        private void DrawEnvironment(ColonyState state)
        {
            if (state.soil.clouds.Count > 0)
            {
                float remaining = 0f;
                foreach (SilverDust cloud in state.soil.clouds)
                    remaining = Mathf.Max(remaining, cloud.secondsLeft);
                GUILayout.Label($"Серебряная пыль · облаков {state.soil.clouds.Count} · до рассеивания {Mathf.CeilToInt(remaining)} с", danger);
                GUILayout.Label("Жители обходят опасную зону. Открытые работы в ней приостановлены.", quiet);
            }
            int drySites = 0;
            foreach (ColonyBuilding site in state.buildings)
                if (site.kind == BuildingKind.Quarry && site.IsComplete && site.assignedWorkers > 0 && site.waterStock == 0)
                    drySites++;
            if (drySites > 0)
                GUILayout.Label($"Шахт без воды · {drySites}. При добыче поднимется пыль.", alert);
            int affected = 0;
            foreach (ColonyPerson person in state.logistics.people)
                if (person.dustRecovery > 0f)
                    affected++;
            if (affected > 0)
                GUILayout.Label($"Замедлены пылью · {affected} чел.", alert);
        }

        private void DrawDefenseDetails(ColonyRuntime game, ColonyState state)
        {
            GUILayout.Label($"Успех {state.raidsSurvived - state.border.partialCount} · частично {state.border.partialCount} · прорыв {state.raidBreaches}", quiet);
            if (state.battle.active)
                GUILayout.Label($"Вне части · {state.battle.defendersAlive} · местные {state.battle.attackersAlive}", body);
            if (state.battle.active || state.raidsSurvived + state.raidBreaches > 0)
                GUILayout.Label($"Потери · гарнизон {state.battle.defenderLosses} · нападающие {state.battle.attackerLosses}", quiet);
            GUILayout.Space(5f);
            GUILayout.Label("Гарнизон", heading);
            if (game.Role != ColonyRole.Civilian && GUILayout.Button("Устройство армии", button))
                pendingAction = () => OpenCity(game, ArmyPage);

            GUILayout.Label($"На постах {state.garrisonWorkersPresent}/{state.garrisonWorkers} · готовы к бою {state.garrisonReady}", body);
            if (!state.ended && !state.battle.active && state.restCapacity > 0 && state.garrisonWorkers > 0)
            {
                if (state.GarrisonOnAlert || state.frontier.emergencyUntil > state.tick)
                    GUILayout.Label(state.garrisonReturning > 0
                        ? $"Тревога · возвращаются {state.garrisonReturning}"
                        : "Тревога · смены остаются на постах", alert);
                else
                    GUILayout.Label($"На перерыве {state.garrisonOnBreak} · возвращаются {state.garrisonReturning}", quiet);
            }
            if (state.garrisonWorkersPresent > 0 && state.garrisonRationLimit > 0)
                GUILayout.Label($"Запас по норме · {state.garrisonReserveDays} полн. сут.", body);
            GUILayout.Label(state.garrisonStatus, state.garrisonShortage > 0 ? alert : quiet);
        }

        private void DrawFooter(ColonyRuntime game, ColonyState state)
        {
            Rect area = FooterRect;
            Fill(area, Panel);
            if (game.OrdersMode) { DrawSquadStrip(game, state, area); return; }
            if (game.Linking) { LinkFooter(game, state, area); return; }
            if (game.NetworkLayer < 0 && !game.IsPlacing && !game.IsTerraforming && area.width >= 810f)
            {
                PlanetEvent weather = FrontierState.Weather(state.tick);
                area.width -= 192;
                Rect forecast = new Rect(area.xMax, area.y + 5, 186, 48);
                string season = FrontierState.Seasons[FrontierState.Season(state.tick)];
                if (GUI.Button(forecast, season + "\n" + FrontierState.Events[(int)weather], splitButton))
                    pendingAction = () => OpenCity(game, 3);
                Fill(new Rect(forecast.x, forecast.y, 4, forecast.height), weather == PlanetEvent.Calm ? Green : Amber);
            }
            if (game.NetworkLayer >= 0)
            {
                int k = game.NetworkLayer;
                float width = Mathf.Min(area.width * 0.32f, 226f);
                area.width -= width;
                Rect layer = new Rect(area.xMax, area.y + 5, width - 6, 48);
                if (GUI.Button(layer, CityGrid.Names[k] + " · " + state.city.served[k] + " / " + state.city.needs[k] +
                    "\nСкрыть слой", splitButton))
                    pendingAction = () => game.SetLayer(-1);
                Fill(new Rect(layer.x, layer.y, 4, layer.height), ColonyMapView.ServiceColor(k));
            }
            string hint = state.eventText;
            GUIStyle style = body;
            if (game.IsDemolishing)
            {
                hint = "Снос · выберите постройку левой кнопкой и подтвердите стоимость в окне. ПКМ — отмена.";
                style = danger;
            }
            else if (game.IsTerraforming)
            {
                string op = game.ActiveTerraform == TerraformMode.Raise ? "Поднять рельеф" : "Опустить рельеф";
                op += $" на {game.WorldSettings.terraformStepHeight:0.##} м";
                if (!string.IsNullOrWhiteSpace(game.ToolHoverHint))
                {
                    hint = $"{op} · {game.ToolHoverHint}";
                    style = danger;
                }
                else
                {
                    float size = game.WorldSettings.terraformBrushSize;
                    hint = $"{op} · квадрат {size:0.#}×{size:0.#} м. ЛКМ — изменить землю, ПКМ — отмена.";
                    style = alert;
                }
            }
            else if (game.IsPlacing)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(game.SelectedBuilding);
                ColonyFootprint lot = ColonyFootprint.At(plan, 0f, 0f, false, game.PlacementTurns);
                string orientation = $"{lot.Width}×{lot.Depth} · {game.PlacementTurns * 90}° · R — повернуть";
                if (state.HasResearch(plan.SurfaceDrawing) && (!game.SoilHazard || string.IsNullOrEmpty(game.SoilHint)))
                    orientation += " · F — фундамент";
                if (!string.IsNullOrWhiteSpace(game.ToolHoverHint))
                {
                    hint = $"«{plan.Name}» · {orientation} · {game.ToolHoverHint}";
                    style = danger;
                }
                else
                {
                    string mode = game.SnapToGrid ? "по сетке" : "свободно";
                    int price = ColonyDevelopment.BrickPrice(state, game.SelectedBuilding);
                    string cost = BuildCost(price, plan.Materials, plan.Metal);
                    string controls = game.SelectedBuilding == BuildingKind.Quarry
                        ? (string.IsNullOrEmpty(game.WaterHint) ? "Для мокрой добычи нужна речная вода."
                            : $"{game.WaterHint} · без воды будет пыль.") : "Жёлтый квадрат — вход. ЛКМ — строить, ПКМ — отменить.";
                    hint = $"«{plan.Name}» · {orientation} · {cost} · {mode}. {controls}";
                    style = alert;
                }
            }
            else if (!string.IsNullOrWhiteSpace(game.Status))
            {
                hint = game.Status;
                style = alert;
            }


            GUI.Label(new Rect(area.x + 8f, area.y + 3f, area.width - 16f, 34f), hint, style);
            Rect help = new Rect(area.x + 8f, area.y + 36f, area.width - 16f, 20f);
            if ((game.IsPlacing || game.IsTerraforming) && !string.IsNullOrEmpty(game.SoilHint))
                GUI.Label(help, game.SoilHint, game.SoilHazard ? alert : positive);
            else
                GUI.Label(help, "WASD  движение   ·   Shift / Ctrl  высота   ·   Пробел  пауза   ·   ПКМ  отмена / вращение   ·   Esc  отмена / сохранение", quiet);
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
                int removedLines = 0, refund = 0;
                foreach (CityLine link in game.State.city.lines)
                {
                    if (link.from != building.id && link.to != building.id) continue;
                    removedLines++;
                    if (!link.started) refund += link.cost;
                }
                if (removedLines > 0)
                    GUILayout.Label($"Вместе со зданием будут сняты участки сетей и маршрутов · {removedLines}. Возврат за них · {refund} строймат.", danger);
                if (building.IsBlueprint)
                {
                    GUILayout.Label("Резерв на складе освободится сразу. Груз со стройки и из пути носильщик вернёт на склад.", body);
                }
                else
                    GUILayout.Label($"Стоимость сноса · {price} {building.DemolitionUnit}", alert);
                bool enabled = GUI.enabled;
                bool busy = building.kind == BuildingKind.ClayPit && building.assignedWorkers > 0;
                if (busy) GUILayout.Label("Снос доступен после завершения всех смен в карьере.", alert);
                if (building.clayBatch > 0)
                    GUILayout.Label($"Останется забрать глину · {building.clayBatch}. Прогресс обжига потеряется.", alert);
                GUI.enabled = enabled && !busy && !game.State.ended && building.CanAffordDemolition(game.State);
                if (DemolitionButton(building.IsBlueprint ? "Отменить стройку" : $"Подтвердить снос · {price} {building.DemolitionUnit}"))
                    pendingAction = () => game.ConfirmDemolition(building.id, price);
                GUI.enabled = enabled;
                if (!building.CanAffordDemolition(game.State))
                    GUILayout.Label("Недостаточно ресурсов для сноса.", danger);
            }
            else if (person != null)
            {
                GUILayout.Label($"{person.firstName} {person.lastName}", heading);
                GUILayout.Label($"Возраст (лет) · {person.age}", body);
                GUILayout.Label($"{(person.bornHere ? "Аргирея" : "Земля")} · {SocietyState.Groups[Mathf.Clamp(person.civicGroup - 1, 0, 4)]}", body);
                GUILayout.Label($"Лояльность совету {person.approval}% · дом · {CityGrid.Name(game.State, person.home)}", quiet);
                if (person.partnerId > 0)
                {
                    ColonyPerson partner = game.State.logistics.people.Find(p => p.id == person.partnerId);
                    if (partner != null)
                    {
                        GUILayout.Label(person.sharesHome ? "Семья в одном модуле · лояльность +6" :
                            "Нет общего модуля · лояльность −5. Поможет закон «Семьям».", person.sharesHome ? positive : alert);
                        if (GUILayout.Button("Семья · " + partner.firstName + " " + partner.lastName, splitButton))
                            pendingAction = () => game.InspectOccupant(partner.insideBuildingId, partner.id);
                    }
                }
                else if (person.mourningUntil > game.State.tick)
                    GUILayout.Label($"Утрата близкого · лояльность −8 ещё {person.mourningUntil - game.State.tick} такт.", alert);
                else GUILayout.Label("Семьи пока нет. После трёх дней в одном модуле жители могут создать семью.", quiet);
                if (GUILayout.Button("Общество · открыть группу", splitButton))
                    pendingAction = () => { OpenCity(game, 2); ShowGroup(person.civicGroup - 1); };
                if (person.Striking) GUILayout.Label("Отказывается работать до решения совета.", danger);
                if (person.riding > 0) GUILayout.Label($"В машине маршрута №{person.riding}", positive);
                if (person.Serving) DrawServiceRecord(game, person);
                if (person.dustRecovery > 0f)
                    GUILayout.Label($"Серебряная пыль · скорость ходьбы 50% ещё {Mathf.CeilToInt(person.dustRecovery)} с", danger);
                GUILayout.Label($"Образование · {person.EducationName}", body);
                if (!person.QualifiedDesigner)
                    GUILayout.Label($"Практика в бюро · {person.drawingPractice:0}/{ColonyPerson.TrainingTime} с. Через 90 с скорость 70%, через 180 с — 90%.", quiet);
                GUILayout.Label($"Подготовка чертежей · {person.DrawingSpeedPercent}%",
                    person.DrawingSpeedPercent == 100 ? positive : body);
                string wp = string.IsNullOrEmpty(person.workplace) ? "нет" : person.workplace;
                GUILayout.Label($"Место работы · {wp}", body);
                if (person.insideBuildingId > 0)
                {
                    ColonyBuilding location = game.State.buildings.Find(b => b.id == person.insideBuildingId);
                    if (location != null)
                        GUILayout.Label($"Внутри · {ColonyDevelopment.GetBuilding(location.kind).Name}", positive);
                }
                if (person.cargo > 0)
                    GUILayout.Label($"Груз · {ColonyLogistics.CargoName(person.cargoKind)} ({person.cargo} ед.)", body);
                DrawPersonAssignment(game, person);

            }
            else if (game.InspectingLanding)
            {
                int residents = game.State.landingResidents;
                GUILayout.Label("Корабль и склад", heading);
                if (GUILayout.Button("Снабжение", button)) pendingAction = () => OpenCity(game, 4);
                GUILayout.Label("Место высадки, начальное жильё и приём поставок.", body);
                SiteServices(game, game.State.city.ship);
                GUILayout.Label($"Заселено · {residents} из {ColonySimulation.InitialResidents}", body);
                GUILayout.Label($"Расход · {residents} пищевых брикетов в сутки", body);
                GUILayout.Label($"Выпуск · {ColonySimulation.WasteName} · {residents / 5f:0.00} за такт", positive);
                GUILayout.Label($"Продовольственные носильщики · {game.State.courierWorkers}", body);
                GUILayout.Label(game.State.logistics.courierStatus, quiet);
                if (game.State.industryCourierWorkers > 0 || game.State.HasResearch(ResearchKind.LocalMining) ||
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
            if (building.IsComplete && building.kind != BuildingKind.Road)
            {
                SiteServices(game, building);
                DrawFrontierBuilding(game, game.State, building);
            }
            if (building.kind == BuildingKind.Hospital && building.IsComplete)
                DrawClinic(game, building);
            if (building.kind == BuildingKind.Stronghold && building.IsComplete)
                GUILayout.Label("Снижает потери здоровья у защитников в радиусе 3,5 клетки от входа.", body);
            if (building.kind == BuildingKind.Outpost && building.IsComplete && game.Role != ColonyRole.Civilian)
            {
                if (GUILayout.Button("Устройство армии", button, GUILayout.Height(36f)))
                    pendingAction = () => OpenCity(game, ArmyPage);
                if (GUILayout.Button("Мобилизация резерва", button, GUILayout.Height(36f), GUILayout.ExpandWidth(true)))
                    pendingAction = () => OpenRoster(game, CommandKind.Mobilize, building.id);
                if (GUILayout.Button("Военнослужащие", button, GUILayout.Height(36f), GUILayout.ExpandWidth(true)))
                    pendingAction = () => OpenRoster(game, CommandKind.Discharge, building.id);
            }
            ColonyFootprint lot = building.Footprint;
            GUILayout.Label($"Размер в клетках · {lot.Width}×{lot.Depth}   Поворот · {lot.Turns * 90}°", quiet);
            if (building.surfaceFoundation)
                GUILayout.Label($"{plan.SurfaceName} · без выемки грунта (0 см)", positive);
            else
                GUILayout.Label($"Обычный фундамент · выемка {building.ExcavationCm} см", quiet);
            if (building.IsComplete && ColonySoilState.Outdoors(building))
            {
                float dust = game.State.soil.DustAt(lot);
                if (dust > 0f)
                    GUILayout.Label($"Работа приостановлена · пыль ещё {Mathf.CeilToInt(dust)} с", danger);
            }
            if (game.State.soil.DustAt(lot.EntranceX, lot.EntranceZ))
                GUILayout.Label("Серебряная пыль перекрыла вход.", alert);
            else if (game.State.raidArea.IsClosed && game.State.raidArea.Contains(lot.EntranceX, lot.EntranceZ))
                GUILayout.Label("Вход временно перекрыт налётом.", alert);
            else if (!ColonyDevelopment.HasClearEntrance(game.State, lot, game.TerrainSystem))
                GUILayout.Label("Вход перекрыт. Освободите подход к порогу.", alert);
            GUILayout.Label($"Строительство · {BuildCost(building.brickCost, building.materialCost, plan.Metal)}", quiet);
            if (building.kind is BuildingKind.ClayPit or BuildingKind.BrickFactory)
            {
                if (!building.IsComplete)
                    DrawConstructionStatus(building, plan, game.State);
                else
                    DrawClaySite(game, building);
                DrawOccupants(game, building);
                return;
            }
            DrawOccupants(game, building);
            if (!building.IsComplete)
                DrawConstructionStatus(building, plan, game.State);
            if (building.kind == BuildingKind.DesignOffice)
            {
                DrawOffice(game, building);
                return;
            }
            if (CityGrid.Plant(building.kind) || building.kind == BuildingKind.Junction ||
                building.kind == BuildingKind.Preserve || building.kind == BuildingKind.Warehouse || CargoStock.Factory(building.kind)) return;
            if (ColonyDevelopment.IsIndustry(building.kind))
            {
                if (building.kind == BuildingKind.Quarry)
                    GUILayout.Label(game.TerrainSystem.RiverDistance(lot), quiet);
                DrawIndustryDetails(game.State, building);
                return;
            }

            string purpose;
            string input = "нет";
            string output = "нет";
            bool staffed = false;
            switch (building.kind)
            {
                case BuildingKind.Hospital:
                    purpose = "Эвакуация раненых и восстановление здоровья.";
                    input = "1 медкомплект на курс";
                    output = "выздоровление";
                    staffed = true;
                    break;
                case BuildingKind.Stronghold:
                    purpose = "Защита находящихся рядом бойцов.";
                    break;
                case BuildingKind.Housing:
                    purpose = $"Жильё · занято {building.residents} из {ColonySimulation.HousingPlaces} мест.";
                    input = "1 пищевой брикет на жителя в сутки";
                    output = $"{ColonySimulation.WasteName} · {building.residents / 5f:0.00} за такт (0,20 на жителя)";
                    break;
                case BuildingKind.Farm:
                    purpose = "Снабжает колонию пищей. Нужен хотя бы один работник на месте.";
                    input = $"Органика · 5 долей по 0,2 за такт. На месте {building.bins[(int)ColonyCargo.Organics]}/40 долей.";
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
            if (!building.IsComplete)
                GUILayout.Label("Нормы ниже действуют после завершения стройки.", quiet);
            else if (staffed)
                GUILayout.Label($"Назначено работников · {building.assignedWorkers}", body);
            GUILayout.Label($"Расход · {input}", body);
            GUILayout.Label($"Выпуск · {output}", positive);
        }

        private void DrawOccupants(ColonyRuntime game, ColonyBuilding building)
        {
            bool first = true;
            foreach (ColonyPerson resident in game.State.logistics.people)
            {
                if (resident.insideBuildingId != building.id)
                    continue;
                if (first)
                {
                    GUILayout.Label("Сейчас внутри · нажмите, чтобы открыть паспорт", quiet);
                    first = false;
                }
                if (GUILayout.Button($"{resident.firstName} {resident.lastName}", splitButton))
                    pendingAction = () => game.InspectOccupant(building.id, resident.id);
            }
        }

        private void AssignButton(ColonyRuntime game, int officeId, int personId, string caption)
        {
            if (GUILayout.Button(caption, button))
                pendingAction = () =>
                {
                    game.Send(new ColonyCommand { kind = CommandKind.AssignDesigner, buildingId = officeId, value = personId });
                    detailScroll = Vector2.zero;
                };
        }

        private void WorkBar(float fraction)
        {
            Rect bar = GUILayoutUtility.GetRect(0f, 6f, GUILayout.ExpandWidth(true));
            Fill(bar, Surface);
            Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(fraction), bar.height), Amber);
        }

        private void DrawMiner(ColonyPerson person)
        {
            string status = person.insideBuildingId == person.pitId
                ? $"{person.miningSeconds:0.0} / {ColonySimulation.MiningDuration:0} с" : "в пути";
            GUILayout.Label($"{person.lastName} {person.firstName} · {person.clayYield} глины · {status}", body);
            WorkBar(person.miningSeconds / ColonySimulation.MiningDuration);
        }

        private void DrawClaySite(ColonyRuntime game, ColonyBuilding site)
        {
            if (site.kind == BuildingKind.ClayPit)
            {
                GUILayout.Label($"Карьер №{site.id} · занято {site.assignedWorkers}/{ColonySimulation.PitCapacity}", body);
                GUILayout.Label("За 10 с каждый добудет 80–100 глины и погибнет. Отозвать нельзя.", danger);
                if (game.Role != ColonyRole.Military && site.assignedWorkers < ColonySimulation.PitCapacity &&
                    CanSend(game, game.State) && GUILayout.Button("Выбрать жителей", button))
                    pendingAction = () => OpenRoster(game, CommandKind.SendToPit, site.id);
                foreach (ColonyPerson person in game.State.logistics.people)
                    if (person.pitId == site.id) DrawMiner(person);
                return;
            }
            GUILayout.Label($"На месте · {site.industryWorkersPresent}/{ColonySimulation.FactoryCrew}    Доставлено глины · {site.bins[(int)ColonyCargo.Clay]}", body);
            if (site.assignedWorkers == 0)
                GUILayout.Label("Для запуска нужны 4 свободных жителя. Назначаются автоматически.", alert);
            else if (site.industryWorkersPresent < ColonySimulation.FactoryCrew)
                GUILayout.Label("Ожидание рабочих. Переработка приостановлена.", alert);
            if (site.clayBatch == 0)
                GUILayout.Label("Партии нет · из 1 глины получается 1 кирпич за 0,5 с.", quiet);
            else
            {
                float duration = site.clayBatch * ColonySimulation.SecondsPerBrick;
                GUILayout.Label($"{site.clayBatch} глины → {site.clayBatch} кирп. · осталось {duration - site.kilnSeconds:0.0} с", body);
                WorkBar(site.kilnSeconds / duration);
            }
        }

        private void DrawPersonAssignment(ColonyRuntime game, ColonyPerson person)
        {
            if (person.pitId > 0)
            {
                DrawMiner(person);
                return;
            }
            if (person.Serving || game.Role == ColonyRole.Military || !CanSend(game, game.State))
                return;
            ColonyBuilding free = null;
            foreach (ColonyBuilding office in game.State.buildings)
            {
                if (office.kind != BuildingKind.DesignOffice || !office.IsComplete)
                    continue;
                if (office.designerId == person.id)
                {
                    AssignButton(game, office.id, 0, "Освободить от работы в бюро");
                    return;
                }
                if (office.designerId == 0 && free == null)
                    free = office;
            }
            if (free != null && !person.detached && person.cargo == 0)
                AssignButton(game, free.id, person.id, "Назначить в проектное бюро");
        }

        private void DrawOffice(ColonyRuntime game, ColonyBuilding office)
        {
            ColonyState state = game.State;
            GUILayout.Label("Одно рабочее место. Инженер и архитектор работают на 100%. Остальные с практикой ускоряются с 50% до 90%.", body);
            if (!office.IsComplete)
                return;

            ColonyPerson designer = state.logistics.people.Find(p => p.id == office.designerId);
            bool canAssign = game.Role != ColonyRole.Military && CanSend(game, state);
            if (designer != null)
            {
                GUILayout.Label($"{designer.firstName} {designer.lastName} · {designer.EducationName} · {designer.DrawingSpeedPercent}%", positive);
                GUILayout.Label(office.designerPresent ? "На месте" : "Ещё не прибыл в бюро", body);
                if (canAssign)
                    AssignButton(game, office.id, 0, "Снять с должности");
            }
            else
                GUILayout.Label("Проектировщик не назначен", alert);
            if (state.DrawingInProgress)
                DrawDrawingStatus(state);
            else
                GUILayout.Label(ColonyDevelopment.AllDrawingsReady(state)
                    ? "Все базовые чертежи готовы. Сотрудника можно освободить."
                    : "Сейчас нет заказа на чертёж.", quiet);
            if (GUILayout.Button("Исследования", button))
                pendingAction = () => OpenCity(game, 0);
            if (state.HasResearch(ResearchKind.ReinforcedPlatforms))
                GUILayout.Label("Оба чертежа фундаментов готовы. При размещении нажмите F для смены основания.", positive);
            else if (designer != null && state.activeResearch < 0 && canAssign)
            {
                ResearchKind next = state.HasResearch(ResearchKind.SupportSlabs)
                    ? ResearchKind.ReinforcedPlatforms : ResearchKind.SupportSlabs;
                GUILayout.Label("Строительство без выемки", heading);
                DrawResearchNode(game, state, next, ColonyDevelopment.GetResearch(next));
            }
            if (!canAssign)
                return;

            GUILayout.Label(designer == null ? "Назначить проектировщика" : "Сменить проектировщика", heading);
            GUILayout.Label("Сотрудник оставит прежнюю работу и останется в бюро между заказами.", quiet);
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if ((p.DrawingSpeedPercent == 100) != (pass == 0) || p.Serving || p.pitId != 0 || p.job == ColonyJob.Designer)
                        continue;
                    string work = p.detached ? "На задании" : p.cargo > 0 ? "Переносит груз" : p.workplace ?? "Свободен";
                    bool enabled = GUI.enabled;
                    GUI.enabled = enabled && !p.detached && p.cargo == 0;
                    AssignButton(game, office.id, p.id, $"{p.firstName} {p.lastName} · {p.DrawingSpeedPercent}%\n{p.EducationName} · {work}");
                    GUI.enabled = enabled;
                }
            }
        }

        private static void Frame(Rect area)
        {
            Fill(area, Panel);
            Fill(new Rect(area.x, area.y, area.width, 3f), Green);
        }


        private void DrawIndustryDetails(ColonyState state, ColonyBuilding building)
        {
            if (!building.IsComplete)
                return;

            string process;
            switch (building.kind)
            {
                case BuildingKind.Quarry:
                    process = $"Сырьё · {ColonyDevelopment.QuarryOutput(state)} ед. за такт";
                    break;
                case BuildingKind.Workshop:
                    process = $"{ColonyDevelopment.FactoryRawCost} ед. сырья → {ColonyDevelopment.WorkshopOutput(state)} ед. стройматериалов за такт.";
                    break;
                case BuildingKind.Foundry:
                    process = $"{ColonyDevelopment.FactoryRawCost} ед. сырья → 1 ед. металла за такт.";
                    break;
                default:
                    process = $"Мощность · {ColonyDevelopment.PowerPerGenerator} ед. за такт";
                    break;
            }
            GUILayout.Label(process, body);
            if (building.kind == BuildingKind.Quarry)
            {
                if (!state.HasResearch(ResearchKind.Metallurgy) && state.activeResearch != (int)ResearchKind.Metallurgy)
                    GUILayout.Label($"Первые {ColonyDevelopment.GetResearch(ResearchKind.Metallurgy).RawOre} ед. сырья носильщик отнесёт на склад для чертежа «Литейное дело».", quiet);
                GUILayout.Label($"Сырьё ждёт вывоза · {building.rawStock}", body);
                Settlement vein = state.border.VeinAt(building.Footprint);
                if (vein != null)
                    GUILayout.Label($"Жила · {vein.oreLeft} ед. · {vein.VeinStatus}" +
                        (vein.ActiveVein ? "\nДо +2 сырья за рабочий такт, пока есть место." : ""), vein.ActiveVein ? positive : quiet);
                bool wet = building.waterStock > 0;
                GUILayout.Label($"Речная вода · {building.waterStock}/{ColonyDevelopment.WaterCapacity}", wet ? positive : danger);
                Rect tank = GUILayoutUtility.GetRect(0f, 6f, GUILayout.ExpandWidth(true));
                Fill(tank, Surface);
                Fill(new Rect(tank.x, tank.y, tank.width * building.waterStock / ColonyDevelopment.WaterCapacity, tank.height),
                    new Color(0.26f, 0.81f, 0.9f));
                GUILayout.Label(wet ? "Мокрая добыча · 1 ед. воды за рабочий такт."
                    : "Сухая добыча · при следующей выработке без воды поднимется серебряная пыль.", wet ? body : alert);
                if (building.waterCourierAssigned)
                {
                    GUILayout.Label(building.waterStatus ?? "Носильщик воды назначен.", body);
                    GUILayout.Label($"При запасе {ColonyDevelopment.WaterReorder} ед. или меньше носильщик идёт к реке.", quiet);
                }
                else if (building.assignedWorkers > 0)
                    GUILayout.Label("Для доставки воды нужен ещё один свободный житель.", alert);
            }
            else if (ColonyDevelopment.IsFactory(building.kind))
            {
                GUILayout.Label($"Привезено сырья · {building.rawStock}", body);
                GUILayout.Label($"Ждёт вывоза · {ColonyLogistics.CargoName(ColonyLogistics.ProductKind(building.kind))} ({building.productStock} ед.)", body);
                if (building.rawStock < ColonyDevelopment.FactoryRawCost)
                    GUILayout.Label("Ожидает доставку сырья.", alert);
            }
            if (ColonySoilState.Outdoors(building) && state.soil.DustAt(building.Footprint) > 0f)
                return;
            GUILayout.Label($"Рабочие на месте · {building.industryWorkersPresent}/{building.assignedWorkers}", body);
            if (building.industryWorkersPresent == 0)
                GUILayout.Label(building.assignedWorkers == 0 ? "Не хватает свободных работников." : "Ожидает работника.", alert);
            if (state.HasResearch(ResearchKind.Automation) && ColonyDevelopment.IsFactory(building.kind))
            {
                int bonus = building.kind == BuildingKind.Workshop
                    ? ColonyDevelopment.AutomationWorkshopBonus : ColonyDevelopment.AutomationFoundryBonus;
                GUILayout.Label(building.Served(ServiceKind.Power) ? $"Автоматика · +{bonus} ед. за такт."
                    : "Ручной режим. Проверьте электросеть.", building.Served(ServiceKind.Power) ? positive : alert);
            }
        }

        private void DrawEscapeMenu(ColonyRuntime game, ColonyState state)
        {
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.02f, 0.04f, 0.05f, 0.72f));

            float width = escapePage == EscapeMenuPage.Main
                ? Mathf.Min(410f, Screen.width - 2f * Margin)
                : Mathf.Min(560f, Screen.width - 2f * Margin);
            float height = escapePage == EscapeMenuPage.Main
                ? Mathf.Min(game.PublicRoom.Running ? 505f : 390f, Screen.height - 2f * Margin)
                : Mathf.Min(520f, Screen.height - 2f * Margin);
            var area = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
            Frame(area);

            GUILayout.BeginArea(Inset(area, 14f));
            if (escapePage == EscapeMenuPage.Main)
                DrawEscapeMainPage(game, state);
            else
                DrawEscapeSlotPage(game, escapePage == EscapeMenuPage.LoadSlots, fromMainMenu: false);
            GUILayout.EndArea();
        }

        private void DrawEscapeMainPage(ColonyRuntime game, ColonyState state)
        {
            GUILayout.Label(!game.CanSaveOrLoad ? (game.HostInMenu || state.paused ? "Пауза" : "Меню · игра продолжается") : game.OnlineInvite == null ? "Пауза" :
                game.InternetWaiting ? "Ожидание игрока" : game.NetworkName + (game.InternetHost ? " · хост · 2/2" : " · игрок · 2/2"), number);
            int ticks = ColonySimulation.TicksPerDay;
            string seedInfo = game.TerrainSystem != null ? $" · зерно {game.TerrainSystem.Seed}" : "";
            GUILayout.Label($"День {state.tick / ticks + 1} · такт {state.tick % ticks + 1}/{ticks}{seedInfo}", centered);
            GUILayout.Space(10f);

            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && game.CanSaveOrLoad;
            if (GUILayout.Button("Сохранить игру", button, GUILayout.MinHeight(36f)))
                pendingAction = () =>
                {
                    RefreshSlots(game);
                    pendingOverwriteSlot = -1;
                    escapeFeedback = "";
                    escapeFeedbackIsError = false;
                    escapePage = EscapeMenuPage.SaveSlots;
                };
            if (GUILayout.Button("Загрузить игру", button, GUILayout.MinHeight(36f)))
                pendingAction = () =>
                {
                    RefreshSlots(game);
                    selectedLoadSlot = -1;
                    escapeFeedback = "";
                    escapeFeedbackIsError = false;
                    escapePage = EscapeMenuPage.LoadSlots;
                };
            GUI.enabled = wasEnabled;

            if (game.InternetHost && game.PublicRoom.Running) DrawPortalControls(game, true);

            if (game.WorldSettings != null)
            {
                GUILayout.Space(6f);
                string qLabel = game.WorldSettings.qualityPreset == TerrainQualityPreset.High
                    ? "Качество поверхности · Высокое"
                    : "Качество поверхности · Обычное";
                if (GUILayout.Button(qLabel, button, GUILayout.MinHeight(32f)))
                    pendingAction = game.ToggleQualityPreset;

                bool pomAvailable = game.WorldSettings.qualityPreset == TerrainQualityPreset.High;
                GUI.enabled = wasEnabled && pomAvailable;
                string pomLabel = !pomAvailable
                    ? "Параллакс (POM) · Выкл (обычное качество)"
                    : (game.WorldSettings.enableParallaxOcclusion ? "Параллакс (POM) · Вкл" : "Параллакс (POM) · Выкл");
                if (GUILayout.Button(pomLabel, button, GUILayout.MinHeight(32f)))
                    pendingAction = game.ToggleParallax;
                GUI.enabled = wasEnabled;
            }

            GUILayout.Space(8f);
            if (GUILayout.Button("Продолжить", button, GUILayout.MinHeight(36f)))
                pendingAction = () => game.CloseEscapeMenu();

            if (!game.CanSaveOrLoad)
            {
                GUILayout.Space(4f);
                GUILayout.Label("Сохранение и загрузка доступны в одиночной игре и у хоста.", quiet);
            }
            if (!string.IsNullOrEmpty(escapeFeedback))
            {
                GUILayout.Space(4f);
                GUILayout.Label(escapeFeedback, escapeFeedbackIsError ? danger : positive);
            }
        }

        private void DrawEscapeSlotPage(ColonyRuntime game, bool isLoad, bool fromMainMenu)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(isLoad ? "Загрузить игру" : "Сохранить игру", heading);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Назад", button, GUILayout.Width(86f)))
                pendingAction = () =>
                {
                    selectedLoadSlot = -1;
                    pendingOverwriteSlot = -1;
                    escapeFeedback = "";
                    if (fromMainMenu)
                        menuLoadOpen = false;
                    else
                        escapePage = EscapeMenuPage.Main;
                };
            GUILayout.EndHorizontal();

            GUILayout.Label(isLoad
                ? "Выберите занятую ячейку в списке, затем нажмите кнопку «Загрузить»."
                : "Нажмите на свободную ячейку для записи или на занятую для перезаписи.", quiet);

            if (!string.IsNullOrEmpty(escapeFeedback))
            {
                GUILayout.Space(4f);
                GUILayout.Label(escapeFeedback, escapeFeedbackIsError ? danger : positive);
            }

            // Inline overwrite confirmation for Save (NO nested BeginArea!).
            if (!isLoad && pendingOverwriteSlot > 0)
            {
                GUILayout.Space(4f);
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label($"Ячейка {pendingOverwriteSlot} уже занята. Перезаписать сохранение?", alert);
                GUILayout.BeginHorizontal();
                int slotToOverwrite = pendingOverwriteSlot;
                if (GUILayout.Button($"Сохранить в ячейку {slotToOverwrite}", button, GUILayout.MinHeight(32f)))
                {
                    pendingAction = () =>
                    {
                        pendingOverwriteSlot = -1;
                        bool ok = game.SaveToSlot(slotToOverwrite, out string msg);
                        escapeFeedback = msg;
                        escapeFeedbackIsError = !ok;
                        RefreshSlots(game);
                    };
                }
                if (GUILayout.Button("Отмена", button, GUILayout.MinHeight(32f)))
                    pendingAction = () => pendingOverwriteSlot = -1;
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }

            GUILayout.Space(6f);
            slotScroll = GUILayout.BeginScrollView(slotScroll, GUILayout.ExpandHeight(true));
            bool wasEnabled = GUI.enabled;
            Color prevBg = GUI.backgroundColor;

            for (int i = 0; i < slotSummaries.Count; i++)
            {
                SaveSlotSummary slot = slotSummaries[i];
                bool isSelected = isLoad ? (selectedLoadSlot == slot.SlotNumber) : (pendingOverwriteSlot == slot.SlotNumber);

                string prefix = isSelected ? "▶ " : "";
                string label;
                if (!slot.HasFile)
                    label = $"{prefix}Ячейка {slot.SlotNumber}  ·  Свободная ячейка";
                else if (slot.IsValid)
                    label = $"{prefix}Ячейка {slot.SlotNumber}  ·  {slot.TimestampText}  ·  {slot.GameTimeText}\n{slot.DetailsText}";
                else
                    label = $"{prefix}Ячейка {slot.SlotNumber}  ·  {slot.ErrorText}";

                if (isSelected)
                    GUI.backgroundColor = new Color(0.42f, 0.86f, 0.62f);

                if (GUILayout.Button(label, button, GUILayout.MinHeight(44f)))
                {
                    SaveSlotSummary captured = slot;
                    pendingAction = () =>
                    {
                        if (isLoad)
                        {
                            // Clicking a slot in Load ONLY selects & highlights it (never loads immediately!).
                            selectedLoadSlot = captured.SlotNumber;
                            escapeFeedback = !captured.HasFile
                                ? $"Ячейка {captured.SlotNumber} пуста. Выберите занятую ячейку."
                                : (!captured.IsValid ? captured.ErrorText : "");
                            escapeFeedbackIsError = !captured.HasFile || !captured.IsValid;
                        }
                        else
                        {
                            if (captured.HasFile)
                            {
                                pendingOverwriteSlot = captured.SlotNumber;
                                escapeFeedback = "";
                                escapeFeedbackIsError = false;
                            }
                            else
                            {
                                pendingOverwriteSlot = -1;
                                bool ok = game.SaveToSlot(captured.SlotNumber, out string msg);
                                escapeFeedback = msg;
                                escapeFeedbackIsError = !ok;
                                RefreshSlots(game);
                            }
                        }
                    };
                }

                GUI.backgroundColor = prevBg;
            }
            GUI.enabled = wasEnabled;
            GUILayout.EndScrollView();

            // Dedicated "Загрузить" button at the bottom of the Load window!
            // Inactive until a non-empty slot is selected.
            if (isLoad)
            {
                GUILayout.Space(6f);
                SaveSlotSummary chosen = default;
                bool hasChosen = false;
                for (int i = 0; i < slotSummaries.Count; i++)
                {
                    if (slotSummaries[i].SlotNumber == selectedLoadSlot)
                    {
                        chosen = slotSummaries[i];
                        hasChosen = true;
                        break;
                    }
                }

                bool canPressLoad = hasChosen && chosen.HasFile;
                GUI.enabled = wasEnabled && canPressLoad;
                if (canPressLoad)
                    GUI.backgroundColor = new Color(0.45f, 0.88f, 0.64f);

                string loadBtnText = canPressLoad
                    ? $"Загрузить (ячейка {selectedLoadSlot})"
                    : "Загрузить";

                if (GUILayout.Button(loadBtnText, button, GUILayout.MinHeight(40f)))
                {
                    int slotToLoad = selectedLoadSlot;
                    pendingAction = () =>
                    {
                        bool ok = game.LoadFromSlot(slotToLoad, out string msg);
                        escapeFeedback = msg;
                        escapeFeedbackIsError = !ok;
                        if (ok)
                        {
                            menuLoadOpen = false;
                        }
                        else
                        {
                            RefreshSlots(game);
                        }
                    };
                }

                GUI.backgroundColor = prevBg;
                GUI.enabled = wasEnabled;

            }
        }

        private void DrawDrawingStatus(ColonyState state)
        {
            ResearchPlan plan = ColonyDevelopment.GetResearch((ResearchKind)state.activeResearch);
            float progress = Mathf.Clamp01(state.drawingProgress / plan.WorkSeconds);
            GUILayout.Label($"Чертёж «{plan.Name}» · {Mathf.FloorToInt(progress * 100f)}%", positive);
            Rect bar = GUILayoutUtility.GetRect(0f, 5f, GUILayout.ExpandWidth(true));
            Fill(bar, Surface);
            Fill(new Rect(bar.x, bar.y, bar.width * progress, bar.height), Green);
            string blocker = ColonyDevelopment.ResearchWorkBlocker(state, plan);
            if (blocker != null)
                GUILayout.Label(blocker, alert);
            else
            {
                float remaining = (plan.WorkSeconds - state.drawingProgress) * 100f / state.drawingRatePercent;
                GUILayout.Label($"Общий темп · {state.drawingRatePercent}%   Осталось · {Mathf.CeilToInt(remaining)} с", body);
            }
        }

        private void DrawResearchNode(ColonyRuntime game, ColonyState state, ResearchKind id, ResearchPlan plan)
        {
            bool unlocked = state.HasResearch(id);
            bool active = state.activeResearch == (int)id;
            string requirement = unlocked || active ? null : ColonyDevelopment.ResearchRequirement(state, plan);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(plan.Name, unlocked ? positive : heading);
            GUILayout.Label(plan.Effect, body);
            GUILayout.Label(plan.Role == ColonyRole.Civilian ? "Гражданский проект" : "Проект гарнизона", quiet);
            if (plan.Requires.HasValue)
                GUILayout.Label($"Предыдущий этап · {ColonyDevelopment.GetResearch(plan.Requires.Value).Name}", quiet);

            if (active && state.DrawingInProgress)
                GUILayout.Label("Чертёж заказан", alert);
            else if (active)
            {
                string blocker = ColonyDevelopment.ResearchWorkBlocker(state, plan);
                GUILayout.Label(blocker == null
                    ? $"Внедрение · осталось {Mathf.Max(1, state.researchEndsAtTick - state.tick)} такт."
                    : $"Пауза внедрения · {blocker}", alert);
            }
            else if (unlocked)
            {
                GUILayout.Label(plan.IsDrawing ? "Чертёж готов" : "Внедрено", positive);
            }
            else
            {
                string duration = plan.IsDrawing ? $"{plan.WorkSeconds:0} с при 100%" : $"{plan.Duration} такт.";
                GUILayout.Label($"{plan.CostText} · {duration}", quiet);
                if (requirement != null)
                    GUILayout.Label(requirement, alert);
                if (!plan.CanStart(game.Role)) GUILayout.Label("Заказ доступен второму игроку.", quiet);
                else if (state.activeResearch >= 0) GUILayout.Label("Дождитесь завершения текущего проекта.", quiet);
                bool wasEnabled = GUI.enabled;
                GUI.enabled = wasEnabled && plan.CanStart(game.Role) && CanSend(game, state)
                    && state.activeResearch < 0 && requirement == null;
                if (GUILayout.Button(plan.IsDrawing ? "Заказать чертёж" : "Внедрить", button))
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
            !game.HostInMenu && !state.ended && (game.Role == ColonyRole.Solo || game.IsConnected);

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
