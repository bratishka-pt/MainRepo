using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private int cityPage;
        private ResearchKind selectedTech = ResearchKind.LocalMining;
        private bool centerTech = true;
        private float treeScale = 1f;
        private Vector2 infoScroll, networkScroll, networkList, politicsScroll, factionScroll;
        private const int ArmyPage = 6;
        private static readonly string[] CityTabs = { "Исследования", "Сети", "Общество", "Биосфера", "Снабжение", "Стратегия", "Устройство армии" };

        private void OpenCity(ColonyRuntime game, int tab, ResearchKind? focus = null)
        {
            if (game.Linking) game.CancelPlacement();
            if (!researchOpen || cityPage != tab)
            {
                removeCandidate = 0;
                lawDraft = -1;
                if (tab == 2)
                {
                    ShowGroup(selectedGroup);
                    factionScroll = Vector2.zero;
                }
            }
            researchOpen = true;
            cityPage = tab;
            if (tab == 0)
            {
                if (focus.HasValue) selectedTech = focus.Value;
                else if (game.State.activeResearch >= 0) selectedTech = (ResearchKind)game.State.activeResearch;
                centerTech = true;
                infoScroll = Vector2.zero;
            }
        }

        private static readonly string[] CityHints = {
            "Чертежи и дерево исследований", "Линии, транспорт и ремонт", "Лояльность групп, законы и условия жизни",
            "Прогноз погоды и питомники", "Склады, грузы и производство", "Бюджеты и совместные решения",
            "Устройство армии · ополчение, профессионалы и снабжение"
        };

        private void CityNavigation(ColonyRuntime game, ColonyState state, Rect row, bool inWindow)
        {
            bool military = game.Role != ColonyRole.Civilian;
            int count = military ? CityTabs.Length : ArmyPage;
            float extra = military && row.width >= 720 ? 38 : 0;
            float step = (row.width - extra) / count;
            for (int i = 0; i < count; i++)
            {
                int tab = i;
                Rect item = new Rect(row.x + step * i, row.y, step - 3 + (i == ArmyPage ? extra : 0), row.height);
                bool pending = i == 5 && state.frontier.proposal > 0;
                string label = i == ArmyPage && extra == 0 ? "Армия" : CityTabs[i];
                if (GUI.Button(item, new GUIContent(label, pending ? "Ожидает решения второго игрока" : CityHints[i]), splitButton))
                    pendingAction = () => OpenCity(game, tab);
                if (inWindow && cityPage == i)
                    Fill(new Rect(item.x, item.yMax, item.width, 3), Green);
                if (pending || i == 1 && game.NetworkLayer >= 0)
                    Fill(new Rect(item.xMax - 7, item.y + 2, 5, 5), pending ? Amber : CivilBlue);
            }
        }

        private void DrawResearch(ColonyRuntime game, ColonyState state)
        {
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.01f, 0.02f, 0.03f, 0.80f));
            float w = Mathf.Min(1430, Screen.width - Margin * 2);
            float h = Mathf.Min(864, Screen.height - Margin * 2);
            var area = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            Frame(area);
            GUI.BeginGroup(area);
            CityNavigation(game, state, new Rect(12, 11, Mathf.Min(840, w - 120), 33), true);
            if (GUI.Button(new Rect(w - 99, 11, 87, 33), "Закрыть", splitButton)) pendingAction = CloseResearch;
            if (w > 1170) GUI.Label(new Rect(w - 309, 11, 203, 33), state.paused ? "Пауза  ·  Пробел" : "Игра идёт  ·  Пробел", centered);
            Rect content = new Rect(12, 57, w - 24, h - 96);
            if (cityPage == 0) DrawTree(game, state, content);
            else if (cityPage == 1) DrawNetworks(game, state, content);
            else if (cityPage == 2) DrawSociety(game, state, content);
            else if (cityPage == ArmyPage) DrawArmy(game, state, content);
            else DrawFrontier(game, state, content);
            string hint = cityPage == 0 ? "Выберите проект. Зелёный · готово     Голубой · можно начать     Жёлтый · выполняется     Серый · недоступно"
                : cityPage == 1 ? "Соединение у входов. Пересечение линий не образует узел. Перегруженный участок можно обойти второй веткой."
                : cityPage == 3 ? "В питомнике сначала выберите пару. После двух суток кормления можно получать пользу от стада."
                : cityPage == 4 ? "Для заказов доступны запасы корабля. Груз на предприятиях, в пути и в резерве учитывается отдельно."
                : cityPage == 5 ? "На ответ есть двое суток. После выбора курса выполняйте условия три дня подряд. Игра продолжится."
                : cityPage == ArmyPage ? "Изменения вступят в силу в начале следующих суток. Лимит обычных пайков устанавливает администрация."
                : "Группа показывает лояльность её участников. При принятии закона вы увидите прогноз для всех групп.";
            GUI.Label(new Rect(14, h - 35, w - 28, 31), string.IsNullOrEmpty(game.Status) ? hint : game.Status,
                string.IsNullOrEmpty(game.Status) ? quiet : alert);
            GUI.EndGroup();
        }

        private static Vector2Int GridSlot(ResearchKind id) => id switch
        {
            ResearchKind.FortifiedPositions => new Vector2Int(0, 0),
            ResearchKind.FieldPacks => new Vector2Int(1, 0),
            ResearchKind.ModularAssembly => new Vector2Int(1, 1),
            ResearchKind.EnrichedFood => new Vector2Int(1, 2),
            ResearchKind.LocalMining => new Vector2Int(0, 3),
            ResearchKind.Metallurgy => new Vector2Int(1, 3),
            ResearchKind.MachineTools => new Vector2Int(2, 3),
            ResearchKind.Mechanization => new Vector2Int(3, 3),
            ResearchKind.Electrification => new Vector2Int(4, 3),
            ResearchKind.Automation => new Vector2Int(5, 3),
            ResearchKind.SupportSlabs => new Vector2Int(0, 7),
            ResearchKind.ReinforcedPlatforms => new Vector2Int(1, 7),
            ResearchKind.Distribution => new Vector2Int(1, 5),
            ResearchKind.Waterworks => new Vector2Int(2, 5),
            ResearchKind.Sanitation => new Vector2Int(3, 5),
            ResearchKind.DistrictHeating => new Vector2Int(3, 6),
            ResearchKind.CleanAir => new Vector2Int(4, 6),
            ResearchKind.Communications => new Vector2Int(5, 4),
            ResearchKind.Recovery => new Vector2Int(4, 5),
            ResearchKind.Freight => new Vector2Int(4, 2),
            ResearchKind.Transit => new Vector2Int(5, 2),
            ResearchKind.Storage => new Vector2Int(1, 4),
            ResearchKind.FieldBiology => new Vector2Int(0, 8),
            ResearchKind.Husbandry => new Vector2Int(1, 8),
            ResearchKind.Precision => new Vector2Int(5, 6),
            ResearchKind.Circuits => new Vector2Int(6, 6),
            ResearchKind.LocalMachinery => new Vector2Int(7, 6),
            ResearchKind.MotorWorks => new Vector2Int(8, 6),
            _ => Vector2Int.zero
        };

        private Rect TechRect(ResearchKind id)
        {
            Vector2Int p = GridSlot(id);
            return new Rect(10 + 183 * p.x * treeScale, 10 + 83 * p.y * treeScale, 152 * treeScale, 65 * treeScale);
        }

        private void FocusTech(ResearchKind id)
        {
            selectedTech = id;
            centerTech = true;
            infoScroll = Vector2.zero;
        }

        private void DrawTree(ColonyRuntime game, ColonyState state, Rect area)
        {
            float panel = Mathf.Clamp(area.width * 0.27f, 224, 318);
            Rect list = new Rect(area.x, area.y + 38, area.width - panel - 8, area.height - 38);
            Rect detail = new Rect(list.xMax + 8, area.y, panel, area.height);
            float x = area.x;
            if (GUI.Button(new Rect(x, area.y, 30, 30), "−", splitButton))
                pendingAction = () => { treeScale = Mathf.Max(0.56f, treeScale - 0.1f); centerTech = true; };
            if (GUI.Button(new Rect(x + 33, area.y, 30, 30), "+", splitButton))
                pendingAction = () => { treeScale = Mathf.Min(1.3f, treeScale + 0.1f); centerTech = true; };
            if (GUI.Button(new Rect(x + 66, area.y, 82, 30), "Обзор", splitButton))
                pendingAction = () => { treeScale = Mathf.Clamp(Mathf.Min((list.width - 34) / 1647f,
                    (list.height - 34) / 747f), 0.56f, 1f); researchScroll = Vector2.zero; centerTech = false; };
            if (state.activeResearch >= 0 && GUI.Button(new Rect(x + 152, area.y, 112, 30), "К текущему", splitButton))
                pendingAction = () => FocusTech((ResearchKind)game.State.activeResearch);
            if (list.width > 450)
                GUI.Label(new Rect(x + 271, area.y, list.width - 271, 30),
                    $"Масштаб {Mathf.RoundToInt(treeScale * 100)}%   ·   {ColonyDevelopment.IndustryStage(state)}", quiet);
            Fill(list, new Color(0.053f, 0.079f, 0.088f));
            Rect canvas = new Rect(0, 0, 1647 * treeScale + 14, 747 * treeScale + 14);
            if (centerTech)
            {
                Vector2 center = TechRect(selectedTech).center;
                researchScroll = new Vector2(Mathf.Clamp(center.x - list.width * 0.5f, 0, Mathf.Max(0, canvas.width - list.width + 16)),
                    Mathf.Clamp(center.y - list.height * 0.5f, 0, Mathf.Max(0, canvas.height - list.height + 16)));
                centerTech = false;
            }
            researchScroll = GUI.BeginScrollView(list, researchScroll, canvas);
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < ColonyDevelopment.ResearchCount; i++)
                {
                    var id = (ResearchKind)i;
                    ResearchPlan plan = ColonyDevelopment.GetResearch(id);
                    if (!plan.Requires.HasValue) continue;
                    ResearchKind previous = plan.Requires.Value;
                    bool highlight = previous == selectedTech || id == selectedTech;
                    if ((pass == 1) != highlight) continue;
                    Rect parent = TechRect(previous), child = TechRect(id);
                    float mid = (parent.xMax + child.x) / 2;
                    Color c = highlight ? Amber : state.HasResearch(previous) ? Green : new Color(0.26f, 0.34f, 0.37f);
                    Fill(new Rect(parent.xMax, parent.center.y - 1, mid - parent.xMax + 1, 2), c);
                    Fill(new Rect(mid - 1, Mathf.Min(parent.center.y, child.center.y) - 1, 2, Mathf.Abs(child.center.y - parent.center.y) + 2), c);
                    Fill(new Rect(mid, child.center.y - 1, child.x - mid, 2), c);
                    Fill(new Rect(child.x - 5, child.center.y - 3, 5, 6), c);
                }
            }
            var label = new GUIStyle(actionText) { fontSize = Mathf.Clamp(Mathf.RoundToInt(treeScale * 13f), 10, 15), wordWrap = true };
            var tag = new GUIStyle(centered) { fontSize = treeScale < 0.9f ? 9 : 11 };
            for (int i = 0; i < ColonyDevelopment.ResearchCount; i++)
            {
                var id = (ResearchKind)i;
                ResearchPlan plan = ColonyDevelopment.GetResearch(id);
                Rect card = TechRect(id);
                bool active = state.activeResearch == i;
                bool done = state.HasResearch(id);
                bool ready = !done && !active && state.activeResearch < 0 && plan.CanStart(game.Role)
                    && ColonyDevelopment.ResearchRequirement(state, plan) == null;
                Color c = done ? Green : active ? Amber : ready ? CivilBlue : Muted;
                bool hover = card.Contains(Event.current.mousePosition);
                Fill(card, id == selectedTech ? Amber : hover ? c : Surface);
                Fill(Inset(card, 2), Color.Lerp(Panel, c, done || active || hover ? 0.23f : 0.055f));
                Fill(new Rect(card.x, card.y, 4, card.height), c);
                GUI.Label(new Rect(card.x + 5, card.y + 2, card.width - 9, card.height * 0.65f), plan.Name, label);
                tag.normal.textColor = c;
                string status = done ? "Готово" : active ? "В работе" : ready ? "Доступно" :
                    plan.Role == ColonyRole.Military ? "Гарнизон" : plan.IsDrawing ? "Чертёж" : "Внедрение";
                GUI.Label(new Rect(card.x + 4, card.y + card.height * 0.63f, card.width - 6, card.height * 0.34f), status, tag);
                if (GUI.Button(card, GUIContent.none, GUIStyle.none))
                    pendingAction = () => { selectedTech = id; infoScroll = Vector2.zero; };
            }
            GUI.EndScrollView();
            Fill(detail, Surface);
            GUILayout.BeginArea(Inset(detail, 8));
            infoScroll = GUILayout.BeginScrollView(infoScroll);
            GUILayout.Label($"Строймат. {state.materials}    Металл {state.metal}\nСырьё {state.rawOre}    Разведданные {state.blueprints}", body);
            ResearchPlan selected = ColonyDevelopment.GetResearch(selectedTech);
            DrawResearchNode(game, state, selectedTech, selected);
            if (state.DrawingInProgress && state.activeResearch == (int)selectedTech) DrawDrawingStatus(state);
            if (selected.IsDrawing)
                GUILayout.Label("Проектное бюро · инженер и архитектор работают на 100%. Остальные с практикой ускоряются с 50% до 90%.", quiet);
            if (selected.Requires.HasValue && GUILayout.Button("← " + ColonyDevelopment.GetResearch(selected.Requires.Value).Name, button))
                pendingAction = () => FocusTech(selected.Requires.Value);
            bool printed = false;
            for (int i = 0; i < ColonyDevelopment.ResearchCount; i++)
            {
                var id = (ResearchKind)i;
                ResearchPlan next = ColonyDevelopment.GetResearch(id);
                if (next.Requires != selectedTech) continue;
                if (!printed) GUILayout.Label("Следующие проекты", heading);
                printed = true;
                if (GUILayout.Button(next.Name + " →", splitButton)) pendingAction = () => FocusTech(id);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
