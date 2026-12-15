using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private int networkKind;
        private int removeCandidate;
        private int lawDraft = -1, lawOption;
        private bool layBuried;
        private bool showCustomers;

        private static bool CivilControl(ColonyRuntime game, ColonyState state) =>
            game.Role != ColonyRole.Military && CanSend(game, state);

        private void CityMeter(string label, string value, float fraction, Color tone)
        {
            Rect area = GUILayoutUtility.GetRect(0f, 35f, GUILayout.ExpandWidth(true));
            float valueWidth = Mathf.Min(94, area.width * 0.4f);
            GUI.Label(new Rect(area.x, area.y, area.width - valueWidth, 24), label, body);
            GUI.Label(new Rect(area.xMax - valueWidth, area.y, valueWidth, 24), value, actionText);
            Rect bar = new Rect(area.x, area.yMax - 8, area.width, 4);
            Fill(bar, Panel);
            Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(fraction), bar.height), tone);
        }

        private void PickNetwork(int type)
        {
            networkKind = type;
            networkScroll = Vector2.zero;
            layBuried = false;
            removeCandidate = 0;
            showCustomers = false;
        }

        private void DrawNetworks(ColonyRuntime game, ColonyState state, Rect area)
        {
            CityState city = state.city;
            float width = Mathf.Clamp(area.width * 0.32f, 198, 342);
            var menu = new Rect(area.x, area.y, width, area.height);
            var panel = new Rect(menu.xMax + 9, area.y, area.width - width - 9, area.height);
            Fill(menu, Surface);
            GUILayout.BeginArea(Inset(menu, 9));
            networkList = GUILayout.BeginScrollView(networkList);
            GUILayout.Label("Инфраструктура", heading);
            GUILayout.Label("Обслуживается / требуется", quiet);
            for (int i = 0; i < CityGrid.Names.Length; i++)
            {
                int type = i;
                bool selected = type == networkKind;
                Color tone = ColonyMapView.ServiceColor(i);
                Rect row = GUILayoutUtility.GetRect(0f, 43f, GUILayout.ExpandWidth(true));
                Rect box = new Rect(row.x, row.y + 2, row.width, row.height - 4);
                Fill(box, Color.Lerp(Panel, tone, selected ? 0.28f : box.Contains(Event.current.mousePosition) ? 0.16f : 0.025f));
                Fill(new Rect(box.x, box.y, selected ? 5 : 3, box.height), tone);
                GUI.Label(new Rect(box.x + 10, box.y, box.width - 74, box.height), CityGrid.Names[i], body);
                bool unlocked = state.HasResearch(CityGrid.Tech[i]);
                string ratio = unlocked ? $"{city.served[i]} / {city.needs[i]}" : "Закрыто";
                GUI.Label(new Rect(box.xMax - 61, box.y, 59, box.height), ratio,
                    !unlocked ? quiet : city.served[i] < city.needs[i] ? alert : positive);
                if (GUI.Button(box, GUIContent.none, GUIStyle.none))
                    pendingAction = () => PickNetwork(type);
            }
            GUILayout.Space(10);
            GUILayout.Label($"Техники на месте · {city.crew}     Линии · {city.lines.Count}", body);
            GUILayout.Label($"На складе · {state.materials} строймат.   /   {state.metal} металла", quiet);
            GUILayout.Label($"За сутки на ремонт · {city.maintenance} строймат.", quiet);
            if (city.repairsDue > 0) GUILayout.Label($"Ждут ремонта · {city.repairsDue}", danger);
            if (city.crew == 0) GUILayout.Label("Монтаж требует работника в мастерской, на ветроустановке или городской станции.", alert);
            if (game.NetworkLayer >= 0 && GUILayout.Button("Показать все наземные сети", splitButton))
                pendingAction = () => { game.SetLayer(-1); CloseResearch(); };
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            int k = networkKind;
            ServiceKind kind = (ServiceKind)k;
            bool route = CityGrid.Vehicle(kind);
            bool civil = CivilControl(game, state);
            bool ready = state.HasResearch(CityGrid.Tech[k]);
            Color color = ColonyMapView.ServiceColor(k);
            Fill(panel, Color.Lerp(Panel, color, 0.045f));
            Fill(new Rect(panel.x, panel.y, panel.width, 3f), color);
            GUILayout.BeginArea(Inset(panel, 12));
            networkScroll = GUILayout.BeginScrollView(networkScroll);
            GUILayout.BeginHorizontal();
            GUILayout.Label(CityGrid.Names[k], heading);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(game.NetworkLayer == k ? "Скрыть слой" : "На карте", splitButton))
                pendingAction = () => { game.SetLayer(game.NetworkLayer == k ? -1 : k); CloseResearch(); };
            GUILayout.EndHorizontal();
            GUILayout.Label(CityGrid.Help[k], body);
            CityMeter(route ? "Линий на ходу" : "Подключено потребителей", $"{city.served[k]} / {city.needs[k]}",
                city.served[k] / (float)Mathf.Max(1, city.needs[k]), color);
            GUILayout.Label(route ? $"Доступно машин · {city.output[k]}    Мест в машине · {CityGrid.Capacity(kind)}"
                : $"Мощность источников · {city.output[k]}    Пропускная способность участка · {CityGrid.Capacity(kind)}", quiet);
            if (kind == ServiceKind.Water)
                GUILayout.Label($"Подано за такт · {city.deliveredWater} ед.    Загрязнение рек · {state.border.riverPollution}", body);
            if (kind == ServiceKind.Sewer)
                GUILayout.Label($"Накоплено стоков · {city.effluent}    Очищено за такт · {city.treated}", body);
            if (kind == ServiceKind.Refuse)
                GUILayout.Label($"Мусор · {city.refuse}    Отсортировано за такт · {city.sorted}    Вторсырьё · {city.secondary}/8    Получено строймат. · {city.recycled}", body);
            if (kind == ServiceKind.Refuse && !state.HasResearch(ResearchKind.Electrification))
                GUILayout.Label("До электрификации жители сами убирают излишки мусора. После неё с 12 ед. мусора в доме ухудшаются санитарные условия.", quiet);
            if (kind == ServiceKind.Heat) GUILayout.Label(city.coldDays > 0 ? "Похолодание. Нужен обогрев жилья." : "Сейчас тепло.", body);

            if (!ready)
            {
                ResearchKind tech = CityGrid.Tech[k];
                if (GUILayout.Button("К проекту «" + ColonyDevelopment.GetResearch(tech).Name + "»", button))
                    pendingAction = () => OpenCity(game, 0, tech);
            }
            else if (civil)
            {
                GUILayout.Space(6);
                if (CityGrid.CanBury(kind))
                {
                    bool canBury = state.HasResearch(ResearchKind.Distribution);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(layBuried ? "Над землёй" : "• Над землёй", splitButton))
                        pendingAction = () => layBuried = false;
                    if (GUILayout.Button(!canBury ? "Чертёж подземной сети" : layBuried ? "• Под землёй" : "Под землёй", splitButton))
                        pendingAction = () => { if (canBury) layBuried = true; else OpenCity(game, 0, ResearchKind.Distribution); };
                    GUILayout.EndHorizontal();
                    GUILayout.Label(layBuried && canBury ? "Траншея 30 см. Перед оплатой увидите риск пыли и стоимость."
                        : "Опоры без выемки грунта. Доплата за участок · 1 стройматериал.", quiet);
                }
                bool buried = layBuried && CityGrid.CanBury(kind) && state.HasResearch(ResearchKind.Distribution);
                if (GUILayout.Button(route ? "Разметить маршрут на карте" : "Проложить линию на карте", button))
                    pendingAction = () => game.BeginLink(k, buried);
                GUILayout.Label("ЛКМ по двум зданиям, затем Enter. Максимальная длина участка · 72 клетки. Через узел или другое здание можно продолжить сеть.", quiet);
                GUILayout.BeginHorizontal();
                BuildStation(CityGrid.Sources[k]);
                if (state.HasResearch(ResearchKind.Distribution)) BuildStation(BuildingKind.Junction);
                GUILayout.EndHorizontal();
            }
            else if (game.Role == ColonyRole.Military) GUILayout.Label("Прокладкой и обслуживанием управляет гражданский игрок.", quiet);

            GUILayout.Space(9);
            GUILayout.Label("Станции", heading);
            int sources = 0;
            foreach (ColonyBuilding b in state.buildings)
            {
                if (b.kind != CityGrid.Sources[k]) continue;
                sources++;
                string issue = SourceIssue(b);
                GUILayout.Label(ColonyDevelopment.GetBuilding(b.kind).Name + " №" + b.id + " · " + (issue ?? "Работает"),
                    issue == null ? positive : alert);
            }
            if (sources == 0)
                GUILayout.Label("Постройте здание «" + ColonyDevelopment.GetBuilding(CityGrid.Sources[k]).Name + "».", quiet);
            if (kind != ServiceKind.Power && (sources == 0 || city.output[k] == 0))
            {
                if (GUILayout.Button(state.HasResearch(ResearchKind.Electrification) ? "Перейти к электросети" : "К проекту электрификации", splitButton))
                    pendingAction = () => { if (state.HasResearch(ResearchKind.Electrification)) PickNetwork(0);
                        else OpenCity(game, 0, ResearchKind.Electrification); };
            }

            GUILayout.Space(9);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(showCustomers ? "Участки" : "• Участки", button)) pendingAction = () => showCustomers = false;
            if (GUILayout.Button(showCustomers ? "• Здания" : "Здания", button)) pendingAction = () => showCustomers = true;
            GUILayout.EndHorizontal();
            if (showCustomers)
            {
                GUILayout.Label("Приоритет даёт зданию первое место при распределении мощности. Далее следуют станции, госпитали, прочие предприятия и жильё. В каждой группе первыми обслуживаются более ранние постройки.", quiet);
                Customer(city.ship);
                foreach (ColonyBuilding b in state.buildings) if (b.IsComplete && b.kind != BuildingKind.Road) Customer(b);
            }
            else
            {
                bool empty = true;
                foreach (CityLine line in city.lines)
                {
                    if (line.kind != kind) continue;
                    empty = false;
                    DrawLineRow(game, state, line, civil);
                }
                if (empty) GUILayout.Label("В этой сети ещё нет линий.", quiet);
                GUILayout.Label("При полном износе автообслуживание расходует 1 стройматериал. Без техника или материала участок отключится. Отключённые линии не изнашиваются.", quiet);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            void BuildStation(BuildingKind building)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(building);
                if (!ColonyDevelopment.BuildingUnlocked(state, plan)) return;
                int price = ColonyDevelopment.BrickPrice(state, building);
                if (GUILayout.Button(plan.Name + "\n" + BuildCost(price, plan.Materials, plan.Metal), splitButton))
                    pendingAction = () => { CloseResearch(); game.SelectBuilding(building); };
            }
            void Customer(ColonyBuilding b)
            {
                int bit = 1 << k;
                bool consumes = (b.demandMask & bit) != 0;
                bool linked = (b.connectionMask & bit) != 0;
                if (!consumes && !linked && !route && b.kind != BuildingKind.Junction && b.kind != CityGrid.Sources[k]) return;
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(CityGrid.Name(state, b.id) + (b.priority ? "  ·  приоритет" : ""), body);
                string reason = !linked ? "Нет линии" : !consumes ? "Подключено" : b.Served(kind) ? "Обслуживается" :
                    city.output[k] == 0 ? "Нет работающего источника" : "Проверьте маршрут и свободную мощность";
                GUILayout.Label(reason, consumes && !b.Served(kind) ? alert : quiet);
                if (civil)
                {
                    GUILayout.BeginHorizontal();
                    if (ready && GUILayout.Button("Начать отсюда", splitButton))
                        pendingAction = () => game.BeginLink(k, layBuried && CityGrid.CanBury(kind) &&
                            state.HasResearch(ResearchKind.Distribution), b.id);
                    if (consumes) PriorityButton(game, b);
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndVertical();
            }
        }

        private static string SourceIssue(ColonyBuilding b)
        {
            if (!b.IsComplete) return "Идёт строительство";
            if (b.industryWorkersPresent == 0) return b.assignedWorkers == 0 ? "Нужен работник" : "Работник не на смене";
            if (b.kind == BuildingKind.WindGenerator) return null;
            if (!b.Served(ServiceKind.Power)) return "Нет электричества";
            if (b.kind == BuildingKind.HeatingPlant && !b.Served(ServiceKind.Water)) return "Нет воды";
            return null;
        }

        private void PriorityButton(ColonyRuntime game, ColonyBuilding b)
        {
            if (GUILayout.Button(b.priority ? "Снять приоритет" : "Дать приоритет", splitButton))
                pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.SetPriority,
                    buildingId = b.id, value = b.priority ? 0 : 1 });
        }

        private void DrawLineRow(ColonyRuntime game, ColonyState state, CityLine line, bool civil)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label($"№{line.id}   {CityGrid.Name(state, line.from)}  ↔  {CityGrid.Name(state, line.to)}", body);
            string position = line.buried ? "Под землёй" : line.Vehicle || line.kind == ServiceKind.Refuse ? "Дорога" : "На опорах";
            string status = line.fault == LineFault.Installing && state.city.crew == 0 ? "Ждёт техника" : line.Status;
            GUILayout.Label($"{position} · {line.Length} кл. · {status} · износ {line.wear}%", line.Running ? quiet : alert);
            if (civil)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(line.disabled ? "Включить" : "Отключить", splitButton))
                    pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.SwitchLine, targetId = line.id, value = line.disabled ? 0 : 1 });
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && line.wear > 0 && state.materials > 0 && state.city.crew > 0;
                if (GUILayout.Button("Ремонт · 1", splitButton))
                    pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.MaintainLine, targetId = line.id });
                GUI.enabled = enabled;
                if (GUILayout.Button(removeCandidate == line.id ? "Отмена" : "Демонтаж", splitButton))
                    pendingAction = () => removeCandidate = removeCandidate == line.id ? 0 : line.id;
                GUILayout.EndHorizontal();
                if (removeCandidate == line.id)
                {
                    GUILayout.Label(line.started ? "Монтаж начался. Материалы не вернутся." :
                        $"На склад вернётся {line.cost} строймат.", alert);
                    if (GUILayout.Button("Подтвердить демонтаж", splitButton))
                        pendingAction = () => { removeCandidate = 0; game.Send(new ColonyCommand { kind = CommandKind.RemoveLine,
                            targetId = line.id, quotedCost = line.started ? 0 : line.cost }); };
                }
            }
            GUILayout.EndVertical();
        }

        private void SiteServices(ColonyRuntime game, ColonyBuilding site)
        {
            int mask = site.demandMask | site.connectionMask;
            if (site.kind == BuildingKind.Junction) GUILayout.Label("Перевалочный узел. Продолжите линию того же типа от входа.", quiet);
            if (CityGrid.Plant(site.kind))
            {
                string reason = SourceIssue(site);
                GUILayout.Label(reason ?? "Станция работает", reason == null ? positive : alert);
                int type = System.Array.IndexOf(CityGrid.Sources, site.kind);
                if (type >= 0) GUILayout.Label(CityGrid.Help[type], quiet);
            }
            if (site.refuse > 0 || site.effluent > 0)
                GUILayout.Label($"Мусор {site.refuse} · стоки {site.effluent}", site.refuse >= 12 || site.effluent >= 6 ? danger : quiet);
            if (mask == 0 && !CityGrid.Plant(site.kind) && site.kind != BuildingKind.Junction && site.kind != BuildingKind.WindGenerator) return;
            int missing = -1;
            string yes = "", no = "";
            for (int i = 0; i < 9; i++)
            {
                int bit = 1 << i;
                if ((mask & bit) == 0 || !game.State.HasResearch(CityGrid.Tech[i])) continue;
                if ((site.demandMask & bit) != 0 && (site.services & bit) == 0)
                {
                    if (missing < 0) missing = i;
                    no += (no.Length == 0 ? "" : ", ") + CityGrid.Names[i];
                }
                else yes += (yes.Length == 0 ? "" : ", ") + CityGrid.Names[i];
            }
            if (yes.Length > 0) GUILayout.Label("Подключено · " + yes, positive);
            if (no.Length > 0) GUILayout.Label("Нет подачи · " + no, alert);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Сети", splitButton))
                pendingAction = () => { PickNetwork(missing >= 0 ? missing : Mathf.Max(0, System.Array.IndexOf(CityGrid.Sources, site.kind)));
                    OpenCity(game, 1); };
            if (site.demandMask != 0 && CivilControl(game, game.State)) PriorityButton(game, site);
            GUILayout.EndHorizontal();
        }

        private void LinkFooter(ColonyRuntime game, ColonyState state, Rect area)
        {
            LineQuote q = game.Quote;
            float controls = Mathf.Min(area.width * 0.35f, 245);
            Rect text = new Rect(area.x + 9, area.y + 3, area.width - controls - 18, area.height - 6);
            string title = CityGrid.Names[game.LinkKind] + (game.Burial ? " · под землёй" : "");
            string hint = game.LinkFrom == 0 ? "ЛКМ по первому зданию или кораблю" :
                CityGrid.Name(state, game.LinkFrom) + " · выберите второе здание. Повторный клик по первому сбрасывает выбор.";
            if (q?.line != null)
            {
                title += $" · {q.line.Length} кл. · {q.line.cost} строймат. · {Mathf.CeilToInt(q.line.work)} с при 100%";
                hint = q.breaks > 0 ? $"Вскрытие корки · {q.breaks} кл. При монтаже поднимется пыль." :
                    "Корка останется целой. Enter подтверждает, ЛКМ меняет конечную точку.";
            }
            if (q?.line != null)
                title += $" · {CityGrid.Name(state, game.LinkFrom)} → {CityGrid.Name(state, game.LinkTo)}";
            if (!string.IsNullOrEmpty(game.Status) || q?.error != null)
                hint = (q?.breaks > 0 ? $"Вскрытие корки · {q.breaks} кл. " : "") + (q?.error ?? game.Status);
            GUI.Label(text, title + "\n" + hint, q?.error != null || q?.breaks > 0 ? alert : body);
            bool old = GUI.enabled;
            GUI.enabled = old && q?.line != null && q.error == null && CivilControl(game, state);
            if (GUI.Button(new Rect(area.xMax - controls, area.y + 10, controls * 0.57f - 3, 37f),
                q?.breaks > 0 ? "Вскрыть грунт" : "Проложить", splitButton)) pendingAction = game.ConfirmLink;
            GUI.enabled = old;
            if (GUI.Button(new Rect(area.xMax - controls * 0.43f, area.y + 10, controls * 0.43f - 6, 37f), "Esc · Выход", splitButton))
                pendingAction = game.CancelPlacement;
        }

        private void DrawSociety(ColonyRuntime game, ColonyState state, Rect area)
        {
            SocietyState s = state.society;
            bool civil = CivilControl(game, state);
            float width = Mathf.Clamp(area.width * 0.43f, 228f, 504f);
            Rect opinions = new Rect(area.x, area.y, width, area.height);
            Rect laws = new Rect(opinions.xMax + 10, area.y, area.width - width - 10, area.height);
            Fill(opinions, Surface);
            Fill(laws, Color.Lerp(Panel, CivilBlue, 0.05f));
            GUILayout.BeginArea(Inset(opinions, 12));
            factionScroll = GUILayout.BeginScrollView(factionScroll);
            GUILayout.Label("Настроения колонии", heading);
            CityMeter("Довольство", state.satisfaction + "%", state.satisfaction / 100f, Green);
            CityMeter("Поддержка совета", s.approval + "%", s.approval / 100f, CivilBlue);
            CityMeter("Напряжённость", s.tension + "%", s.tension / 100f, s.tension >= 55 ? Red : Amber);
            string phase = s.crisisUntil > state.tick ? "Кризис · рост населения остановлен" :
                s.truceUntil > state.tick ? $"Перемирие · ещё {s.truceUntil - state.tick} такт." :
                s.strikeUntil > state.tick ? "Забастовка" : s.tension >= 30 ? "Петиции" : "Штатная работа";
            GUILayout.Label(phase, s.crisisUntil > state.tick ? danger : s.refusing > 0 ? alert : positive);
            if (!string.IsNullOrEmpty(s.notice)) GUILayout.Label(s.notice, body);
            GUILayout.Label($"Отказ от смены · {s.refusing} чел.    Темп работ · {state.WorkPercent}%", body);
            GUILayout.Label("Петиции от 30%. Забастовка от 55% или после двух суток с поддержкой ниже 35%. Кризис от 80%.", quiet);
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
            GUILayout.Label("Общественные группы", heading);
            for (int i = 0; i < SocietyState.Groups.Length; i++)
            {
                int n = s.people[i];
                GUILayout.BeginVertical(GUI.skin.box);
                CityMeter(SocietyState.Groups[i], n == 0 ? "—" : $"{n} чел. · {s.support[i]}%",
                    s.support[i] / 100f, s.support[i] < 35 ? Red : s.support[i] < 55 ? Amber : Green);
                GUILayout.Label(SocietyState.Wishes[i], quiet);
                GUILayout.EndVertical();
            }
            if (s.refusing > 0)
            {
                GUILayout.Label("Пропускают смену", heading);
                foreach (ColonyPerson p in state.logistics.people)
                {
                    if (!p.Striking) continue;
                    GUILayout.Label($"{p.firstName} {p.lastName} · {p.workplace ?? p.Profession} · {p.approval}%", alert);
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            GUILayout.BeginArea(Inset(laws, 12));
            politicsScroll = GUILayout.BeginScrollView(politicsScroll);
            GUILayout.Label("Законы колонии", heading);
            if (game.Role == ColonyRole.Military) GUILayout.Label("Законы принимает гражданский игрок.", quiet);
            if (s.nextVote > state.tick) GUILayout.Label($"Следующее решение через {s.nextVote - state.tick} такт.", alert);
            else GUILayout.Label("Нажмите на вариант, чтобы увидеть его последствия. После принятия действует перерыв до следующего заседания.", quiet);
            for (int i = 0; i < SocietyState.Laws.Length; i++)
            {
                int law = i;
                int active = s.Law(law);
                string[] choices = SocietyState.Options[law];
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(SocietyState.Laws[law] + " · " + choices[active], positive);
                GUILayout.Label(SocietyState.Effects[law][active], body);
                int cols = laws.width > 495 ? 3 : laws.width >= 300 ? 2 : 1;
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
            GUILayout.Space(8);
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
            if (GUILayout.Button("Управление сетями", button)) pendingAction = () => OpenCity(game, 1);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
