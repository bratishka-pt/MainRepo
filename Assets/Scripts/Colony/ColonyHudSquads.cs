using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private bool moreOrders;
        private int cardOffset;
        private readonly int[] teamSizes = new int[10];
        private readonly int[] teamSelected = new int[10];

        private int CountSquads(ColonyRuntime game, ColonyState state)
        {
            System.Array.Clear(teamSizes, 0, teamSizes.Length);
            System.Array.Clear(teamSelected, 0, teamSelected.Length);
            foreach (ColonyPerson p in state.logistics.people)
            {
                if (!p.Serving) continue;
                int n = Mathf.Clamp(p.squad, 0, 9);
                teamSizes[n]++;
                if (game.Selection.Contains(p.id)) teamSelected[n]++;
            }
            for (int i = 1; i <= 9; i++)
                if (teamSizes[i] == 0) return i;
            return 0;
        }

        private static ColonyFighter FighterOf(ColonyState state, ColonyPerson p) =>
            state.battle.fighters.Find(f => !f.attacker && f.id == p.id);

        private void DrawSquadStrip(ColonyRuntime game, ColonyState state, Rect area)
        {
            bool enabled = GUI.enabled;
            int firstFree = CountSquads(game, state);
            int count = game.Selection.Count;
            float w = area.width - 12;
            GUI.BeginGroup(Inset(area, 6));
            float title = w >= 800 ? 175 : 100;
            GUI.Label(new Rect(0, 0, title, 30), w >= 800 ? $"Выбрано {count} · {OrderLabel(game.OrderTool)}" :
                $"Выбрано {count}", actionText);
            float newWidth = w >= 760 ? 124 : 82;
            float step = (w - title - newWidth) / 9;
            for (int i = 1; i <= 9; i++)
            {
                int n = i;
                Rect box = new Rect(title + (n - 1) * step, 0, step - 3, 30);
                GUI.enabled = enabled && teamSizes[n] > 0;
                string label = teamSizes[n] == 0 ? n + "  –" : n + "  (" + teamSizes[n] + ")";
                if (GUI.Button(box, new GUIContent(label, $"Отряд {n} · выбрано {teamSelected[n]} из {teamSizes[n]}. Цифра выбирает, Ctrl + цифра заменяет состав."), splitButton))
                {
                    bool add = Event.current.shift;
                    pendingAction = () => { cardOffset = 0; game.SelectSquad(n, add); };
                }
                if (teamSelected[n] > 0)
                    Fill(new Rect(box.x, box.yMax - 3, box.width, 3), teamSelected[n] == teamSizes[n] ? Green : Amber);
            }
            GUI.enabled = enabled && count > 0 && firstFree != 0 && CanSend(game, state);
            if (GUI.Button(new Rect(w - newWidth, 0, newWidth, 30), new GUIContent(
                firstFree == 0 ? "Занято 9/9" : (w >= 760 ? "Новый отряд " : "+ ") + firstFree,
                "Перевести выделенных бойцов в свободный отряд. Остальные сохранят свои номера."), splitButton))
                pendingAction = () => game.SetSquad(firstFree, true);
            GUI.enabled = enabled;
            if (count == 0)
            {
                cardOffset = 0;
                GUI.Label(new Rect(0, 33, w, 51), "Выберите бойцов рамкой, нажмите ЛКМ на бойца или метку у входа.\nВо вкладке «Состав» можно выбрать каждого по имени.", actionText);
            }
            else
            {
                int slots = Mathf.Max(1, Mathf.FloorToInt((w - 62) / 164));
                cardOffset = Mathf.Clamp(cardOffset, 0, Mathf.Max(0, count - slots));
                float cardWidth = Mathf.Min(215, (w - 62) / slots);
                GUI.enabled = enabled && cardOffset > 0;
                if (GUI.Button(new Rect(0, 34, 28, 51), "‹", button)) cardOffset = Mathf.Max(0, cardOffset - slots);
                GUI.enabled = enabled && cardOffset + slots < count;
                if (GUI.Button(new Rect(w - 28, 34, 28, 51), "›", button)) cardOffset = Mathf.Min(count - slots, cardOffset + slots);
                GUI.enabled = enabled;
                int index = 0;
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if (!p.Serving || !game.Selection.Contains(p.id)) continue;
                    int slot = index++ - cardOffset;
                    if (slot < 0 || slot >= slots) continue;
                    ColonyFighter f = FighterOf(state, p);
                    bool ready = ColonyRuntime.CanOrder(p, f);
                    string prefix = p.squad == 0 ? "–" : p.squad.ToString();
                    string hp = f == null ? "" : $" · {f.health}%";
                    Rect card = new Rect(31 + slot * cardWidth, 34, cardWidth - 3, 51);
                    string name = string.IsNullOrEmpty(p.firstName) ? p.lastName : $"{p.firstName[0]}. {p.lastName}";
                    string tip = $"{p.firstName} {p.lastName} · {p.Condition}\nДух {p.morale:0}% · усталость {p.fatigue:0}%\nНажмите, чтобы снять выделение с бойца.";
                    if (GUI.Button(card, new GUIContent($"[{prefix}] {name}   ×\n{FieldStatus(p, f)}{hp}", tip), splitButton))
                        pendingAction = () => game.SelectMember(p.id);
                    Fill(new Rect(card.x, card.y, 3, card.height), ready ? Green : Amber);
                }
            }
            bool error = !string.IsNullOrWhiteSpace(game.Status);
            string hint = w >= 900 ? "ЛКМ · отряд    Ctrl + ЛКМ · один    Shift · добавить    1–9 · выбор    Ctrl + 1–9 · заменить состав    ПКМ · приказ    B / Esc · выйти"
                : "Ctrl + ЛКМ · один    Shift · добавить    1–9 · отряд    ПКМ · приказ    B · выход";
            GUI.Label(new Rect(0, 88, w, 22), error ? game.Status : hint, error ? alert : centered);
            GUI.EndGroup();
            GUI.enabled = enabled;
        }

        private void DrawSquadPanel(ColonyRuntime game, ColonyState state)
        {
            bool enabled = GUI.enabled;
            bool canSend = enabled && CanSend(game, state);
            int count = game.Selection.Count;
            int serving = 0, ready = 0, level = -2, meals = 0;
            foreach (ColonyPerson p in state.logistics.people)
            {
                if (!p.Serving) continue;
                serving++;
                if (!game.Selection.Contains(p.id)) continue;
                ColonyFighter f = FighterOf(state, p);
                if (ColonyRuntime.CanOrder(p, f)) ready++;
                if (level == -2) level = p.initiative;
                else if (p.initiative != level) level = 2;
                meals += f?.meals ?? 0;
            }
            GUILayout.BeginHorizontal();
            Tab("Приказы", 0);
            Tab("Состав", 1);
            Tab("Вылазки", 2);
            GUILayout.EndHorizontal();
            if (serving == 0)
            {
                GUILayout.Label("Пока нет военнослужащих", heading);
                GUILayout.Label("Гражданский назначает резервистов в «Сводке населения». Закройте «Отряды», выберите готовую воинскую часть и мобилизуйте резерв.", body);
                return;
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Выбрать готовых", splitButton))
                pendingAction = () => { cardOffset = 0; game.SelectReady(); };
            GUI.enabled = enabled && count > 0;
            if (GUILayout.Button("Снять выбор", splitButton)) pendingAction = game.ClearTroops;
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
            if (count == 0) GUILayout.Label("ЛКМ по бойцу или метке у входа. Протяните рамку для выбора нескольких. Ctrl + ЛКМ выбирает одного.", body);
            else
            {
                GUILayout.Label($"Готовы {ready}/{count} · брикетов с собой {meals}", ready < count ? alert : body);
                if (ready < count) GUILayout.Label("Приказ примут только готовые. Причины видны в «Составе».", quiet);
            }
            if (fieldPage == 1) DrawTeamRoster(game, state, canSend);
            else if (fieldPage == 2)
            {
                GUI.enabled = canSend;
                GUILayout.Label("Выберите поселение по номеру на карте. Кнопка вылазки сразу отправит выбранных бойцов.", quiet);
                DrawDistrict(game, state);
            }
            else
            {
                GUILayout.BeginHorizontal();
                Tool(FieldAction.Guard);
                Tool(FieldAction.Attack);
                GUILayout.EndHorizontal();
                GUILayout.Label(game.OrderTool switch
                {
                    FieldAction.Guard => "Защита · занять указанное место и удерживать его. При свободной инициативе можно отойти на 2 клетки.",
                    FieldAction.Attack => "Нападение · идти к точке, сближаться с противником рядом с ней. Когда цель исчезнет, вернуться на позицию.",
                    FieldAction.Patrol => "Патруль · ходить туда и обратно от текущего места до точки, указанной ПКМ.",
                    FieldAction.Escort => "Сопровождение · нажмите ПКМ по жителю, чтобы следовать за ним.",
                    _ => "Выберите приказ и укажите место на карте."
                }, body);
                if (game.OrderTool == FieldAction.Guard || game.OrderTool == FieldAction.Attack)
                    GUILayout.Label("ПКМ ставит точку. Протяните ПКМ, чтобы расставить бойцов в линию. Shift + ПКМ добавляет следующий приказ.", positive);
                GUILayout.Space(3);
                GUILayout.Label(level == 2 ? "Инициатива · разная" : "Инициатива", heading);
                GUI.enabled = canSend && count > 0;
                GUILayout.BeginHorizontal();
                Initiative(-1, "Строго");
                Initiative(0, "Обычно");
                Initiative(1, "Свободно");
                GUILayout.EndHorizontal();
                GUI.enabled = enabled;
                GUILayout.Label(game.OrderTool == FieldAction.Guard || game.OrderTool == FieldAction.Attack
                    ? "На кнопках показано, как далеко можно отойти от своей позиции к противнику. После боя каждый вернётся на своё место."
                    : "Инициатива применяется при защите и нападении. На сопровождение и патруль она не влияет.", quiet);
                GUI.enabled = canSend && count > 0;
                if (GUILayout.Button("Вернуть в часть", button)) pendingAction = () => game.ChooseOrder(FieldAction.Return);
                GUILayout.Label("Бойцы возвращаются на свой пост и сдают груз.", quiet);
                GUI.enabled = enabled;
                if (state.border.planned)
                {
                    GUILayout.Label(state.border.Title, alert);
                    GUI.enabled = canSend && count > 0;
                    if (GUILayout.Button("Защищать место события", button))
                        pendingAction = () => game.Order(FieldAction.Guard, 0, state.border.x, state.border.z);
                    if (state.border.moving && state.battle.active && GUILayout.Button("Сопровождать группу события", button))
                        pendingAction = () => game.Order(FieldAction.Escort);
                    GUI.enabled = enabled;
                }
                if (GUILayout.Button(moreOrders ? "− Скрыть дополнительные" : "+ Дополнительные приказы", splitButton))
                    pendingAction = () => moreOrders = !moreOrders;
                if (moreOrders)
                {
                    Tool(FieldAction.Patrol);
                    GUILayout.Label("Ходить между местом старта и точкой на карте.", quiet);
                    Tool(FieldAction.Escort);
                    GUILayout.Label("Следовать за жителем, которого укажете ПКМ.", quiet);
                    GUI.enabled = canSend && count > 0;
                    if (GUILayout.Button("Срочно отступить", button))
                        pendingAction = () => game.ChooseOrder(FieldAction.Retreat);
                    GUILayout.Label("Отменяет очередь. Бойцы сразу выходят из боя и возвращаются в часть.", quiet);
                }
            }
            GUI.enabled = enabled;

            void Tab(string title, int page)
            {
                if (GUILayout.Button((fieldPage == page ? "• " : "") + title, splitButton))
                    pendingAction = () => { fieldPage = page; rightScroll = Vector2.zero; };
            }
            void Tool(FieldAction action)
            {
                if (GUILayout.Button((game.OrderTool == action ? "• " : "") + OrderLabel(action), button))
                    pendingAction = () => game.ChooseOrder(action);
            }
            void Initiative(int n, string title)
            {
                int radius = ColonyCombat.InitiativeRadius(game.OrderTool, n);
                string range = game.OrderTool != FieldAction.Guard && game.OrderTool != FieldAction.Attack ? "" :
                    radius == 0 ? "\nНа месте" : $"\nДо {radius} кл.";
                if (GUILayout.Button((level == n ? "• " : "") + title + range, splitButton))
                    pendingAction = () => game.SetInitiative(n);
            }
        }

        private void DrawTeamRoster(ColonyRuntime game, ColonyState state, bool canSend)
        {
            bool enabled = GUI.enabled;
            int free = CountSquads(game, state);
            GUILayout.Label("Собрать отряд", heading);
            GUILayout.Label("Отметьте бойцов по имени. Выберите новый отряд или добавьте их к существующему по номеру. Остальные останутся в своих отрядах.", quiet);
            bool canChange = canSend && game.Selection.Count > 0;
            GUI.enabled = canChange && free != 0;
            if (GUILayout.Button(free == 0 ? "Все 9 отрядов заняты" : $"Новый отряд №{free}", button))
                pendingAction = () => game.SetSquad(free, true);
            GUI.enabled = canChange;
            for (int row = 0; row < 3; row++)
            {
                GUILayout.BeginHorizontal();
                for (int i = 1; i <= 3; i++)
                {
                    int n = row * 3 + i;
                    if (GUILayout.Button($"+ №{n} ({teamSizes[n]})", splitButton))
                        pendingAction = () => game.SetSquad(n, true);
                }
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button("Вывести выбранных из отрядов", splitButton))
                pendingAction = () => game.SetSquad(0);
            GUI.enabled = enabled;
            GUILayout.Label("1–9 выбирает отряд. Ctrl + цифра заменяет весь состав. Автозащита вызывает только бойцов вне отрядов.", quiet);
            GUILayout.Label("Командир с пайком в радиусе 6 клеток замедляет рост усталости на 20% и вдвое снижает потерю духа при ранении товарища. Потеря командира стоит 18 духа.", quiet);
            foreach (ColonyPerson p in state.logistics.people)
            {
                if (!p.Serving) continue;
                ColonyFighter f = FighterOf(state, p);
                string squad = p.squad == 0 ? "–" : p.squad.ToString();
                bool chosen = game.Selection.Contains(p.id);
                if (GUILayout.Button((chosen ? "✓ " : "") + $"[{squad}] {p.firstName} {p.lastName}", button))
                    pendingAction = () => game.SelectMember(p.id);
                if (p.squad > 0)
                {
                    GUILayout.Label((p.commander ? "Командир" : ColonyCombat.UnderCommand(state, f, p) ?
                        "Рядом с командиром" : "Боец") + $" · опыт {p.experience}", p.commander ? positive : body);
                    if (p.commander || p.experience > 0 && p.wound == 0 && p.morale >= 25)
                    {
                        if (canSend && GUILayout.Button(p.commander ? "Снять с должности" : "Назначить командиром", splitButton))
                            pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.SetCommander,
                                personIds = new[] { p.id }, value = p.commander ? 0 : 1, targetId = p.squad });
                    }
                    else GUILayout.Label("Для командования нужны опыт от 1, здоровье и дух от 25%.", quiet);
                }
                string initiative = p.initiative < 0 ? "строго" : p.initiative > 0 ? "свободно" : "обычно";
                if (p.militiaVolunteer)
                    GUILayout.Label($"Ополчение · скорость по приказу {state.army.OrderSpeed(true)}%", state.army.Hesitates(p) ? alert : positive);
                GUILayout.Label($"{FieldStatus(p, f)} · {p.Condition} · {initiative}", ColonyRuntime.CanOrder(p, f) ? quiet : alert);
            }
        }
    }
}
