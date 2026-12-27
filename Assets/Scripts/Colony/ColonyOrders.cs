using System.Collections.Generic;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed partial class ColonyRuntime
    {
        internal readonly HashSet<int> Selection = new HashSet<int>();
        internal bool OrdersMode { get; private set; }
        internal FieldAction OrderTool { get; private set; }
        private bool dragging, placingLine;
        private Vector2 dragOrigin, lineOrigin;
        private Vector2Int lineStart, lineEnd;
        private bool lineValid;
        private GUIStyle unitLabel;
        private readonly Dictionary<int, int> occupants = new Dictionary<int, int>();
        private readonly Dictionary<int, int> pickedInside = new Dictionary<int, int>();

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
            OrderTool = FieldAction.Guard;
            Status = "";
            hud.ShowOrders();
        }

        private void StopOrders()
        {
            if (OrdersMode) hud.HideOrders();
            OrdersMode = dragging = placingLine = false;
            Selection.Clear();
            if (cameraMovement != null) cameraMovement.GivingOrders = false;
        }

        internal void ClearTroops()
        {
            Selection.Clear();
            Status = "";
        }

        internal void SelectMember(int id)
        {
            if (!OrdersMode) ToggleOrders();
            if (!OrdersMode || !State.logistics.people.Exists(p => p.id == id && p.Serving)) return;
            Status = "";
            if (!Selection.Add(id)) Selection.Remove(id);
        }

        private void PickUnit(ColonyPerson p)
        {
            if (p.squad > 0 && !CtrlHeld) SelectSquad(p.squad, true);
            else SelectMember(p.id);
        }

        internal void SelectSquad(int squad, bool add = false)
        {
            if (!OrdersMode) ToggleOrders();
            if (!OrdersMode) return;
            if (!State.logistics.people.Exists(p => p.Serving && p.squad == squad))
            {
                Status = $"Отряд {squad} пуст. Выберите бойцов и нажмите Ctrl + {squad}.";
                return;
            }
            if (!add) Selection.Clear();
            Status = "";
            foreach (ColonyPerson p in State.logistics.people)
                if (p.Serving && p.squad == squad) Selection.Add(p.id);
        }

        internal static bool CanOrder(ColonyPerson p, ColonyFighter f) =>
            p.Serving && (f == null ? p.ready : !f.Casualty && !f.fleeing && !f.admitted);

        internal void SelectReady()
        {
            ClearTroops();
            foreach (ColonyPerson p in State.logistics.people)
                if (p.Serving && CanOrder(p, State.battle.fighters.Find(f => !f.attacker && f.id == p.id)))
                    Selection.Add(p.id);
            if (Selection.Count == 0) Status = "Нет готовых бойцов. Откройте «Состав» и проверьте состояние каждого.";
        }

        internal void SetSquad(int number, bool append = false)
        {
            if (Selection.Count == 0) { Status = "Сначала выберите бойцов."; return; }
            Status = "";
            Send(new ColonyCommand { kind = CommandKind.SetSquad, value = number, append = append,
                personIds = new List<int>(Selection).ToArray() });
        }

        internal void SetInitiative(int level)
        {
            if (!OrdersMode || Selection.Count == 0) return;
            Status = "";
            Send(new ColonyCommand { kind = CommandKind.SetInitiative, value = level,
                personIds = new List<int>(Selection).ToArray() });
        }

        internal void ChooseOrder(FieldAction action)
        {
            if (!OrdersMode) ToggleOrders();
            if (!OrdersMode) return;
            Status = "";
            placingLine = false;
            if (action == FieldAction.Return || action == FieldAction.Retreat) Order(action);
            else OrderTool = action;
        }

        internal void Order(FieldAction action, int target = 0, int x = 0, int z = 0,
            bool spread = false, int endX = 0, int endZ = 0)
        {
            if (Selection.Count == 0) { Status = "Выберите бойцов на карте или во вкладке «Состав»."; return; }
            Status = "";
            Send(new ColonyCommand { kind = CommandKind.FieldOrder, value = (int)action, x = x, z = z,
                spread = spread, endX = endX, endZ = endZ, targetId = target,
                append = ShiftHeld, personIds = new List<int>(Selection).ToArray() });
        }

        private static Rect Area(Vector2 a, Vector2 b) =>
            Rect.MinMaxRect(Mathf.Min(a.x,b.x), Mathf.Min(a.y,b.y), Mathf.Max(a.x,b.x), Mathf.Max(a.y,b.y));

        private Vector3 ScreenAt(float x, float z) =>
            mapCamera.WorldToScreenPoint(map.WorldPosition(x, z) + Vector3.up * 0.62f);

        private Vector3 DoorTag(ColonyBuilding b) =>
            ScreenAt(b.Footprint.EntranceX, b.Footprint.EntranceZ) + Vector3.up * 21f;

        private static bool Visible(Vector3 at) => at.z > 0 && at.x >= 0 && at.x < Screen.width &&
            at.y >= 0 && at.y < Screen.height;

        private void SelectOnMap(Vector2 pointer, Ray ray)
        {
            if (!ShiftHeld) ClearTroops();
            Status = "";
            if (Vector2.Distance(pointer, dragOrigin) >= 6f)
            {
                Rect frame = Area(pointer, dragOrigin);
                foreach (ColonyPerson p in State.logistics.people)
                {
                    if (!p.Serving) continue;
                    ColonyBuilding b = p.insideBuildingId > 0 ?
                        State.buildings.Find(site => site.id == p.insideBuildingId) : null;
                    Vector3 at = b != null ? DoorTag(b) : ScreenAt(p.x, p.z);
                    if (Visible(at) && (frame.Contains(at) || b == null && frame.Contains(at + Vector3.up * 17)))
                        Selection.Add(p.id);
                }
                return;
            }

            map.Pick(ray, out int id, out int building);
            ColonyPerson clicked = State.logistics.people.Find(p => p.id == id && p.Serving);
            float best = 15f * 15f;
            foreach (ColonyPerson p in State.logistics.people)
            {
                if (!p.Serving || p.insideBuildingId > 0) continue;
                Vector3 at = ScreenAt(p.x, p.z);
                if (!Visible(at)) continue;
                Vector2 delta = pointer - (Vector2)at;
                float distance = (delta - Vector2.up * 17f).sqrMagnitude;
                if (id <= 0) distance = Mathf.Min(distance, delta.sqrMagnitude);
                if (distance >= best) continue;
                best = distance;
                clicked = p;
            }
            foreach (ColonyBuilding b in State.buildings)
            {
                Vector3 at = DoorTag(b);
                if (!Visible(at) || Mathf.Abs(pointer.x - at.x) > 42 || Mathf.Abs(pointer.y - at.y) > 12) continue;
                if (!State.logistics.people.Exists(p => p.Serving && p.insideBuildingId == b.id)) continue;
                clicked = null;
                building = b.id;
                break;
            }
            if (clicked != null) PickUnit(clicked);
            else if (building > 0)
                foreach (ColonyPerson p in State.logistics.people)
                    if (p.Serving && p.insideBuildingId == building) Selection.Add(p.id);
        }

        private bool CommandPoint(Ray ray, out Vector2Int cell)
        {
            map.Pick(ray, out _, out int site);
            ColonyBuilding b = State.buildings.Find(item => item.id == site);
            if (b != null)
            {
                cell = new Vector2Int(b.Footprint.EntranceX, b.Footprint.EntranceZ);
                return true;
            }
            if (map.TryPickWorldPoint(ray, out Vector3 hit))
            {
                cell = map.CellAt(hit);
                return true;
            }
            cell = default;
            return false;
        }

        private bool SpreadLine => Selection.Count > 1 &&
            (OrderTool == FieldAction.Guard || OrderTool == FieldAction.Attack) &&
            (lineEnd != lineStart) && Vector2.Distance(lineOrigin, Input.mousePosition) >= 6f;

        private void UpdateOrders()
        {
            Selection.RemoveWhere(id => !State.logistics.people.Exists(p => p.id == id && p.Serving));
            if (hud.IsResearchOpen || hud.IsRosterOpen) { dragging = placingLine = false; return; }
            for (int n = 1; n <= 9; n++)
            {
                if (!Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha0 + n))) continue;
                if (CtrlHeld) SetSquad(n);
                else SelectSquad(n, ShiftHeld);
            }
            Vector2 pointer = Input.mousePosition;
            if (hud.IsOverPanel(pointer))
            {
                lineValid = false;
                if (!Input.GetMouseButton(0)) dragging = false;
                if (!Input.GetMouseButton(1)) placingLine = false;
                return;
            }
            Ray ray = mapCamera.ScreenPointToRay(pointer);
            if (Input.GetMouseButtonDown(0))
            {
                placingLine = false;
                dragging = true;
                dragOrigin = pointer;
            }
            if (dragging && !Input.GetMouseButton(0))
            {
                dragging = false;
                if (Input.GetMouseButtonUp(0)) SelectOnMap(pointer, ray);
            }
            if (Input.GetMouseButtonDown(1))
            {
                dragging = false;
                if (Selection.Count == 0) { Status = "Выберите бойцов ЛКМ, рамкой или в списке «Состав»."; return; }
                if (OrderTool == FieldAction.Escort)
                {
                    map.Pick(ray, out int person, out _);
                    if (person <= 0) { Status = "Нажмите ПКМ по жителю, которого нужно сопровождать."; return; }
                    Order(OrderTool, person);
                    return;
                }
                lineOrigin = pointer;
                placingLine = CommandPoint(ray, out lineStart);
                if (!placingLine) Status = "Укажите точку на карте.";
            }
            if (!placingLine) return;
            lineValid = CommandPoint(ray, out lineEnd);
            if (Input.GetMouseButton(1)) return;
            placingLine = false;
            if (!lineValid || !Input.GetMouseButtonUp(1)) return;
            Order(OrderTool, 0, lineStart.x, lineStart.y, SpreadLine, lineEnd.x, lineEnd.y);
        }

        private static void TintRect(Rect area, Color tint)
        {
            GUI.color = tint;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
        }

        private void UnitTag(Vector3 at, float width, string label, bool chosen)
        {
            if (!Visible(at)) return;
            unitLabel ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold, fontSize = 12, padding = new RectOffset() };
            var box = new Rect(at.x - width * .5f, Screen.height - at.y - 10, width, 20);
            Color tint = chosen ? new Color(.26f, 1f, .8f) : new Color(.73f, .83f, .89f);
            TintRect(new Rect(box.x - 1, box.y - 1, width + 2, 22), new Color(.03f, .08f, .12f, .92f));
            if (chosen) TintRect(box, tint);
            unitLabel.normal.textColor = chosen ? new Color(.03f, .12f, .14f) : tint;
            GUI.color = Color.white;
            GUI.Label(box, label, unitLabel);
            if (chosen) TintRect(new Rect(at.x - 2, box.yMax + 1, 4, 6), tint);
        }

        private void DrawUnits()
        {
            occupants.Clear();
            pickedInside.Clear();
            foreach (ColonyPerson p in State.logistics.people)
            {
                if (!p.Serving) continue;
                int site = p.insideBuildingId;
                if (site <= 0) continue;
                occupants.TryGetValue(site, out int total);
                occupants[site] = total + 1;
                if (!Selection.Contains(p.id)) continue;
                pickedInside.TryGetValue(site, out int chosen);
                pickedInside[site] = chosen + 1;
            }
            // Paint selected people last so their markers stay visible in a crowd.
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (ColonyPerson p in State.logistics.people)
                {
                    if (!p.Serving || p.insideBuildingId > 0) continue;
                    bool chosen = Selection.Contains(p.id);
                    if (chosen != (pass == 1)) continue;
                    var at = ScreenAt(p.x, p.z);
                    if (!Visible(at)) continue;
                    if (chosen)
                    {
                        TintRect(new Rect(at.x - 10, Screen.height - at.y + 6, 20, 5), Color.black);
                        TintRect(new Rect(at.x - 9, Screen.height - at.y + 7, 18, 3), new Color(.26f, 1f, .8f));
                    }
                    UnitTag(at + Vector3.up * 17, 24, p.squad > 0 ? (p.commander ? "★" : "") + p.squad : "•", chosen);
                }
            }
            foreach (ColonyBuilding b in State.buildings)
            {
                if (!occupants.TryGetValue(b.id, out int total)) continue;
                pickedInside.TryGetValue(b.id, out int count);
                UnitTag(DoorTag(b), 84, $"ЛКМ  {count}/{total}", count > 0);
            }
            if (!placingLine || !lineValid) return;
            int n = 1;
            if (SpreadLine)
            {
                n = 0;
                foreach (ColonyPerson p in State.logistics.people)
                {
                    if (!Selection.Contains(p.id)) continue;
                    ColonyFighter f = State.battle.fighters.Find(unit => !unit.attacker && unit.id == p.id);
                    if (f == null ? p.ready : ColonyCombat.CanReceive(f, ShiftHeld)) n++;
                }
            }
            bool invalid = n == 0 || SpreadLine && (Mathf.Abs(lineStart.x - lineEnd.x) > 48 ||
                Mathf.Abs(lineStart.y - lineEnd.y) > 48 ||
                !ColonyCombat.LineFits(lineStart.x, lineStart.y, lineEnd.x, lineEnd.y, n));
            n = Mathf.Max(1, n);
            for (int i = 0; i < n; i++)
            {
                int x = ColonyCombat.LineCell(lineStart.x, lineEnd.x, i, n);
                int z = ColonyCombat.LineCell(lineStart.y, lineEnd.y, i, n);
                Vector3 at = ScreenAt(x, z);
                if (!Visible(at)) continue;
                TintRect(new Rect(at.x - 6, Screen.height - at.y - 6, 12, 12), Color.black);
                TintRect(new Rect(at.x - 4, Screen.height - at.y - 4, 8, 8), invalid ? Color.red : Color.cyan);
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
            if (OrdersMode || (IsPlacing && (SelectedBuilding == BuildingKind.Quarry || SelectedBuilding == BuildingKind.Outpost)))
                foreach (Settlement town in w.settlements)
                    if (town.surveyed)
                        Mark(town.veinX, town.veinZ, $"Руда {town.oreLeft} · {town.VeinStatus}",
                            town.ActiveVein ? Color.green : town.contested ? Color.red : Color.yellow);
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
                    if (f.blocked) Mark(f.x, f.z, "Нет пути", Color.red);
                    int n = 0;
                    foreach (FieldTask task in f.orders)
                    {
                        if (task.action == FieldAction.Return || task.action == FieldAction.Retreat || task.action == FieldAction.Escort) break;
                        Mark(task.x, task.z, (++n).ToString(), Color.cyan);
                    }
                }
            }
            if (OrdersMode) DrawUnits();
            if (dragging)
            {
                Rect rect = Area(dragOrigin, Input.mousePosition);
                rect.y = Screen.height - rect.yMax;
                GUI.color = new Color(0.55f, 0.9f, 0.65f, 0.25f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture);
                TintRect(new Rect(rect.x, rect.y, rect.width, 1), Color.cyan);
                TintRect(new Rect(rect.x, rect.yMax, rect.width, 1), Color.cyan);
                TintRect(new Rect(rect.x, rect.y, 1, rect.height), Color.cyan);
                TintRect(new Rect(rect.xMax, rect.y, 1, rect.height), Color.cyan);
            }
            GUI.color = old;
        }
    }
}
