using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyRuntime
    {
        internal readonly HashSet<int> Selection = new HashSet<int>();
        internal bool OrdersMode { get; private set; }
        internal FieldAction OrderTool { get; private set; }
        private bool dragging;
        private Vector2 dragOrigin;

        private static bool ShiftHeld => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        private static bool CtrlHeld => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        internal void ToggleOrders()
        {
            if (OrdersMode) { StopOrders(); return; }
            if (State == null || State.ended || Role == ColonyRole.Civilian || cameraMovement.IsFreelyRotating) return;
            CancelPlacement();
            ClearSelection();
            OrdersMode = true;
            cameraMovement.GivingOrders = true;
            OrderTool = FieldAction.Move;
            hud.ShowOrders();
        }

        private void StopOrders()
        {
            OrdersMode = dragging = false;
            Selection.Clear();
            if (cameraMovement != null) cameraMovement.GivingOrders = false;
        }

        internal void SelectMember(int id)
        {
            if (!OrdersMode) ToggleOrders();
            if (!Selection.Add(id)) Selection.Remove(id);
        }

        internal void SelectSquad(int squad, bool add = false)
        {
            if (!OrdersMode) ToggleOrders();
            if (!add) Selection.Clear();
            foreach (ColonyPerson p in State.logistics.people)
                if (p.Serving && p.squad == squad) Selection.Add(p.id);
        }

        internal void SetSquad(int number)
        {
            if (Selection.Count == 0) { Status = "Выберите состав отделения."; return; }
            Send(new ColonyCommand { kind = CommandKind.SetSquad, value = number,
                personIds = new List<int>(Selection).ToArray() });
        }

        internal void ChooseOrder(FieldAction action)
        {
            if (!OrdersMode) ToggleOrders();
            if (action == FieldAction.Return || action == FieldAction.Retreat) Order(action);
            else OrderTool = action;
        }

        internal void Order(FieldAction action, int target = 0, int x = 0, int z = 0)
        {
            if (Selection.Count == 0) { Status = "Выберите бойцов на карте или в списке."; return; }
            Send(new ColonyCommand { kind = CommandKind.FieldOrder, value = (int)action, x = x, z = z,
                targetId = target, append = ShiftHeld, personIds = new List<int>(Selection).ToArray() });
        }

        private static Rect Area(Vector2 a, Vector2 b) =>
            Rect.MinMaxRect(Mathf.Min(a.x,b.x), Mathf.Min(a.y,b.y), Mathf.Max(a.x,b.x), Mathf.Max(a.y,b.y));

        private Vector3 ScreenAt(float x, float z) =>
            mapCamera.WorldToScreenPoint(map.WorldPosition(x, z) + Vector3.up * 0.62f);

        private void UpdateOrders()
        {
            if (hud.IsResearchOpen || hud.IsRosterOpen) { dragging = false; return; }
            Selection.RemoveWhere(id => !State.logistics.people.Exists(p => p.id == id && p.Serving));
            for (int n = 1; n <= 9; n++)
            {
                if (!Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha0 + n))) continue;
                if (CtrlHeld) SetSquad(n);
                else SelectSquad(n, ShiftHeld);
            }
            Vector2 pointer = Input.mousePosition;
            if (hud.IsOverPanel(pointer))
            {
                if (!Input.GetMouseButton(0)) dragging = false;
                return;
            }
            Ray ray = mapCamera.ScreenPointToRay(pointer);
            if (Input.GetMouseButtonDown(0)) { dragging = true; dragOrigin = pointer; }
            if (dragging && Input.GetMouseButtonUp(0))
            {
                dragging = false;
                if (!ShiftHeld) Selection.Clear();
                if (Vector2.Distance(pointer, dragOrigin) >= 6f)
                {
                    Rect rect = Area(pointer, dragOrigin);
                    foreach (ColonyPerson p in State.logistics.people)
                    {
                        if (!p.Serving || p.insideBuildingId > 0) continue;
                        Vector3 point = ScreenAt(p.x, p.z);
                        if (point.z > 0 && rect.Contains(point)) Selection.Add(p.id);
                    }
                }
                else
                {
                    map.Pick(ray, out int id, out int building);
                    ColonyPerson clicked = State.logistics.people.Find(p => p.id == id && p.Serving);
                    if (clicked != null)
                    {
                        if (clicked.squad > 0 && !CtrlHeld) SelectSquad(clicked.squad, true);
                        else SelectMember(clicked.id);
                    }
                    else if (building > 0)
                        foreach (ColonyPerson p in State.logistics.people)
                            if (p.Serving && p.insideBuildingId == building) Selection.Add(p.id);
                }
            }
            if (!Input.GetMouseButtonDown(1)) return;
            map.Pick(ray, out int person, out int site);
            if (OrderTool == FieldAction.Escort)
            {
                if (person <= 0) { Status = "ПКМ по жителю. Для сопровождения события нажмите «К группе»."; return; }
                Order(OrderTool, person);
                return;
            }
            ColonyBuilding b = State.buildings.Find(item => item.id == site);
            if (b != null) Order(OrderTool, 0, b.Footprint.EntranceX, b.Footprint.EntranceZ);
            else if (map.TryPickWorldPoint(ray, out Vector3 hit))
            {
                Vector2Int cell = map.CellAt(hit);
                Order(OrderTool, 0, cell.x, cell.y);
            }
        }

        internal void DrawFieldOverlay()
        {
            if (State == null || Event.current.type != EventType.Repaint) return;
            Color old = GUI.color;
            void Mark(float x, float z, string caption, Color tint)
            {
                Vector3 at = ScreenAt(x, z);
                if (at.z <= 0 || at.x < 0 || at.y < 0 || at.x > Screen.width || at.y > Screen.height) return;
                GUI.color = tint;
                float width = Mathf.Max(25f, GUI.skin.box.CalcSize(new GUIContent(caption)).x + 8f);
                GUI.Box(new Rect(at.x - width * 0.5f, Screen.height - at.y - 28, width, 22), caption);
            }
            BorderState w = State.border;
            if (w.planned) Mark(w.x, w.z, w.Title, Color.yellow);
            if (w.moving) Mark(w.travellerX, w.travellerZ, w.met ? "В пути" : "Ждёт сопровождения", Color.cyan);
            if (OrdersMode)
            {
                if (w.trading) Mark(w.tradeX, w.tradeZ, "Караван", new Color(0.86f, 0.71f, 1f));
                if (w.controlled != 0) Mark(w.startX, w.startZ, w.controlled > 0 ? "Колония" : "Местные", Color.yellow);
                for (int i = 0; i < w.settlements.Count; i++)
                    Mark(w.settlements[i].x, w.settlements[i].z, $"Поселение {i + 1}", new Color(1f, 0.7f, 0.7f));
            }
            foreach (ColonyFighter f in State.battle.fighters)
            {
                if (f.attacker || f.admitted) continue;
                if (f.Casualty) Mark(f.x, f.z, f.carried ? "В госпиталь" : "+", Color.red);
                else if (OrdersMode && Selection.Contains(f.id))
                {
                    Mark(f.x, f.z, f.blocked ? "Нет пути" : $"{f.health}%", Color.green);
                    int n = 0;
                    foreach (FieldTask task in f.orders)
                    {
                        if (task.action == FieldAction.Return || task.action == FieldAction.Retreat || task.action == FieldAction.Escort) break;
                        Mark(task.x, task.z, (++n).ToString(), Color.cyan);
                    }
                }
            }
            if (dragging)
            {
                Rect rect = Area(dragOrigin, Input.mousePosition);
                rect.y = Screen.height - rect.yMax;
                GUI.color = new Color(0.55f, 0.9f, 0.65f, 0.25f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture);
            }
            GUI.color = old;
        }
    }
}
