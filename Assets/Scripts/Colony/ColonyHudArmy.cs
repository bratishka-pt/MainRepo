using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private Vector2 armyScroll, planScroll;
        private static readonly string[] ArmyLines = { "Подготовка", "Питание", "Экипировка" };
        private static readonly string[,] ArmyOptions = {
            { "Местные сборы", "Общая подготовка", "Строевая выучка" },
            { "Общий котёл", "Штатный паёк", "Усиленный паёк" },
            { "Лёгкая", "Штатная", "Бронекомплекты" }
        };
        private static readonly string[] ArmyDetails = {
            "Сборы повышают шанс набора с 15 до 25% при поддержке ополчения от 80%. Выучка ускоряет движение по приказу на 10%.",
            "Общий котёл даёт +3 к духу добровольцев. Усиленный паёк даёт +5 всем за 1 дополнительный брикет на каждые 4 бойца.",
            "Лёгкая экипировка снижает накопление усталости на 10%. Броня поглощает 2 ед. урона за попадание и требует 1 стройматериал на каждые 8 бойцов в сутки."
        };

        private void DrawArmy(ColonyRuntime game, ColonyState s, Rect area)
        {
            if (game.Role == ColonyRole.Civilian) return;
            float width = Mathf.Min(510f, area.width * 0.41f);
            Rect left = new Rect(area.x, area.y, width, area.height);
            Rect right = new Rect(left.xMax + 9, area.y, area.width - width - 9, area.height);
            Fill(left, Surface);
            Fill(right, Color.Lerp(Panel, Olive, 0.04f));
            Fill(new Rect(left.x, left.y, left.width, 3f), Olive);
            Fill(new Rect(right.x, right.y, right.width, 3f), Amber);
            ArmyState a = s.army;
            int troops = s.logistics.CountService(ServiceStatus.Active);
            int nextTick = (s.tick / ColonySimulation.TicksPerDay + 1) * ColonySimulation.TicksPerDay;
            int risk = a.RiotChance(s, nextTick, a.NextMilitia);
            GUILayout.BeginArea(Inset(left, 11));
            armyScroll = GUILayout.BeginScrollView(armyScroll);
            GUILayout.Label("Устройство армии", heading);
            GUILayout.Label($"На службе · {troops}     Добровольцы · {ArmyState.Volunteers(s, false)}     В городе из них · {ArmyState.Volunteers(s, true)}", body);
            GUILayout.Label("Поддержка сегодня → завтра", quiet);
            CityMeter("Народное ополчение", $"{a.militia} → {a.NextMilitia}%", a.militia / 100f, Olive);
            CityMeter("Профессиональная армия", $"{a.Professional} → {100 - a.NextMilitia}%", a.Professional / 100f, CivilBlue);

            GUILayout.Space(6);
            GUILayout.Label("Народное ополчение", heading);
            GUILayout.Label("От 70% бойцы устают в поле на 15% медленнее. От 80% один житель может сам вступить в армию, минуя резерв. В первую очередь идут свободные жители.", body);
            GUILayout.Label("Ниже 30% добровольцы медлят 1,5 с перед приказом и теряют 40 п. п. скорости. При отходе штрафов нет.", a.militia < 30 ? alert : quiet);
            if (troops >= s.garrisonCapacity)
                GUILayout.Label("Для добровольца требуется свободное место в готовой части.", quiet);
            else if (a.NextMilitia >= 80)
                GUILayout.Label($"Шанс набора завтра при наличии кандидата · {a.planned.RecruitChance}%", positive);

            GUILayout.Space(6);
            GUILayout.Label("Профессиональная армия", heading);
            GUILayout.Label("От 70% движение по приказу быстрее на 20% за 1 дополнительный брикет на каждые 4 бойца в сутки.", body);
            GUILayout.Label("Ниже 30% скорость падает на 10%. Если в городе есть хотя бы 3 добровольца, возможен погром с разграблением склада.", a.Professional < 30 ? alert : quiet);
            GUILayout.Label($"Риск погрома завтра · {risk}%", risk > 0 ? danger : quiet);
            GUILayout.Label("Базовый риск 15%. Нехватка пайков добавляет 10 п. п., дежурства снимают 10 п. п. После погрома до следующего риска пройдёт 3 суток.", quiet);
            if (GUILayout.Button("Организовать дежурства в «Стратегии»", splitButton))
                pendingAction = () => OpenCity(game, 5);
            if (!string.IsNullOrEmpty(a.lastRiot)) GUILayout.Label(a.lastRiot, alert);
            if (!string.IsNullOrEmpty(a.lastRecruit)) GUILayout.Label(a.lastRecruit, positive);
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            GUILayout.BeginArea(Inset(right, 11));
            planScroll = GUILayout.BeginScrollView(planScroll);
            GUILayout.Label($"Решения министра обороны  ·  до смены суток {nextTick - s.tick} такт.", heading);
            GUILayout.Label($"Цель по поддержке · ополчение {a.planned.MilitiaTarget}%  /  профессионалы {100 - a.planned.MilitiaTarget}%. За сутки поддержка сдвигается к цели на 10 п. п. или меньше.", body);
            for (int line = 0; line < ArmyLines.Length; line++)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                int active = a.active.Choice(line), planned = a.planned.Choice(line);
                GUILayout.Label(ArmyLines[line] + (active == planned ? "" : "   ·   сейчас " + ArmyOptions[line, active + 1]), positive);
                GUILayout.BeginHorizontal();
                int weight = line == 0 ? 20 : 15;
                for (int option = -1; option <= 1; option++)
                {
                    string side = option == 0 ? "Без сдвига" : (option < 0 ? "Ополчение +" : "Профессионалы +") + weight;
                    string label = (option == planned ? "✓ " : "") + ArmyOptions[line, option + 1] + "\n" + side;
                    FrontierButton(game, label, option != planned, CommandKind.SetArmyPolicy, option, decisionId: line);
                }
                GUILayout.EndHorizontal();
                GUILayout.Label(ArmyDetails[line], quiet);
                GUILayout.EndVertical();
            }
            GUILayout.Label("Снабжение сверх обычных пайков", heading);
            int food = a.planned.ExtraFood(troops, a.NextMilitia);
            int materials = a.planned.Materials(troops);
            GUILayout.Label($"Завтра при текущем составе · брикеты {food} из {s.food}, стройматериалы {materials} из {s.materials} на корабле.",
                food > s.food || materials > s.materials ? alert : body);
            GUILayout.Label("Сначала едят жители и гарнизон. Если брикетов на все добавки не хватит, пищевые бонусы отключатся на сутки. Броня оплачивается отдельно.", quiet);
            GUILayout.Label($"Сегодня потрачено · брикеты {a.foodSpent}, стройматериалы {a.materialsSpent}", body);
            if (a.foodMissing) GUILayout.Label("Не хватило брикетов на добавки.", alert);
            if (a.armorMissing) GUILayout.Label("Не хватило материалов на броню.", alert);
            GUILayout.Label($"Скорость по приказу · из резерва {a.SpeedPercent}%, добровольцы {a.OrderSpeed(true)}%. Отход без поправок.", body);
            GUILayout.Label($"Накопление усталости · {a.FatiguePercent}% от нормы    Броня · {a.Armor}", body);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
