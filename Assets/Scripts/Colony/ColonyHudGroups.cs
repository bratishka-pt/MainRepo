using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private int civicPage, selectedGroup, firstLaw;
        private bool seatPreview, memberList;
        private readonly int[] approvalForecast = new int[5];
        private readonly int[] reasons = new int[ColonyOpinion.Reasons.Length];
        private static readonly string[] CivicTabs = { "Группа", "Законы", "Условия" };
        private static readonly string[] Advice = {
            "8-часовой день даёт +8. Связь дома даёт ещё +6. Смена в 12 часов снижает лояльность на 6.",
            "Курс «Экология» даёт +12. Каждые 4 пункта суммарного загрязнения почвы и рек отнимают 1. Подключите очистные.",
            "«Соседство» даёт +14, «Гарнизон» отнимает 18. Каждые 6 пунктов напряжённости у самых недовольных соседей отнимают ещё 1.",
            "Курс «Гарнизон» даёт +15, «Соседство» отнимает 8. Укомплектованный гарнизон без нехватки пайков даёт +5 вместо −8.",
            "«Самоуправление» даёт +12. Жильё в модуле даёт ещё +6, жизнь на корабле отнимает 9. Закон «Местным» меняет очередь на жильё."
        };

        private void ShowGroup(int group)
        {
            civicPage = 0;
            selectedGroup = Mathf.Clamp(group, 0, SocietyState.Groups.Length - 1);
            lawDraft = -1;
            seatPreview = memberList = false;
            politicsScroll = Vector2.zero;
        }

        private void ShowLaw(int law, int option = -1)
        {
            civicPage = 1;
            firstLaw = law;
            lawDraft = option < 0 ? -1 : law;
            lawOption = option;
            seatPreview = false;
            politicsScroll = Vector2.zero;
        }

        private void DrawSociety(ColonyRuntime game, ColonyState state, Rect area)
        {
            SocietyState s = state.society;
            float width = Mathf.Clamp(area.width * 0.39f, 226f, 458f);
            Rect opinions = new Rect(area.x, area.y, width, area.height);
            Rect detail = new Rect(opinions.xMax + 10, area.y, area.width - width - 10, area.height);
            Fill(opinions, Surface);
            Fill(detail, Color.Lerp(Panel, CivilBlue, 0.05f));
            GUILayout.BeginArea(Inset(opinions, 10));
            factionScroll = GUILayout.BeginScrollView(factionScroll);
            GUILayout.Label("Общество", heading);
            CityMeter("Довольство", state.satisfaction + "%", state.satisfaction / 100f, Green);
            CityMeter("Лояльность совету", s.approval + "%", s.approval / 100f, CivilBlue);
            CityMeter("Напряжённость", s.tension + "%", s.tension / 100f, s.tension >= 55 ? Red : Amber);
            GUILayout.Label("Выберите группу, чтобы узнать причины и повлиять на её лояльность.", body);
            for (int i = 0; i < SocietyState.Groups.Length; i++)
            {
                int group = i, n = s.people[i];
                bool selected = i == selectedGroup && civicPage == 0;
                Rect box = GUILayoutUtility.GetRect(0f, 59f, GUILayout.ExpandWidth(true));
                box.height -= 4;
                Color level = n == 0 ? Muted : s.support[i] < 35 ? Red : s.support[i] < 55 ? Amber : Green;
                Fill(box, Color.Lerp(Panel, CivilBlue, selected ? 0.26f : box.Contains(Event.current.mousePosition) ? 0.14f : 0f));
                if (selected) Fill(new Rect(box.x, box.y, 4, box.height), CivilBlue);
                GUI.Label(new Rect(box.x + 9, box.y + 3, box.width - 14, 20), SocietyState.Groups[i], body);
                string stats = n == 0 ? "Нет жителей" : $"{n} чел.    {s.support[i]}%";
                if (s.represented == i + 1) stats += "    В совете";
                GUI.Label(new Rect(box.x + 9, box.y + 23, box.width - 12, 21), stats, selected ? positive : quiet);
                Rect bar = new Rect(box.x + 9, box.yMax - 8, box.width - 18, 3);
                Fill(bar, Surface);
                Fill(new Rect(bar.x, bar.y, bar.width * s.support[i] / 100f, bar.height), level);
                if (GUI.Button(box, GUIContent.none, GUIStyle.none)) pendingAction = () => ShowGroup(group);
            }
            GUILayout.Space(6);
            DrawAssembly(game, state);
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            float step = (detail.width - 16) / 3;
            for (int i = 0; i < CivicTabs.Length; i++)
            {
                int page = i;
                Rect tab = new Rect(detail.x + 9 + i * step, detail.y + 8, step - 3, 32);
                if (GUI.Button(tab, CivicTabs[i], splitButton))
                    pendingAction = () => { ShowGroup(selectedGroup); firstLaw = 0; civicPage = page; };
                if (i == civicPage) Fill(new Rect(tab.x, tab.yMax, tab.width, 3), CivilBlue);
            }
            GUILayout.BeginArea(new Rect(detail.x + 12, detail.y + 51, detail.width - 24, detail.height - 61));
            politicsScroll = GUILayout.BeginScrollView(politicsScroll);
            if (civicPage == 0) GroupReport(game, state);
            else if (civicPage == 1) DrawLaws(game, state, detail.width);
            else DrawConditions(game, state);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void GroupReport(ColonyRuntime game, ColonyState state)
        {
            SocietyState s = state.society;
            int g = selectedGroup, n = s.people[g];
            GUILayout.Label(SocietyState.Groups[g], heading);
            GUILayout.Label(SocietyState.Wishes[g], body);
            if (n == 0)
            {
                GUILayout.Label(g == 4 ? "Пока нет представителей. Эта группа появляется среди родившихся на Аргирее." :
                    "В колонии сейчас нет представителей этой группы.", quiet);
                return;
            }
            CityMeter("Лояльность", s.support[g] + "%", s.support[g] / 100f, s.support[g] < 35 ? Red : Green);
            GUILayout.Label("Как изменить", positive);
            GUILayout.Label(Advice[g], body);
            int law = g == 0 ? 0 : 3;
            int option = g == 0 ? 0 : g;
            string policyName = SocietyState.Options[law][option];
            bool current = s.Law(law) == option;
            if (GUILayout.Button((current ? "Действует · " : "Посмотреть закон · ") + policyName, splitButton))
                pendingAction = () => ShowLaw(law, current ? -1 : option);
            if (g == 4 && GUILayout.Button("Очередь на жильё · Местным", splitButton))
                pendingAction = () => ShowLaw(2, 2);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(g == 1 ? "Биосфера" : g == 3 ? "Снабжение" : "Сети", splitButton))
                pendingAction = () => OpenCity(game, g == 1 ? 3 : g == 3 ? 4 : 1);
            if (GUILayout.Button("Стратегия", splitButton)) pendingAction = () => OpenCity(game, 5);
            GUILayout.EndHorizontal();

            int seat = s.represented == g + 1 ? 0 : g + 1;
            GUILayout.Space(6);
            GUILayout.Label("Место в совете", heading);
            GUILayout.Label(s.represented == 0 ? "Сейчас свободно." : "Сейчас занимает группа «" + SocietyState.Groups[s.represented - 1] + "».", body);
            GUILayout.Label("Одна группа получает +12, остальные −3. Освобождение места снимает все эти поправки. Смена раз в сутки.", quiet);
            if (game.Role == ColonyRole.Military) GUILayout.Label("Представителя назначает гражданский игрок.", quiet);
            if (s.nextSeat > state.tick) GUILayout.Label($"Новое назначение через {s.nextSeat - state.tick} такт.", alert);
            if (!seatPreview)
            {
                if (GUILayout.Button(seat == 0 ? "Посмотреть эффект освобождения места" : "Предложить представителя", button))
                    pendingAction = () => seatPreview = true;
            }
            else
            {
                DrawImpact(state, -1, -1, seat);
                GUILayout.BeginHorizontal();
                bool old = GUI.enabled;
                GUI.enabled = old && CivilControl(game, state) && state.tick >= s.nextSeat;
                if (GUILayout.Button(seat == 0 ? "Освободить место" : "Дать место группе", button))
                    pendingAction = () => { seatPreview = false; game.Send(new ColonyCommand { kind = CommandKind.CouncilSeat, value = seat }); };
                GUI.enabled = old;
                if (GUILayout.Button("Отмена", button)) pendingAction = () => seatPreview = false;
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(9);
            GUILayout.Label("Из чего складывается лояльность", heading);
            GUILayout.Label("Средний вклад на жителя в процентных пунктах. У каждого лояльность ограничена диапазоном 0–100%.", quiet);
            ColonyOpinion.Forecast(state, approvalForecast, g, reasons);
            for (int i = 0; i < reasons.Length; i++)
            {
                if (reasons[i] == 0) continue;
                float value = reasons[i] / (float)n;
                GUILayout.BeginHorizontal();
                GUILayout.Label(ColonyOpinion.Reasons[i], body);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{value:+0.#;-0.#;0}", value > 0 ? positive : danger);
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button((memberList ? "Скрыть жителей" : "Жители группы") + " · " + n, splitButton))
                pendingAction = () => memberList = !memberList;
            if (memberList)
                foreach (ColonyPerson p in state.logistics.people)
                    if (p.civicGroup == g + 1) GUILayout.Label($"{p.firstName} {p.lastName} · {p.approval}% · {CityGrid.Name(state, p.home)}", quiet);
        }

        private void DrawImpact(ColonyState state, int law, int choice, int seat = -1)
        {
            SocietyState s = state.society;
            ColonyOpinion.Forecast(state, approvalForecast, law: law, choice: choice, seat: seat);
            GUILayout.Label("Лояльность сразу после решения", heading);
            for (int i = 0; i < approvalForecast.Length; i++)
            {
                if (s.people[i] == 0) continue;
                int next = approvalForecast[i], delta = next - s.support[i];
                GUILayout.Label($"{SocietyState.Groups[i]}    {s.support[i]}% → {next}%   ({delta:+0;-0;0})",
                    delta < 0 ? danger : delta > 0 ? positive : quiet);
            }
            GUILayout.Label("Прогноз при нынешнем довольстве и снабжении. Суточные эффекты проявятся позже.", quiet);
        }

        private void DrawAssembly(ColonyRuntime game, ColonyState state)
        {
            bool civil = CivilControl(game, state);
            SocietyState s = state.society;
            string phase = s.crisisUntil > state.tick ? "Кризис · рост населения остановлен" :
                s.truceUntil > state.tick ? $"Перемирие · ещё {s.truceUntil - state.tick} такт." :
                s.strikeUntil > state.tick ? "Забастовка" : s.tension >= 30 ? "Петиции" : "Штатная работа";
            GUILayout.Label(phase, s.crisisUntil > state.tick ? danger : s.refusing > 0 ? alert : positive);
            if (!string.IsNullOrEmpty(s.notice)) GUILayout.Label(s.notice, body);
            GUILayout.Label($"Отказ от смены · {s.refusing} чел.    Темп работ · {state.WorkPercent}%", body);
            GUILayout.Label("При росте напряжённости с 30% начинаются петиции, с 55% — забастовка, с 80% — кризис. Если общая лояльность ниже 35% двое суток, забастовка начнётся и раньше.", quiet);
            int price = Mathf.Max(1, (state.population + 9) / 10);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && civil && state.tick >= s.nextTalk && state.food >= price && (s.tension >= 20 || s.refusing > 0);
            if (GUILayout.Button($"Провести собрание · {price} брик.", button))
                pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.Negotiate });
            GUI.enabled = enabled;
            string talk = s.nextTalk > state.tick ? $"Новое собрание через {s.nextTalk - state.tick} такт." :
                s.tension < 20 && s.refusing == 0 ? "Собрание доступно при напряжённости от 20% или отказе от работы." :
                state.food < price ? "Недостаточно обычных брикетов на складе." :
                "Напряжённость −30, довольство +5. Работники возвращаются на смену. Перемирие на двое суток.";
            GUILayout.Label(talk, quiet);
            GUILayout.Space(10);
            if (s.refusing > 0)
            {
                GUILayout.Label("Пропускают смену", heading);
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if (!p.Striking) continue;
                    GUILayout.Label($"{p.firstName} {p.lastName} · {p.workplace ?? p.Profession} · {p.approval}%", alert);
                }
            }
        }

        private void DrawLaws(ColonyRuntime game, ColonyState state, float width)
        {
            SocietyState s = state.society;
            bool enabled = GUI.enabled, civil = CivilControl(game, state);
            GUILayout.Label("Законы колонии", heading);
            if (game.Role == ColonyRole.Military) GUILayout.Label("Законы принимает гражданский игрок.", quiet);
            if (s.nextVote > state.tick) GUILayout.Label($"Следующее решение через {s.nextVote - state.tick} такт.", alert);
            else GUILayout.Label("Нажмите на вариант, чтобы увидеть его последствия. После принятия действует перерыв до следующего заседания.", quiet);
            for (int i = 0; i < SocietyState.Laws.Length; i++)
            {
                int law = (i + firstLaw) % SocietyState.Laws.Length;
                int active = s.Law(law);
                string[] choices = SocietyState.Options[law];
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(SocietyState.Laws[law] + " · " + choices[active], positive);
                GUILayout.Label(SocietyState.Effects[law][active], body);
                int cols = width > 495 ? 3 : width >= 300 ? 2 : 1;
                for (int j = 0; j < choices.Length; j++)
                {
                    int option = j;
                    if (j % cols == 0) GUILayout.BeginHorizontal();
                    string prefix = option == active ? "• " : lawDraft == law && lawOption == option ? "→ " : "";
                    if (GUILayout.Button(prefix + choices[option], splitButton, GUILayout.MinHeight(29f)))
                        pendingAction = () => { lawDraft = option == active ? -1 : law; lawOption = option; };
                    if (j % cols == cols - 1 || j == choices.Length - 1) GUILayout.EndHorizontal();
                }
                if (lawDraft == law && lawOption != active)
                {
                    int proposed = lawOption;
                    GUILayout.Label("Предложение · " + choices[proposed], alert);
                    GUILayout.Label(SocietyState.Effects[law][proposed], body);
                    if (law == 1)
                    {
                        int civilians = Mathf.Max(0, state.population - state.garrisonFed - state.fieldMeals);
                        int change = (proposed - 1) * (civilians / 5);
                        GUILayout.Label($"При текущем составе · {civilians + change} брик. в сутки без пайков гарнизона.", quiet);
                    }
                    DrawImpact(state, law, proposed);
                    GUILayout.BeginHorizontal();
                    GUI.enabled = enabled && civil && state.tick >= s.nextVote;
                    if (GUILayout.Button("Принять закон", button))
                        pendingAction = () =>
                        {
                            game.Send(new ColonyCommand { kind = CommandKind.ChangeLaw, targetId = law, value = proposed });
                            lawDraft = -1;
                        };
                    GUI.enabled = enabled;
                    if (GUILayout.Button("Отмена", button)) pendingAction = () => lawDraft = -1;
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndVertical();
            }
        }

        private void DrawConditions(ColonyRuntime game, ColonyState state)
        {
            SocietyState s = state.society;
            GUILayout.Label("Условия жизни", heading);
            GUILayout.Label($"Довольство за счёт законов и городских услуг · {s.lastChange:+0;-0;0} за последние сутки", body);
            GUILayout.Label($"В модулях {state.population - state.landingResidents} чел. · на корабле {state.landingResidents} чел.", quiet);
            GUILayout.Label($"Санитарное благополучие {state.city.sanitation}% · {(state.city.coldDays > 0 ? "похолодание" : "тепло")}", quiet);
            for (int k = 0; k < s.coverage.Length; k++)
            {
                int count = s.coverage[k];
                CityMeter(CityGrid.Names[k], $"{count} / {state.population}", count / (float)Mathf.Max(1, state.population),
                    ColonyMapView.ServiceColor(k));
            }
            if (GUILayout.Button("Сети", button)) pendingAction = () => OpenCity(game, 1);
        }
    }
}
