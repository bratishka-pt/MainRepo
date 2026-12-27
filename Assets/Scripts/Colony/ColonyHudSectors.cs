using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        internal bool CloseSidePanels()
        {
            bool open = resourcesOpen || civilBuildOpen || defenseOpen || militaryBuildOpen;
            resourcesOpen = civilBuildOpen = defenseOpen = militaryBuildOpen = false;
            return open;
        }

        private static readonly Color CivilBlue = new Color(0.52f, 0.81f, 0.98f);
        private static readonly Color Olive = new Color(0.77f, 0.83f, 0.48f);

        private void DrawSector(ColonyRuntime game, ColonyState state, bool military)
        {
            Rect area = military ? RightRect : LeftRect;
            bool allowed = game.Role == ColonyRole.Solo ||
                game.Role == (military ? ColonyRole.Military : ColonyRole.Civilian);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && allowed;
            Color accent = allowed ? (military ? Olive : CivilBlue) : Color.gray;
            Color panel = !allowed ? new Color(0.12f, 0.12f, 0.12f) : military
                ? new Color(0.13f, 0.16f, 0.095f) : new Color(0.075f, 0.14f, 0.20f);
            Color surface = Color.Lerp(panel, accent, 0.115f);
            Fill(area, panel);
            Fill(new Rect(area.x, area.y, area.width, 3f), accent);
            GUI.BeginGroup(Inset(area, 7f));
            float width = area.width - 14f;
            float height = area.height - 14f;
            var first = new Rect(0, 0, width, 56f);
            var second = new Rect(0, 60f, width, SummaryHeight - 60f);
            Fill(first, surface);
            Fill(second, surface);
            if (military)
            {
                Metric(first, "Военнослужащие", state.logistics.CountService(ServiceStatus.Active).ToString(), Ink,
                    "Все мобилизованные, включая тех, кто ждёт места в гарнизоне.");
                Metric(second, "Резервисты", state.logistics.CountService(ServiceStatus.Reserve).ToString(), Ink,
                    "Резерв формируется в сводке населения. Мобилизация доступна в готовой воинской части.");
            }
            else
            {
                float third = width / 3f;
                bool complete = state.tick >= ColonySimulation.TicksPerDay;
                for (int i = 1; i < 3; i++)
                    Fill(new Rect(Mathf.Round(i * third), 8f, 1f, 40f), panel);
                string growth = state.population < 2 ? "Для прироста нужны хотя бы два жителя."
                    : state.population >= state.housingCapacity ? "Для прироста нужно свободное жильё."
                    : !state.CanGrow ? "Нужен суточный запас еды на всех, включая нового жителя."
                    : $"При текущих условиях новый житель появляется в среднем раз в {state.MeanGrowthSeconds:0.#} сек.";
                Metric(new Rect(0, 0, third, first.height), "Жители", state.population.ToString(), Ink,
                    "Все жители колонии, включая резервистов и военнослужащих.\n" + growth);
                Metric(new Rect(third, 0, third, first.height), "Своб. мест",
                    Mathf.Max(0, state.housingCapacity - state.population).ToString(), Ink,
                    $"Свободные жилые места. Всего мест в колонии · {state.housingCapacity}.");
                Metric(new Rect(2 * third, 0, third, first.height), "Еда / сутки",
                    complete ? state.dailyBalance.ToString("+0;−0;0") : "—",
                    !complete || state.dailyBalance == 0 ? Ink : state.dailyBalance > 0 ? Green : Red,
                    complete ? "Баланс еды за последние полные сутки." : "Баланс еды появится по итогам первых суток.");
                Metric(new Rect(0, second.y, width * 0.54f, second.height), "Брикеты", (state.food + state.enrichedFood).ToString(), Ink,
                    $"Обычные брикеты · {state.food}\nОбогащённые · {state.enrichedFood}\nБез запасов в зданиях и в пути.");
                var deaths = new Rect(width * 0.54f, second.y, width * 0.46f, second.height);
                Fill(new Rect(deaths.x, deaths.y + 6f, 1f, deaths.height - 12f), panel);
                GUI.Label(deaths, new GUIContent($"Умерло · {state.deaths}",
                    "За всю игру, включая карьер, голод и потери при налётах."), actionText);
            }

            bool building = military ? militaryBuildOpen : civilBuildOpen;
            bool details = military ? defenseOpen : resourcesOpen;
            float y = SummaryHeight + 6f;
            string caption = military ? (game.OrdersMode ? "Отряды" : "Сводка") : "Ресурсы и снабжение";
            if (building || details)
            {
                GUI.Label(new Rect(0, y, width - 88f, 32f), building ? "Строительство" : caption,
                    width < 280f ? actionText : clockText);
                if (GUI.Button(new Rect(width - 84, y, 84, 32),
                    new GUIContent("Закрыть", "Свернуть панель и вернуться к обзору карты."), button))
                    pendingAction = () =>
                    {
                        if (military && game.OrdersMode) game.ToggleOrders();
                        else if (military) militaryBuildOpen = defenseOpen = false;
                        else civilBuildOpen = resourcesOpen = false;
                    };
                y += 38f;
                GUILayout.BeginArea(new Rect(0, y, width, Mathf.Max(1f, height - y)));
                Vector2 scroll = GUILayout.BeginScrollView(military ? rightScroll : leftScroll);
                if (building)
                    DrawConstruction(game, state, military);
                else if (military)
                    DrawSituation(game, state);
                else
                {
                    if (state.cityShortage > 0) GUILayout.Label(state.cityStatus, danger);
                    DrawCivilSupport(game, state);
                    if (state.army.foodSpent > 0 || state.army.materialsSpent > 0 || state.army.foodMissing || state.army.armorMissing)
                        GUILayout.Label($"Армия сверх нормы за сутки · брикеты {state.army.foodSpent}, материалы {state.army.materialsSpent}", quiet);
                    if (state.army.lastRiotTick > 0) GUILayout.Label(state.army.lastRiot, alert);
                    foreach (Settlement town in state.border.settlements)
                        if (town.surveyed) VeinInfo(town);
                    DrawResources(state);
                    if (CanSend(game, state))
                        DrawAdjustment(game, $"Гарнизону · {state.garrisonRationLimit}", CommandKind.GarrisonRations,
                            state.garrisonRationLimit > 0, state.garrisonRationLimit < ColonySimulation.MaxRations);
                }
                GUILayout.EndScrollView();
                if (military) rightScroll = scroll; else leftScroll = scroll;
                GUILayout.EndArea();
            }
            else
            {
                const float size = BuildIconSize;
                var icon = new Rect(military ? width - size : 0f, y, size, size);
                var actions = new Rect(military ? 0f : size + 6f, y, width - size - 6f, size);
                string buildHint = military ? "Строительство · разместить воинскую часть." :
                    "Строительство · возвести или снести здание, изменить рельеф.";
                if (Action(icon, buildHint))
                    pendingAction = () =>
                    {
                        if (military) { militaryBuildOpen = true; rightScroll = Vector2.zero; }
                        else { civilBuildOpen = true; leftScroll = Vector2.zero; }
                    };
                DrawBuildIcon(icon, military, allowed);

                Rect info = actions;
                info.height = 35f;
                if (military) info.y += 41f;
                if (Action(info, military ? "Открыть сводку об угрозах, снабжении гарнизона и обороне." :
                    "Проверить запасы, расход ресурсов и снабжение гарнизона."))
                    pendingAction = () =>
                    {
                        if (military) { defenseOpen = true; rightScroll = Vector2.zero; }
                        else { resourcesOpen = true; leftScroll = Vector2.zero; }
                    };
                if (military)
                {
                    Rect squads = new Rect(info.x, y, info.width, 35f);
                    if (Action(squads, "Выбор бойцов, состав отрядов и приказы на карте. Клавиша B."))
                        pendingAction = game.ToggleOrders;
                    GUI.Label(squads, "Отряды · B", actionText);
                    GUI.Label(info, $"Сводка · готовы {state.garrisonReady}/{state.garrisonWorkers}", actionText);
                }
                else
                {
                    GUI.Label(info, caption, actionText);
                    var census = new Rect(info.x, y + 41f, info.width, 35f);
                    if (Action(census, "Выбрать жителей для резерва или отправки в глиняный карьер."))
                        pendingAction = () => OpenRoster(game, CommandKind.EnlistReserve, 0);
                    GUI.Label(census, "Сводка населения", actionText);
                }
            }
            GUI.EndGroup();
            GUI.enabled = enabled;

            bool Action(Rect box, string tooltip)
            {
                bool hovered = GUI.enabled && box.Contains(Event.current.mousePosition);
                Color face = Color.Lerp(panel, accent, hovered ? 0.34f : 0.19f);
                Fill(box, hovered ? accent : Color.Lerp(panel, accent, 0.38f));
                Fill(Inset(box, 1f), face);
                return GUI.Button(box, new GUIContent("", allowed ? tooltip : ""), GUIStyle.none);
            }

            void Metric(Rect box, string label, string value, Color tone, string tooltip)
            {
                // Keep read-only figures bright enough to read when the rest of the sector is disabled.
                bool interactive = GUI.enabled;
                if (!allowed) GUI.enabled = true;
                centered.normal.textColor = allowed ? Color.Lerp(accent, Ink, 0.46f) : new Color(0.68f, 0.68f, 0.68f);
                number.normal.textColor = allowed ? tone : new Color(0.74f, 0.74f, 0.74f);
                if (box.y == 0f)
                {
                    GUI.Label(new Rect(box.x, 3f, box.width, 20f), label, centered);
                    GUI.Label(new Rect(box.x, 21f, box.width, 33f), value, number);
                }
                else
                {
                    centered.alignment = TextAnchor.MiddleLeft;
                    number.alignment = TextAnchor.MiddleRight;
                    GUI.Label(new Rect(box.x + 12f, box.y, box.width - (military ? 96f : 68f), box.height), label, centered);
                    GUI.Label(new Rect(box.xMax - (military ? 94f : 66f), box.y, military ? 82f : 60f, box.height), value, number);
                    centered.alignment = number.alignment = TextAnchor.MiddleCenter;
                }
                centered.normal.textColor = Muted;
                number.normal.textColor = Ink;
                if (interactive) GUI.Label(box, new GUIContent("", tooltip), GUIStyle.none);
                GUI.enabled = interactive;
            }
        }

        private static void DrawBuildIcon(Rect rect, bool military, bool allowed)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color wall = military ? Olive : CivilBlue;
            Color shade = wall * new Color(0.52f, 0.62f, 0.72f);
            Color light = Color.Lerp(wall, Color.white, 0.58f);
            Color dark = new Color(0.075f, 0.11f, 0.14f);
            Color steel = new Color(0.65f, 0.74f, 0.8f);

            GUI.BeginGroup(rect);
            if (military)
            {
                // Flag, curtain wall, crenellated towers and recessed gate.
                Box(27, 8, 3, 26, light);
                Box(30, 8, 15, 9, Red);
                Box(45, 10, 5, 9, new Color(0.79f, 0.29f, 0.19f));
                Box(8, 30, 44, 27, dark);
                Box(10, 32, 40, 22, shade);
                Box(10, 32, 40, 3, light);
                Box(25, 39, 10, 17, dark);
                Box(23, 42, 14, 14, dark);
                for (int x = 8; x <= 38; x += 30)
                {
                    Box(x, 26, 14, 29, wall);
                    Box(x + 11, 26, 3, 29, shade);
                    for (int i = 0; i < 3; i++) Box(x + 5 * i, 21, 4, 6, wall);
                    Box(x - 1, 28, 16, 3, light);
                    Box(x + 4, 35, 4, 8, dark);
                    Box(x + 2, 48, 5, 2, shade);
                }
            }
            else
            {
                // Two staggered apartment blocks with a parapet and lit windows.
                Box(7, 23, 46, 34, shade);
                Box(6, 21, 48, 3, light);
                Box(16, 12, 27, 44, wall);
                Box(22, 8, 12, 5, shade);
                Box(14, 12, 31, 4, light);
                Box(40, 16, 3, 39, shade);
                for (int floor = 0; floor < 4; floor++)
                {
                    for (int col = 0; col < 3; col++)
                    {
                        int x = 19 + col * 7, y = 19 + floor * 8;
                        Box(x, y, 5, 6, dark);
                        Box(x, y + 1, 4, 4, (floor + 2 * col) % 4 == 1 ? Amber : shade);
                    }
                    if (floor == 0) continue;
                    Box(10, 19 + floor * 8, 4, 5, dark);
                    Box(46, 19 + floor * 8, 4, 5, dark);
                }
                Box(24, 44, 9, 12, dark);
                Box(22, 43, 13, 2, light);
                Box(6, 55, 48, 2, light);
            }

            // Both tools share a dark outline to keep them distinct from the facade.
            Matrix4x4 matrix = GUI.matrix;
            GUI.BeginGroup(new Rect(4, 3, 72, 73));
            GUIUtility.RotateAroundPivot(43f, new Vector2(49, 50));
            Box(44, 34, 10, 39, dark);
            Box(46, 36, 6, 35, steel);
            Box(46, 36, 2, 34, Ink);
            Box(40, 26, 18, 15, dark);
            Box(42, 28, 14, 11, Ink);
            Box(46, 26, 6, 9, dark);
            Box(48, 66, 2, 3, dark);
            GUI.matrix = matrix;
            GUIUtility.RotateAroundPivot(-43f, new Vector2(49, 50));
            Box(44, 32, 10, 41, dark);
            Box(46, 34, 6, 37, Amber);
            Box(50, 35, 2, 36, new Color(0.74f, 0.39f, 0.18f));
            Box(36, 27, 27, 13, dark);
            Box(38, 29, 23, 9, steel);
            Box(38, 29, 23, 3, Ink);
            Box(41, 32, 2, 6, dark);
            GUI.matrix = matrix;
            GUI.EndGroup();
            GUI.EndGroup();

            void Box(float x, float y, float w, float h, Color color)
            {
                if (!allowed) color = Color.Lerp(Color.black, Color.gray, color.grayscale * 1.35f);
                Fill(new Rect(x, y, w, h), color);
            }
        }
    }
}
