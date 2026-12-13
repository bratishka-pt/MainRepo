using System;
using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private CommandKind? rosterAction;
        private int rosterBuildingId;
        private Vector2 rosterScroll;
        private readonly List<ColonyPerson> rows = new List<ColonyPerson>();
        private readonly HashSet<(string, string)> fullNames = new HashSet<(string, string)>();
        private readonly HashSet<(string, string)> namesakes = new HashSet<(string, string)>();
        private readonly HashSet<int> visibleIds = new HashSet<int>();
        private readonly HashSet<int> selected = new HashSet<int>();
        private readonly HashSet<int> beforeDrag = new HashSet<int>();
        private int anchorId;
        private int dragControl;
        private bool subtractDrag;
        private const float RowHeight = 32f;

        public bool IsRosterOpen => rosterAction.HasValue;

        private void OpenRoster(ColonyRuntime game, CommandKind action, int buildingId)
        {
            game.CancelPlacement();
            if (buildingId == 0) game.ClearSelection();
            CloseRoster();
            rosterBuildingId = buildingId;
            rosterAction = action;
            rosterScroll = Vector2.zero;
        }

        internal bool CloseRoster()
        {
            if (!IsRosterOpen) return false;
            EndDrag();
            rosterAction = null;
            selected.Clear();
            rows.Clear();
            return true;
        }

        private bool RosterAvailable(ColonyRuntime game) =>
            rosterAction == CommandKind.EnlistReserve ? game.Role != ColonyRole.Military :
            game.Role != ColonyRole.Civilian && game.InspectedBuilding is { kind: BuildingKind.Outpost, IsComplete: true } unit &&
            unit.id == rosterBuildingId;

        private void DrawRoster(ColonyRuntime game)
        {
            CommandKind action = rosterAction.Value;
            bool population = action == CommandKind.EnlistReserve;
            bool reserve = action == CommandKind.Mobilize;
            string title = population ? "Сводка населения" : reserve ? "Мобилизация резерва" : "Военнослужащие";
            string caption = population ? "Перевести в резерв" : reserve ? "Мобилизировать" : "Списать";
            rows.Clear();
            visibleIds.Clear();
            fullNames.Clear();
            namesakes.Clear();
            foreach (ColonyPerson person in game.State.logistics.people)
            {
                var name = (person.lastName, person.firstName);
                if (!fullNames.Add(name)) namesakes.Add(name);
                if (population || (reserve ? person.service == ServiceStatus.Reserve : person.Serving))
                {
                    rows.Add(person);
                    visibleIds.Add(person.id);
                }
            }
            rows.Sort(ComparePeople);
            selected.IntersectWith(visibleIds);
            beforeDrag.IntersectWith(visibleIds);

            float width = Mathf.Min(554f, Screen.width - Margin * 2);
            float height = Mathf.Min(606f, Screen.height - Margin * 2);
            var area = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0, 0, 0, 0.48f));
            Frame(area);
            GUI.BeginGroup(Inset(area, 14f));
            width -= 28f;
            height -= 28f;
            GUI.Label(new Rect(0, 3, width - 95, 30), $"{title} · {rows.Count}", heading);
            if (GUI.Button(new Rect(width - 86, 0, 86, 30), "Закрыть", button))
                pendingAction = () => CloseRoster();
            GUI.Label(new Rect(0, 36, width, 24), "Ctrl + щелчок — изменить выбор   ·   Протяните мышью для выбора диапазона", quiet);

            float contentWidth = width - 18f;
            float split = contentWidth * 0.46f;
            GUI.Label(new Rect(10, 64, split - 12, 22), "Фамилия и имя", alert);
            GUI.Label(new Rect(split, 64, contentWidth - split, 22), "Профессия", alert);
            var viewport = new Rect(0, 90, width, Mathf.Max(1f, height - 164f));
            float contentHeight = Mathf.Max(viewport.height, rows.Count * RowHeight);
            rosterScroll = GUI.BeginScrollView(viewport, rosterScroll, new Rect(0, 0, contentWidth, contentHeight));
            HandleRowSelection(contentWidth, viewport.height);
            int start = Mathf.Max(0, Mathf.FloorToInt(rosterScroll.y / RowHeight));
            int end = Mathf.Min(rows.Count, Mathf.CeilToInt((rosterScroll.y + viewport.height) / RowHeight));
            for (int i = start; i < end; i++)
            {
                ColonyPerson person = rows[i];
                float y = i * RowHeight;
                bool inReserve = population && person.service != ServiceStatus.Civilian;
                bool chosen = selected.Contains(person.id);
                Color background = chosen ? new Color(0.13f, 0.41f, 0.62f) :
                    inReserve ? new Color(0.53f, 0.18f, 0.19f) : i % 2 == 0 ? Surface : Panel;
                Fill(new Rect(0, y, contentWidth, RowHeight - 1), background);
                if (chosen) Fill(new Rect(0, y, 4, RowHeight - 1), Ink);
                bool namesake = namesakes.Contains((person.lastName, person.firstName));
                string name = $"{person.lastName} {person.firstName}" + (namesake ? $" · №{person.id}" : "");
                GUI.Label(new Rect(10, y + 6, split - 12, 23), name, body);
                GUI.Label(new Rect(split, y + 6, contentWidth - split, 23), person.Profession, body);
            }
            if (rows.Count == 0)
                GUI.Label(new Rect(0, 0, contentWidth, viewport.height),
                    reserve ? "В резерве никого нет" : "Список пуст", centered);
            GUI.EndScrollView();
            int waiting = game.State.logistics.CountService(ServiceStatus.Active) - game.State.garrisonWorkers;
            string note = population ? "Красным отмечены резервисты и военнослужащие" :
                waiting > 0 ? $"Ожидают места в гарнизоне · {waiting}" :
                $"Свободных мест в гарнизоне · {game.State.garrisonCapacity - game.State.garrisonWorkers}";
            GUI.Label(new Rect(0, height - 68, width, 22), note, quiet);
            GUI.Label(new Rect(0, height - 34, width * 0.42f, 26), $"Выбрано · {selected.Count}", body);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && selected.Count > 0 && CanSend(game, game.State);
            if (GUI.Button(new Rect(width * 0.42f, height - 40, width * 0.58f, 40), caption, button))
                pendingAction = () =>
                {
                    int[] ids = new int[selected.Count];
                    selected.CopyTo(ids);
                    game.Send(new ColonyCommand { kind = action, buildingId = rosterBuildingId, personIds = ids });
                    selected.Clear();
                };
            GUI.enabled = enabled;
            GUI.EndGroup();
        }

        private static int ComparePeople(ColonyPerson a, ColonyPerson b)
        {
            int order = string.Compare(a.lastName, b.lastName, StringComparison.OrdinalIgnoreCase);
            if (order == 0) order = string.Compare(a.firstName, b.firstName, StringComparison.OrdinalIgnoreCase);
            return order != 0 ? order : a.id.CompareTo(b.id);
        }

        private void HandleRowSelection(float width, float height)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event e = Event.current;
            if (e.button != 0) return;
            Vector2 point = e.mousePosition;
            int index = Mathf.FloorToInt(point.y / RowHeight);
            if (e.type == EventType.MouseDown && GUIUtility.hotControl == 0 &&
                new Rect(0, rosterScroll.y, width, height).Contains(point) && index >= 0 && index < rows.Count)
            {
                GUIUtility.hotControl = dragControl = control;
                anchorId = rows[index].id;
                beforeDrag.Clear();
                if (e.control) beforeDrag.UnionWith(selected);
                subtractDrag = beforeDrag.Contains(anchorId);
                SelectRange(index, index);
                e.Use();
            }
            else if (dragControl != 0 && e.type == EventType.MouseDrag)
            {
                int anchor = rows.FindIndex(p => p.id == anchorId);
                if (anchor < 0) EndDrag();
                else SelectRange(anchor, Mathf.Clamp(index, 0, rows.Count - 1));
                e.Use();
            }
            else if (dragControl != 0 && (e.rawType == EventType.MouseUp || e.type == EventType.Ignore))
                EndDrag();
        }

        private void SelectRange(int first, int last)
        {
            selected.Clear();
            selected.UnionWith(beforeDrag);
            for (int i = Mathf.Min(first, last); i <= Mathf.Max(first, last); i++)
            {
                if (subtractDrag) selected.Remove(rows[i].id);
                else selected.Add(rows[i].id);
            }
        }

        private void EndDrag()
        {
            if (dragControl != 0 && GUIUtility.hotControl == dragControl) GUIUtility.hotControl = 0;
            dragControl = 0;
            beforeDrag.Clear();
        }
    }
}
