using UnityEngine;

namespace ColonyPrototype
{
    public sealed class ColonyHud
    {
        private const float Margin = 8f;
        private const float PanelWidth = 378f;
        private static readonly string[] SectorNames = { "Север", "Восток", "Запад" };

        private Vector2 scrollPosition;
        private string address = "127.0.0.1";
        private string portText = "7777";
        private GUIStyle titleStyle;
        private GUIStyle bodyStyle;

        private static Rect PanelRect => new Rect(
            Margin, Margin,
            Mathf.Clamp(Screen.width - 2f * Margin, 0f, PanelWidth),
            Mathf.Max(0f, Screen.height - 2f * Margin));

        public bool IsOverPanel(Vector2 pointer)
        {
            return PanelRect.Contains(new Vector2(pointer.x, Screen.height - pointer.y));
        }

        public void Draw(ColonyRuntime game)
        {
            if (titleStyle == null)
            {
                titleStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = 15 };
                bodyStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
            }

            GUILayout.BeginArea(PanelRect, GUI.skin.box);
            scrollPosition = GUILayout.BeginScrollView(scrollPosition);

            ColonyState state = game.State;
            if (!game.IsInGame || state == null)
                DrawSession(game);
            else
                DrawColony(game, state);

            GUILayout.EndScrollView();
            DrawMessage(game.Status);
            GUILayout.EndArea();
        }

        private void DrawSession(ColonyRuntime game)
        {
            GUILayout.Label("Колония", titleStyle);
            if (game.IsInGame)
            {
                GUILayout.Label("Ожидание состояния колонии…", bodyStyle);
                if (GUILayout.Button("Выйти в меню"))
                    game.Leave();
                return;
            }

            if (GUILayout.Button("Играть одному"))
                game.StartSolo();

            GUILayout.Space(8);
            GUILayout.Label("Игра по локальной сети", titleStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Адрес хоста", GUILayout.Width(90));
            address = GUILayout.TextField(address, 64);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт", GUILayout.Width(90));
            portText = GUILayout.TextField(portText, 5);
            GUILayout.EndHorizontal();

            bool validPort = int.TryParse(portText, out int port) && port > 0 && port <= 65535;
            bool controlsEnabled = GUI.enabled;
            GUI.enabled = controlsEnabled && validPort;
            if (GUILayout.Button("Создать сессию · гражданский"))
                game.StartHost(port);
            GUI.enabled = controlsEnabled && validPort && !string.IsNullOrWhiteSpace(address);
            if (GUILayout.Button("Подключиться · военный"))
                game.Join(address.Trim(), port);
            GUI.enabled = controlsEnabled;

            if (!validPort)
                GUILayout.Label("Укажите порт от 1 до 65535.", bodyStyle);
        }

        private void DrawColony(ColonyRuntime game, ColonyState state)
        {
            string role = game.Role == ColonyRole.Solo ? "Соло" :
                game.Role == ColonyRole.Civilian ? "Гражданский · хост" : "Военный";
            GUILayout.Label(role, titleStyle);
            if (game.Role != ColonyRole.Solo)
                GUILayout.Label(game.IsConnected ? "LAN · связь установлена" : "LAN · ожидание соединения");

            bool controlsEnabled = GUI.enabled;
            bool canSend = controlsEnabled && (game.Role != ColonyRole.Military || game.IsConnected);
            float resumeLockedSeconds = game.ResumeLockedSeconds;
            GUILayout.BeginHorizontal();
            GUILayout.Label(state.paused ? $"Пауза · такт {state.tick}" : $"Такт {state.tick}");
            GUI.enabled = canSend && !state.ended && resumeLockedSeconds <= 0f;
            if (GUILayout.Button(state.paused ? "Продолжить" : "Пауза"))
                Send(game, CommandKind.TogglePause);
            GUI.enabled = controlsEnabled;
            if (GUILayout.Button("В меню"))
                game.Leave();
            GUILayout.EndHorizontal();
            if (resumeLockedSeconds > 0f)
                GUILayout.Label($"Снять паузу хоста можно через {Mathf.CeilToInt(resumeLockedSeconds)} с.", bodyStyle);

            if (state.ended)
                GUILayout.Label(state.won ? "Колония выстояла" : "Колония пала", titleStyle);
            else if (state.nextRaidTick > state.tick)
                GUILayout.Label($"Налёт через {state.nextRaidTick - state.tick} такт. · {SectorName(state.incomingSector)} · угроза {state.raidStrength}");
            GUILayout.Label($"Отбито налётов {state.raidsSurvived} · прорывов {state.raidBreaches}");

            GUILayout.Space(4);
            GUILayout.Label($"Жители {state.population}/{state.housingCapacity} · свободно {state.freeColonists}");
            GUILayout.Label($"Ферма {state.farmWorkers}/{state.farmCapacity} · гарнизон {state.garrisonWorkers}/{state.garrisonCapacity} · носильщик {state.courierWorkers}");
            GUILayout.Label($"Еда · фермы {state.farmStock} · склад {state.food} · блокпосты {state.garrisonStock}");
            GUILayout.Label($"Собрано за такт {state.foodProduced}");
            GUILayout.Label($"Накормлено за такт · город {state.cityFed} · гарнизон {state.garrisonFed}");
            GUILayout.Label($"Дислокация гарнизона · {SectorName(state.protectedSector)}");
            DrawMessage(state.logistics.courierStatus);
            DrawMessage(state.farmStatus);
            DrawMessage(state.cityStatus);
            DrawMessage(state.garrisonStatus);
            DrawMessage(state.eventText);

            if (!state.ended)
            {
                GUI.enabled = canSend;
                if (game.Role != ColonyRole.Military)
                    DrawCivilian(game, state);
                if (game.Role != ColonyRole.Civilian)
                    DrawMilitary(game, state);
                GUI.enabled = controlsEnabled;
            }
        }

        private void DrawCivilian(ColonyRuntime game, ColonyState state)
        {
            GUILayout.Space(8);
            GUILayout.Label("Строительство и снабжение", titleStyle);
            GUILayout.BeginHorizontal();
            DrawBuildingButton(game, BuildingKind.Housing, "Жильё");
            DrawBuildingButton(game, BuildingKind.Farm, "Ферма");
            DrawBuildingButton(game, BuildingKind.Outpost, "Блокпост");
            GUILayout.EndHorizontal();

            if (game.IsPlacing)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Выберите клетку на карте.", bodyStyle);
                if (GUILayout.Button("Отмена", GUILayout.Width(70)))
                    game.CancelPlacement();
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Колонисты распределяются автоматически. Синий тайл — корабль и склад.", bodyStyle);
            DrawAdjustment(game, $"Лимит пайков городу · {state.cityRations}", CommandKind.CityRations,
                state.cityRations > 0, state.cityRations < ColonySimulation.MaxRations);
            DrawAdjustment(game, $"Лимит пайков гарнизону · {state.garrisonRationLimit}", CommandKind.GarrisonRations,
                state.garrisonRationLimit > 0, state.garrisonRationLimit < ColonySimulation.MaxRations);
        }

        private void DrawMilitary(ColonyRuntime game, ColonyState state)
        {
            GUILayout.Space(8);
            GUILayout.Label("Оборона", titleStyle);
            GUILayout.BeginHorizontal();
            for (int sector = 0; sector < SectorNames.Length; sector++)
            {
                if (GUILayout.Button(SectorNames[sector]))
                    Send(game, CommandKind.Guard, sector);
            }
            if (GUILayout.Button("Резерв"))
                Send(game, CommandKind.Guard, SectorNames.Length);
            GUILayout.EndHorizontal();

            GUILayout.Label("Укрепить сектор");
            GUILayout.BeginHorizontal();
            for (int sector = 0; sector < SectorNames.Length; sector++)
            {
                int level = state.fortifications[sector];
                if (GUILayout.Button($"{SectorNames[sector]} ({level})"))
                    Send(game, CommandKind.Fortify, sector);
            }
            GUILayout.EndHorizontal();

            bool sortieActive = state.sortieEndsAt > state.tick;
            if (sortieActive)
                GUILayout.Label($"Группа вернётся через {state.sortieEndsAt - state.tick} такт.");

            bool controlsEnabled = GUI.enabled;
            GUI.enabled = controlsEnabled && !sortieActive;
            if (GUILayout.Button("Контратаковать"))
                Send(game, CommandKind.Counterattack);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Разведка · чертежи"))
                Send(game, CommandKind.Recon, 0);
            if (GUILayout.Button("Разведка · припасы"))
                Send(game, CommandKind.Recon, 1);
            GUILayout.EndHorizontal();
            GUI.enabled = controlsEnabled;

            GUILayout.Label(state.technologyUnlocked ? "Изучена технология укреплений" : $"Чертежи {state.blueprints}");
        }

        private static void DrawBuildingButton(ColonyRuntime game, BuildingKind kind, string label)
        {
            bool selected = game.IsPlacing && game.SelectedBuilding == kind;
            if (GUILayout.Button(selected ? $"[{label}]" : label))
                game.SelectBuilding(kind);
        }

        private static void DrawAdjustment(ColonyRuntime game, string label, CommandKind kind, bool canReduce, bool canIncrease)
        {
            bool controlsEnabled = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label);
            GUI.enabled = controlsEnabled && canReduce;
            if (GUILayout.Button("−", GUILayout.Width(32)))
                Send(game, kind, -1);
            GUI.enabled = controlsEnabled && canIncrease;
            if (GUILayout.Button("+", GUILayout.Width(32)))
                Send(game, kind, 1);
            GUI.enabled = controlsEnabled;
            GUILayout.EndHorizontal();
        }

        private void DrawMessage(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                GUILayout.Label(message, bodyStyle);
        }

        private static string SectorName(int sector)
        {
            return sector >= 0 && sector < SectorNames.Length ? SectorNames[sector] : "Резерв";
        }

        private static void Send(ColonyRuntime game, CommandKind kind, int value = 0)
        {
            game.Send(new ColonyCommand { kind = kind, value = value });
        }
    }
}
