using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ColonyPrototype
{
    internal sealed partial class ColonyMapView
    {
        private static readonly Color[] lineColors =
        {
            new Color(1f, 0.80f, 0.25f), new Color(0.20f, 0.75f, 1f), new Color(0.68f, 0.46f, 0.27f),
            new Color(1f, 0.42f, 0.20f), new Color(0.42f, 1f, 0.83f), new Color(0.78f, 0.59f, 1f),
            new Color(0.63f, 0.86f, 0.35f), new Color(0.88f, 0.58f, 0.26f), new Color(0.35f, 0.66f, 1f)
        };
        internal static Color ServiceColor(int type) => lineColors[type];

        private sealed class RouteVisual
        {
            internal GameObject root;
            internal LineRenderer trace;
            internal Renderer vehicle;
            internal int revision;
            internal int signature;
        }
        private readonly Dictionary<int, RouteVisual> lineModels = new Dictionary<int, RouteVisual>();
        private readonly List<int> obsoleteLines = new List<int>();
        private RouteVisual previewLine;
        private int overlay = -1;

        private RouteVisual Trace(CityLine l, bool ghost)
        {
            var obj = new GameObject(ghost ? "Line preview" : "City link " + l.id);
            obj.transform.SetParent(root, false);
            var view = new RouteVisual { root = obj, revision = groundRevision };
            var trace = obj.AddComponent<LineRenderer>();
            view.trace = trace;
            trace.sharedMaterial = material;
            trace.useWorldSpace = true;
            trace.generateLightingData = true;
            trace.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trace.numCornerVertices = 2;
            trace.numCapVertices = 2;
            bool road = l.Vehicle || l.kind == ServiceKind.Refuse;
            float offset = road ? 0f : ((int)l.kind - 2.5f) * 0.095f;
            float height = ghost ? 0.38f : road ? 0.06f + ((int)l.kind - 6) * 0.014f :
                l.buried ? 0.15f : 1.12f + (int)l.kind * 0.10f;
            trace.widthMultiplier = ghost ? 0.17f : road ? (l.kind == ServiceKind.Freight ? 0.67f : 0.48f) * cellSize : 0.074f;
            if (road && !ghost)
            {
                trace.alignment = LineAlignment.TransformZ;
                obj.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            }
            trace.positionCount = l.Length + 1;
            for (int i = 0; i <= l.Length; i++)
            {
                Vector3 p = Ground(l.cells[2 * i], l.cells[2 * i + 1]) + new Vector3(offset, height, offset);
                trace.SetPosition(i, p);
                if (road || l.buried || ghost || (i % 6 != 0 && i < l.Length)) continue;
                Renderer pole = Box("Support", obj.transform);
                PlaceBox(pole, p - Vector3.up * height, new Vector3(0.055f, height, 0.055f));
                Tint(pole, new Color(0.34f, 0.39f, 0.41f));
            }
            if (l.Vehicle && !ghost)
            {
                Renderer vehicle = Box(l.kind == ServiceKind.Freight ? "Truck" : "Bus", obj.transform);
                view.vehicle = vehicle;
                vehicle.transform.localScale = new Vector3(0.44f, 0.40f, l.kind == ServiceKind.Freight ? 0.76f : 1.08f);
                Renderer upper = Box("Cab", vehicle.transform);
                upper.transform.localPosition = new Vector3(0, 0.6f, l.kind == ServiceKind.Freight ? 0.3f : 0);
                upper.transform.localScale = new Vector3(0.86f, 0.38f, l.kind == ServiceKind.Freight ? 0.35f : 0.86f);
                Tint(upper, new Color(0.77f, 0.90f, 0.94f));
            }
            return view;
        }

        internal void ShowLinks(ColonyState state, int selected)
        {
            overlay = selected;
            if (state != null) RenderNetwork(state);
        }

        internal void PreviewLink(LineQuote q)
        {
            if (previewLine != null) Object.Destroy(previewLine.root);
            previewLine = null;
            if (q?.line == null) return;
            previewLine = Trace(q.line, true);
            Tint(previewLine.trace, q.error != null ? RaidColor : q.breaks > 0 ? RaidWarningColor : Color.cyan);
        }

        private void RenderNetwork(ColonyState state)
        {
            if (state.city == null) return;
            foreach (CityLine l in state.city.lines)
            {
                int signature = unchecked((l.from * 397 + l.to) * 13 + (int)l.kind);
                signature = unchecked(signature * 73 + l.Length);
                if (!lineModels.TryGetValue(l.id, out RouteVisual view) || view.revision != groundRevision || view.signature != signature)
                {
                    if (view != null) Object.Destroy(view.root);
                    lineModels[l.id] = view = Trace(l, false);
                    view.signature = signature;
                }
                bool selected = overlay == (int)l.kind;
                bool visible = overlay >= 0 ? selected : !l.buried;
                view.root.SetActive(visible);
                if (!visible) continue;
                Color main = ServiceColor((int)l.kind);
                Color tint = l.disabled ? Color.gray : l.work > 0 ? RaidWarningColor : !l.Running ? RaidColor :
                    selected ? main : l.Vehicle ? new Color(0.28f, 0.31f, 0.33f) : Color.Lerp(main, Color.gray, 0.32f);
                Tint(view.trace, tint);
                if (view.vehicle == null) continue;
                view.vehicle.gameObject.SetActive(l.Running);
                if (!l.Running) continue;
                int next = l.reverse ? Mathf.Max(0, Mathf.CeilToInt(l.progress) - 1) :
                    Mathf.Min(l.Length, Mathf.FloorToInt(l.progress) + 1);
                Vector3 direction = new Vector3(l.cells[2 * next] - l.X, 0f, l.cells[2 * next + 1] - l.Z);
                if (direction.sqrMagnitude > 0.0001f) view.vehicle.transform.rotation = Quaternion.LookRotation(direction);
                view.vehicle.transform.position = Ground(l.X, l.Z) + Vector3.up * 0.32f;
                Tint(view.vehicle, l.riders == 0 ? Color.Lerp(main, Color.gray, 0.5f) : main);
            }
            if (lineModels.Count == state.city.lines.Count) return;
            obsoleteLines.Clear();
            foreach (int id in lineModels.Keys)
                if (!state.city.lines.Exists(l => l.id == id)) obsoleteLines.Add(id);
            foreach (int id in obsoleteLines)
            {
                Object.Destroy(lineModels[id].root);
                lineModels.Remove(id);
            }
        }

        private void ResetNetwork()
        {
            PreviewLink(null);
            foreach (RouteVisual view in lineModels.Values) Object.Destroy(view.root);
            lineModels.Clear();
            overlay = -1;
        }
    }

    public sealed partial class ColonyRuntime
    {
        internal bool Linking { get; private set; }
        internal int LinkKind { get; private set; }
        internal int LinkFrom { get; private set; }
        internal int LinkTo { get; private set; }
        internal bool Burial { get; private set; }
        internal LineQuote Quote { get; private set; }
        internal int NetworkLayer { get; private set; } = -1;

        internal void SetLayer(int type)
        {
            NetworkLayer = type;
            map?.ShowLinks(State, Linking ? LinkKind : type);
        }

        internal void BeginLink(int kind, bool buried, int from = 0)
        {
            if (State == null || State.ended || Role == ColonyRole.Military) return;
            StopOrders();
            CancelPlacement();
            ClearSelection();
            hud.CloseResearch();
            hud.CloseSidePanels();
            Linking = true;
            LinkKind = kind;
            LinkFrom = from;
            Burial = buried;
            map.ShowLinks(State, kind);
            Status = "";
        }

        private void CancelLink()
        {
            if (!Linking) return;
            Linking = false;
            Quote = null;
            LinkFrom = LinkTo = 0;
            map?.PreviewLink(null);
            map?.ShowLinks(State, NetworkLayer);
        }

        internal void ConfirmLink()
        {
            if (!Linking || Quote?.line == null || Quote.error != null) return;
            var order = new ColonyCommand { kind = CommandKind.LayLine, value = LinkKind, buildingId = LinkFrom,
                targetId = LinkTo, buried = Burial, quotedCost = Quote.line.cost, pathSignature = Quote.signature };
            Quote = null;
            map.PreviewLink(null);
            LinkFrom = LinkTo = 0;
            Send(order);
        }

        private void LinkInput()
        {
            if (State.ended) { CancelLink(); return; }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { ConfirmLink(); return; }
            if (hud.IsOverPanel(Input.mousePosition) || !Input.GetMouseButtonDown(0)) return;
            map.Pick(mapCamera.ScreenPointToRay(Input.mousePosition), out _, out int id, true);
            if (CityGrid.Site(State, id) == null)
            {
                Quote = null;
                LinkTo = 0;
                map.PreviewLink(null);
                Status = "Выберите готовое здание или корабль.";
                return;
            }
            Status = "";
            if (LinkFrom == id)
            {
                LinkFrom = LinkTo = 0;
                Quote = null;
                Status = "Начало сброшено. Выберите первое здание.";
            }
            else if (LinkFrom == 0 || CityGrid.Site(State, LinkFrom) == null)
            {
                LinkFrom = id;
                LinkTo = 0;
                Quote = null;
            }
            else
            {
                LinkTo = id;
                Quote = CityGrid.Quote(State, terrainSystem, LinkFrom, LinkTo, LinkKind, Burial);
            }
            map.PreviewLink(Quote);
        }
    }
}
