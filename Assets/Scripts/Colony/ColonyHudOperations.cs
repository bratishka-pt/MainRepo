using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private int fieldPage;
        private int helpCount = 2;
        private int townIndex;

        internal void ShowOrders()
        {
            militaryBuildOpen = false;
            defenseOpen = true;
            rightScroll = Vector2.zero;
            fieldPage = cardOffset = 0;
            moreOrders = false;
        }

        internal void HideOrders()
        {
            defenseOpen = false;
            rightScroll = Vector2.zero;
        }

        private static string OrderLabel(FieldAction action) => action switch
        {
            FieldAction.Guard => "Защита",
            FieldAction.Attack => "Нападение",
            FieldAction.Patrol => "Патруль",
            FieldAction.Escort => "Сопровождать",
            FieldAction.Return => "В часть",
            FieldAction.Retreat => "Отступить",
            FieldAction.Survey => "Разведка",
            FieldAction.Collect => "За запасами",
            FieldAction.Disrupt => "Контратака",
            _ => "Идти"
        };

        private static string FieldStatus(ColonyPerson p, ColonyFighter f)
        {
            if (f == null)
            {
                if (p.ready) return "Готов";
                if (p.wound > 0) return "Нужно лечение";
                if (p.resting) return "Отдых";
                if (p.fatigue >= 85) return "Усталость";
                if (p.morale < 25) return "Низкий дух";
                if (p.job != ColonyJob.Garrison) return "Нет места в части";
                return p.insideBuildingId == 0 ? "В пути" : "Ждёт паёк";
            }
            if (f.admitted) return f.recovery > 0 ? "Лечение" : "Нужны врач и комплект";
            if (f.Current?.hesitation > 0) return $"Медлит · {f.Current.hesitation:0.0} с";
            if (f.blocked) return "Нет пути";
            if (f.fleeing && !f.Casualty) return "Отступает";
            if (f.carried) return "Эвакуация";
            if (f.medicSent) return "Помощь в пути";
            if (f.Casualty) return $"Ждёт помощи · {Mathf.CeilToInt(125f - f.exposure)} с";
            if (f.Current == null) return "На месте";
            return OrderLabel(f.Current.action) + (f.orders.Count > 1 ? $" +{f.orders.Count - 1}" : "");
        }

        private void DrawServiceRecord(ColonyRuntime game, ColonyPerson p)
        {
            ColonyFighter unit = game.State.battle.fighters.Find(f => f.id == p.id);
            GUILayout.Label($"{(p.militiaVolunteer ? "Доброволец ополчения" : "Мобилизован из резерва")} · скорость по приказу {game.State.army.OrderSpeed(p.militiaVolunteer)}%", body);
            GUILayout.Label($"{(p.squad == 0 ? "Без отряда" : "Отряд " + p.squad)} · {p.Condition} · опыт {p.experience}", body);
            GUILayout.Label($"Дух {p.morale:0}% · усталость {p.fatigue:0}% · {FieldStatus(p, unit)}", p.wound > 0 ? alert : quiet);
            if (unit != null) GUILayout.Label($"Здоровье {unit.health}% · с собой {unit.meals} брик.", body);
            if (!game.State.ended && game.Role != ColonyRole.Civilian && GUILayout.Button("Управлять бойцом", button))
                pendingAction = () => game.SelectMember(p.id);
        }

        private void DrawOperations(ColonyRuntime game, ColonyState state)
        {
            BorderState w = state.border;
            if (w.planned)
            {
                GUILayout.Label(w.Title, heading);
                GUILayout.Label(w.retreat ? "Местные возвращаются в поселение." : w.Goal, alert);
                if (!state.battle.active)
                    GUILayout.Label($"До начала · {state.nextRaidTick - state.tick} такт.   Угроза {state.raidStrength}", body);
                else if (!w.retreat)
                {
                    GUILayout.Label($"Контроль {w.progress:+0;-0;0} / 12 · цель {w.x}, {w.z}", body);
                    WorkBar((w.progress + 12f) / 24f);
                    if (w.moving) GUILayout.Label(w.met ? "Группа движется" : "Группа ждёт сопровождения", alert);
                }
            }
            else if (!state.ended)
                GUILayout.Label($"Следующее событие через {Mathf.Max(0, state.nextRaidTick - state.tick)} такт.", quiet);
            if (w.storm) GUILayout.Label("Пылевая буря. Столкновения прерываются.", danger);
            if (!string.IsNullOrEmpty(w.report) && (!w.planned || state.battle.active))
                GUILayout.Label(w.report, quiet);
            if (state.ended) return;
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && CanSend(game, state);
            if (GUILayout.Button("Отряды · B", button))
                pendingAction = game.ToggleOrders;
            if (GUILayout.Button(w.autoDefense ? "Автозащита · вкл." : "Автозащита · выкл.", button))
                Send(game, CommandKind.AutoDefense, w.autoDefense ? 0 : 1);
            GUILayout.Label("По тревоге автоматически выходят только готовые бойцы вне отрядов.", quiet);
            GUILayout.Space(8f);
            DrawRequest(game, state);
            GUI.enabled = enabled;
        }

        private void DrawDistrict(ColonyRuntime game, ColonyState state)
        {
            BorderState w = state.border;
            GUILayout.Label($"Напряжённость {w.unrest} · пыль {w.contamination} · загрязнение рек {w.riverPollution}", body);
            if (w.trading)
                GUILayout.Label($"Караван {w.tradeFrom + 1} → {w.tradeTo + 1} · еда {w.tradeFood} · руда {w.tradeOre}", quiet);
            if (w.settlements.Count == 0) { GUILayout.Label("Нет доступных поселений.", quiet); return; }
            townIndex = Mathf.Clamp(townIndex, 0, w.settlements.Count - 1);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < w.settlements.Count; i++)
                if (GUILayout.Button((i == townIndex ? "• " : "") + (i + 1), button)) townIndex = i;
            GUILayout.EndHorizontal();
            Settlement town = w.settlements[townIndex];
            GUILayout.Label($"Поселение {townIndex + 1} · {town.x}, {town.z} · радиус {town.Radius}", body);
            if (w.controlled < 0)
            {
                GUILayout.Label($"Стройка ограничена у {w.startX}, {w.startZ}. Удерживайте район 15 с вне боя.", alert);
                WorkBar(w.reclaim / 15f);
                if (GUILayout.Button("К спорному участку", button))
                    pendingAction = () => game.Order(FieldAction.Guard, 0, w.startX, w.startZ);
            }
            if (town.riverside) GUILayout.Label("Зависит от чистоты реки.", quiet);
            if (town.scoutedUntil > state.tick)
                GUILayout.Label($"Население {town.population} · производство {town.industry}\nЕда {town.food} · руда {town.ore} · враждебность {town.tension}%", quiet);
            else GUILayout.Label("Нужна разведка для оценки запасов и населения.", quiet);
            if (town.cooldown > state.tick)
                GUILayout.Label($"Вылазки будут доступны через {town.cooldown - state.tick} такт.", alert);
            bool canAct = GUI.enabled;
            GUI.enabled = canAct && game.Selection.Count > 0 && town.cooldown <= state.tick;
            Mission(FieldAction.Survey, "Открывает сведения на 12 тактов. При возвращении в часть приносит чертёж.");
            Mission(FieldAction.Collect, "Если запасов хватит, группа доставит в часть 5 брикетов и 4 стройматериала.");
            Mission(FieldAction.Disrupt, "Ослабляет следующий налёт. Враждебность поселения вырастет на 7 п. п.");
            GUI.enabled = canAct;
            void Mission(FieldAction action, string help)
            {
                if (GUILayout.Button(OrderLabel(action), button))
                    pendingAction = () => game.Order(action, townIndex);
                GUILayout.Label(help, quiet);
            }
        }

        private static string RequestName(int kind) => kind == 1 ? "Резервисты" : kind == 2 ? "Норма пайков" : "Медкомплекты";

        private void DrawRequest(ColonyRuntime game, ColonyState state)
        {
            BorderState w = state.border;
            GUILayout.Label("Запрос гражданскому управлению", heading);
            if (!string.IsNullOrEmpty(w.message)) GUILayout.Label(w.message, quiet);
            if (w.request > 0) { GUILayout.Label($"{RequestName(w.request)} · {w.requested}", alert); return; }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("−", button)) helpCount = Mathf.Max(1, helpCount - 1);
            GUILayout.Label(helpCount.ToString(), heading);
            if (GUILayout.Button("+", button)) helpCount = Mathf.Min(10, helpCount + 1);
            GUILayout.EndHorizontal();
            for (int i = 1; i <= 3; i++)
            {
                int request = i;
                if (GUILayout.Button(RequestName(request), button))
                    pendingAction = () => game.Send(new ColonyCommand { kind = CommandKind.RequestSupport,
                        value = request, targetId = helpCount });
            }
        }

        private void DrawCivilSupport(ColonyRuntime game, ColonyState state)
        {
            BorderState w = state.border;
            if (w.planned) GUILayout.Label(w.Title + " · " + w.Goal, alert);
            GUILayout.Label($"Госпитали · врачей {state.doctors} · на корабле {state.medicine} комплектов", quiet);
            if (w.request == 0) return;
            GUILayout.Label($"Запрос · {RequestName(w.request)} +{w.requested}", heading);
            if (w.request == 1)
            {
                int eligible = state.logistics.people.FindAll(ColonySimulation.Volunteer).Count;
                GUILayout.Label($"Доступно {eligible}. После мобилизации потребуется заменить до {Mathf.Max(0, w.requested - state.freeColonists)} работников.", quiet);
            }
            else GUILayout.Label(w.request == 2 ? "Изменится лимит. Носильщикам предстоит доставить еду." :
                "Каждый медкомплект расходует 1 стройматериал. Нужен врач на месте.", quiet);
            GUILayout.BeginHorizontal();
            Answer("Да", w.requested);
            if (w.requested > 1) Answer("Часть · " + w.requested / 2, w.requested / 2);
            Answer("Нет", 0);
            GUILayout.EndHorizontal();
            void Answer(string label, int amount)
            {
                int id = w.requestId;
                if (GUILayout.Button(label, button)) pendingAction = () => game.Send(new ColonyCommand
                    { kind = CommandKind.AnswerSupport, value = amount, targetId = id });
            }
        }

        private void DrawClinic(ColonyRuntime game, ColonyBuilding clinic)
        {
            ColonyState state = game.State;
            int beds = state.battle.fighters.FindAll(f => f.hospital == clinic.id).Count;
            bool doctor = state.logistics.people.Exists(p => p.job == ColonyJob.Doctor && p.insideBuildingId == clinic.id);
            GUILayout.Label($"Койки {beds}/3 · на месте {clinic.bins[(int)ColonyCargo.Medicine]}/3 · на корабле {state.medicine}", body);
            GUILayout.Label(doctor ? "Врач на месте" : "Нужен врач на месте", doctor ? positive : alert);
            if (GUILayout.Button("Подготовить комплект · 1 строймат.", button)) Send(game, CommandKind.PackMedicine);
            foreach (ColonyFighter f in state.battle.fighters)
            {
                if (f.hospital != clinic.id) continue;
                ColonyPerson p = state.logistics.people.Find(person => person.id == f.id);
                if (p != null) GUILayout.Label($"{p.firstName} {p.lastName} · {FieldStatus(p, f)}", quiet);
            }
        }
    }
}
