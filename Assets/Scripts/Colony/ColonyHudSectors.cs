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

        private void DrawSector(ColonyRuntime game, ColonyState state, bool military)
        {
            Rect area = military ? RightRect : LeftRect;
            bool allowed = game.Role == ColonyRole.Solo ||
                game.Role == (military ? ColonyRole.Military : ColonyRole.Civilian);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && allowed;
            Color gray = new Color(0.52f, 0.52f, 0.52f);
            Color surface = allowed ? Surface : new Color(0.18f, 0.18f, 0.18f);
            Color accent = allowed ? (military ? Amber : Green) : gray;
            Fill(area, allowed ? Panel : new Color(0.12f, 0.12f, 0.12f, 0.97f));
            Fill(new Rect(area.x, area.y, area.width, 3f), accent);
            GUI.BeginGroup(Inset(area, 7f));
            float width = area.width - 14f;
            float height = area.height - 14f;
            float block = (SummaryHeight - 4f) / 2f;
            var first = new Rect(0, 0, width, block);
            var second = new Rect(0, block + 4f, width, block);
            Fill(first, surface);
            Fill(second, surface);
            if (military)
            {
                Metric(first, "Военнослужащие", state.logistics.CountService(ServiceStatus.Active).ToString(), Ink);
                Metric(second, "Резервисты", state.logistics.CountService(ServiceStatus.Reserve).ToString(), Ink);
            }
            else
            {
                float third = width / 3f;
                bool complete = state.tick >= ColonySimulation.TicksPerDay;
                Metric(new Rect(0, 0, third, block), "Жители", state.population.ToString(), Ink);
                Metric(new Rect(third, 0, third, block), "Своб. мест",
                    Mathf.Max(0, state.housingCapacity - state.population).ToString(), Ink);
                Metric(new Rect(2 * third, 0, third, block), "Еда / сутки",
                    complete ? state.dailyBalance.ToString("+0;−0;0") : "—",
                    !complete || state.dailyBalance == 0 ? Ink : state.dailyBalance > 0 ? Green : Red);
                Metric(second, "Брикеты на складе", (state.food + state.enrichedFood).ToString(), Ink);
            }

            bool building = military ? militaryBuildOpen : civilBuildOpen;
            bool details = military ? defenseOpen : resourcesOpen;
            float y = SummaryHeight + 6f;
            if (building)
            {
                GUI.Label(new Rect(4, y + 4, width - 94, 26), "Строительство", heading);
                if (GUI.Button(new Rect(width - 86, y, 86, 32), "Закрыть", button))
                    pendingAction = () => { if (military) militaryBuildOpen = false; else civilBuildOpen = false; };
            }
            else
            {
                string caption = military ? "Обстановка и оборона" : "Ресурсы и снабжение";
                if (GUI.Button(new Rect(0, y, width, 32), (details ? "−  " : "+  ") + caption, button))
                    pendingAction = () =>
                    {
                        if (military) { defenseOpen = !defenseOpen; rightScroll = Vector2.zero; }
                        else { resourcesOpen = !resourcesOpen; leftScroll = Vector2.zero; }
                    };
            }

            y += 38f;
            if (building || details)
            {
                GUILayout.BeginArea(new Rect(0, y, width, Mathf.Max(1f, height - y)));
                Vector2 scroll = GUILayout.BeginScrollView(military ? rightScroll : leftScroll);
                if (building)
                    DrawConstruction(game, state, military);
                else if (military)
                    DrawSituation(game, state);
                else
                {
                    if (state.cityShortage > 0) GUILayout.Label(state.cityStatus, danger);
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
                const float size = 62f;
                var icon = new Rect(military ? width - size : 0f, y, size, size);
                if (GUI.Button(icon, new GUIContent("", "Строительство"), button))
                    pendingAction = () =>
                    {
                        if (military) { militaryBuildOpen = true; rightScroll = Vector2.zero; }
                        else { civilBuildOpen = true; leftScroll = Vector2.zero; }
                    };
                DrawBuildIcon(icon, military, allowed);
                if (!military && GUI.Button(new Rect(0, y + size + 6, width, 32), "Сводка населения", button))
                    pendingAction = () => OpenRoster(game, CommandKind.EnlistReserve, 0);
            }
            GUI.EndGroup();
            GUI.enabled = enabled;

            void Metric(Rect box, string label, string value, Color tone)
            {
                // Disabled GUI fades text a second time. Keep read-only figures legible.
                bool interactive = GUI.enabled;
                if (!allowed) GUI.enabled = true;
                centered.normal.textColor = allowed ? Muted : new Color(0.65f, 0.65f, 0.65f);
                GUI.Label(new Rect(box.x, box.y + 2, box.width, 20), label, centered);
                number.normal.textColor = allowed ? tone : new Color(0.74f, 0.74f, 0.74f);
                GUI.Label(new Rect(box.x, box.y + 21, box.width, 33), value, number);
                number.normal.textColor = Ink;
                centered.normal.textColor = Muted;
                GUI.enabled = interactive;
            }
        }

        // Draw at the button's native size, keeping the tool silhouettes identical on both sides.
        private static void DrawBuildIcon(Rect rect, bool military, bool allowed)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color wall = allowed ? (military ? Amber : new Color(0.58f, 0.79f, 0.97f)) : Color.gray;
            Color metal = allowed ? Ink : Color.gray;
            Color dark = new Color(0.10f, 0.12f, 0.13f);
            Color wood = allowed ? new Color(0.96f, 0.64f, 0.32f) : Color.gray;
            GUI.BeginGroup(rect);
            if (military)
            {
                Box(22, 7, 2, 17, metal);
                Box(24, 7, 13, 8, allowed ? Red : Color.gray);
                Box(7, 24, 34, 20, wall);
                for (int x = 7; x <= 31; x += 24)
                {
                    Box(x, 17, 4, 8, wall);
                    Box(x + 6, 17, 4, 8, wall);
                    Box(x, 21, 10, 23, wall);
                    Box(x + 4, 25, 2, 6, dark);
                }
                Box(20, 33, 8, 11, dark);
            }
            else
            {
                Box(10, 13, 28, 31, wall);
                Box(7, 9, 34, 4, metal);
                for (int floor = 0; floor < 3; floor++)
                    for (int col = 0; col < 3; col++)
                        Box(13 + col * 8, 16 + floor * 8, 5, 5, dark);
                Box(21, 36, 6, 8, dark);
            }
            Matrix4x4 matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(43f, new Vector2(40, 41));
            Box(36, 28, 8, 30, dark);
            Box(38, 29, 4, 27, metal);
            Box(33, 22, 14, 12, dark);
            Box(34, 23, 12, 10, metal);
            Box(38, 22, 4, 7, dark);
            GUI.matrix = matrix;
            GUIUtility.RotateAroundPivot(-43f, new Vector2(40, 41));
            Box(36, 28, 8, 30, dark);
            Box(38, 28, 4, 28, wood);
            Box(29, 24, 21, 10, dark);
            Box(31, 26, 17, 6, metal);
            GUI.matrix = matrix;
            GUI.EndGroup();

            void Box(float x, float y, float w, float h, Color color) => Fill(new Rect(x, y, w, h), color);
        }
    }
}
