using System;
using System.Collections.Generic;
using System.Net.Sockets;
using UnityEngine;

namespace ColonyPrototype
{
    public sealed class ColonyRuntime : MonoBehaviour
    {
        private const float TickDuration = ColonySimulation.TickDuration;
        private const float MovementStep = 0.125f;
        private const float PauseReservation = 30f;
        private const int ProtocolVersion = 12;

        [SerializeField] private Camera mapCamera;
        [SerializeField] private Terrain terrain;
        [SerializeField] private GridManager grid;
        [SerializeField] private GameObject legacyInterface;
        [SerializeField] private Material buildingMaterial;

        private enum Mode { Menu, Solo, Host, Guest }
        private enum MessageKind { Unknown, Order, Snapshot, Rejection }

        [Serializable]
        private sealed class SessionMessage
        {
            public int version;
            public MessageKind kind;
            public ColonyCommand command;
            public ColonyState state;
            public ColonyRole guestRole;
            public string error;
            public float resumeLockSeconds;
        }

        private readonly ColonyHud hud = new ColonyHud();
        private ColonyMapView map;
        private CameraMovement cameraMovement;
        private ColonySimulation simulation;
        private ColonyLanSession lan;
        private Mode mode;
        private float timeToTick;
        private float timeSinceMovementStep;
        private float guestMayResumeAt;
        private long peerId;
        private bool cameraWasEnabled;
        private bool ranInBackground;
        private int selectedPersonId;
        private int selectedBuildingId = -1;
        private ColonyRole GuestRole => Role == ColonyRole.Civilian ? ColonyRole.Military : ColonyRole.Civilian;
        public bool InspectingLanding => selectedBuildingId == ColonyMapView.LandingId;
        public ColonyBuilding InspectedBuilding => selectedBuildingId > 0
            ? State?.buildings.Find(building => building.id == selectedBuildingId) : null;

        public ColonyState State { get; private set; }
        public ColonyRole Role { get; private set; } = ColonyRole.Solo;
        public string Status { get; private set; } = "";
        public bool IsInGame => mode != Mode.Menu;
        public bool IsConnected => lan != null && lan.IsConnected;
        public bool IsPlacing { get; private set; }
        public bool IsDemolishing { get; private set; }
        public bool SnapToGrid { get; private set; }
        public ColonyPerson SelectedPerson => selectedPersonId > 0
            ? State?.logistics.people.Find(person => person.id == selectedPersonId) : null;
        public BuildingKind SelectedBuilding { get; private set; }
        public float ResumeLockedSeconds => mode == Mode.Guest && State != null && State.paused
            ? Mathf.Max(0, guestMayResumeAt - Time.realtimeSinceStartup) : 0;

        private void Awake()
        {
            legacyInterface.SetActive(false);
            cameraMovement = mapCamera.GetComponent<CameraMovement>();
            cameraWasEnabled = cameraMovement.enabled;
            cameraMovement.enabled = false;
            cameraMovement.IsPointerOverInterface = hud.IsOverPanel;
            cameraMovement.CancelMapTool = CancelMapTool;
            mapCamera.transform.SetPositionAndRotation(new Vector3(48, 23, 35), Quaternion.Euler(53, 0, 0));
            ranInBackground = Application.runInBackground;
            Application.runInBackground = true;
            map = new ColonyMapView(grid, terrain, buildingMaterial, transform);
            cameraMovement.ResolveMovement = map.ResolveCameraMovement;
        }

        public void StartSolo()
        {
            Begin(Mode.Solo, ColonyRole.Solo);
            CreateSimulation();
        }

        public void StartHost(int port, ColonyRole hostRole)
        {
            if (hostRole != ColonyRole.Civilian && hostRole != ColonyRole.Military)
                return;
            Begin(Mode.Host, hostRole);
            try
            {
                lan = ColonyLanSession.Host(port);
                CreateSimulation();
                Status = $"Ожидаем второго игрока на порту {port}.";
            }
            catch (Exception error) when (error is SocketException || error is ArgumentException ||
                                          error is InvalidOperationException)
            {
                Leave();
                Status = "Не удалось открыть сессию. " + error.Message;
            }
        }

        public void Join(string address, int port)
        {
            Begin(Mode.Guest, ColonyRole.Military);
            try
            {
                lan = ColonyLanSession.Join(address, port);
                Status = "Подключаемся к хосту.";
            }
            catch (Exception error) when (error is SocketException || error is ArgumentException ||
                                          error is InvalidOperationException)
            {
                Leave();
                Status = "Не удалось подключиться. " + error.Message;
            }
        }

        public void Leave()
        {
            lan?.Dispose();
            lan = null;
            simulation = null;
            State = null;
            peerId = 0;
            guestMayResumeAt = 0;
            mode = Mode.Menu;
            Status = "";
            CancelPlacement();
            ClearSelection();
            map.Reset();
            cameraMovement.enabled = false;
        }

        public void SelectBuilding(BuildingKind kind)
        {
            if (State == null || State.ended || Role == ColonyRole.Military)
                return;

            IsDemolishing = false;
            SelectedBuilding = kind;
            IsPlacing = true;
            ClearSelection();
        }

        public void ToggleDemolition()
        {
            if (State == null || State.ended || Role == ColonyRole.Military)
                return;
            bool enable = !IsDemolishing;
            CancelPlacement();
            ClearSelection();
            IsDemolishing = enable;
        }

        public void ConfirmDemolition(int buildingId, int cost)
        {
            if (!IsDemolishing || InspectedBuilding?.id != buildingId)
                return;
            CancelPlacement();
            ClearSelection();
            Send(new ColonyCommand { kind = CommandKind.Demolish, value = buildingId, quotedCost = cost });
        }

        private bool CancelMapTool()
        {
            if (!IsPlacing && !IsDemolishing)
                return false;
            CancelPlacement();
            ClearSelection();
            return true;
        }

        public void CancelPlacement()
        {
            IsDemolishing = false;
            IsPlacing = false;
            map?.HidePreview();
        }

        public void ToggleGrid() => SnapToGrid = !SnapToGrid;

        public void ClearSelection()
        {
            selectedPersonId = 0;
            selectedBuildingId = -1;
        }

        public void Send(ColonyCommand command)
        {
            if (State == null)
                return;

            // Send a desired pause state, so two simultaneous requests cannot cancel each other.
            if (command.kind == CommandKind.TogglePause)
                command.value = State.paused ? 0 : 1;

            if (mode == Mode.Guest)
            {
                if (!IsConnected)
                {
                    Status = "Связь с хостом потеряна.";
                    return;
                }

                SendMessage(new SessionMessage { kind = MessageKind.Order, command = command });
                return;
            }

            if (!TryApply(Role, command, out string error))
            {
                Status = error;
                return;
            }

            Status = mode == Mode.Host && !IsConnected ? "Ожидаем второго игрока." : "";
            PresentState();
        }

        private void Begin(Mode nextMode, ColonyRole role)
        {
            Leave();
            mode = nextMode;
            Role = role;
            timeToTick = TickDuration;
            timeSinceMovementStep = 0f;
            cameraMovement.enabled = cameraWasEnabled;
        }

        private void CreateSimulation()
        {
            simulation = new ColonySimulation(LoadNames("Colony/CitizenFirstNames"), LoadNames("Colony/CitizenLastNames"));
            State = simulation.State;
            map.Render(State);
        }

        private static IReadOnlyList<string> LoadNames(string path)
        {
            var names = new List<string>();
            TextAsset list = Resources.Load<TextAsset>(path);
            if (list == null)
                return names;
            foreach (string line in list.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string entry = line.Trim().TrimStart('\ufeff').Trim();
                if (entry.Length > 0)
                    names.Add(entry);
            }
            return names;
        }

        private bool TryApply(ColonyRole role, ColonyCommand command, out string error)
        {
            error = "";
            if (command.kind != CommandKind.TogglePause)
                return simulation.Apply(role, command, out error);

            bool requestPause = command.value != 0;
            if (State.paused == requestPause)
                return true;

            float now = Time.realtimeSinceStartup;
            if (!requestPause && mode == Mode.Host && role != Role && guestMayResumeAt > now)
            {
                error = $"Хост поставил паузу. Ожидайте ещё {Mathf.CeilToInt(guestMayResumeAt - now)} с.";
                return false;
            }

            if (!simulation.Apply(role, command, out error))
                return false;

            // The host and the player who paused can resume immediately.
            guestMayResumeAt = requestPause && mode == Mode.Host && role == Role ? now + PauseReservation : 0;
            return true;
        }

        private void PresentState()
        {
            map.Render(State);
            if (mode == Mode.Host && IsConnected)
                SendMessage(new SessionMessage
                {
                    kind = MessageKind.Snapshot,
                    state = State,
                    guestRole = GuestRole,
                    resumeLockSeconds = Mathf.Max(0, guestMayResumeAt - Time.realtimeSinceStartup)
                });
        }

        private void SendMessage(SessionMessage message)
        {
            message.version = ProtocolVersion;
            lan.Send(JsonUtility.ToJson(message));
        }

        private void Update()
        {
            PollSession();
            if (State == null)
                return;

            if (Input.GetKeyDown(KeyCode.Space) && !State.ended && (mode == Mode.Solo || IsConnected))
                Send(new ColonyCommand { kind = CommandKind.TogglePause });

            if (!State.paused && !State.ended && (mode == Mode.Solo || IsConnected))
            {
                float elapsed = Mathf.Min(Time.unscaledDeltaTime, MovementStep * 4f);
                if (simulation != null)
                    AdvanceSimulation(elapsed);

                if (!State.ended)
                    map.AnimatePeople(elapsed);
            }

            UpdateMapInput();
            map.ShowPersonSelection(selectedPersonId);
        }

        private void AdvanceSimulation(float elapsed)
        {
            timeSinceMovementStep += elapsed;
            bool changed = false;
            while (timeSinceMovementStep >= MovementStep)
            {
                timeSinceMovementStep -= MovementStep;
                changed |= simulation.AdvanceLogistics(MovementStep);

                timeToTick -= MovementStep;
                if (timeToTick <= 0f)
                {
                    timeToTick += TickDuration;
                    changed |= simulation.Advance();
                    if (State.ended)
                        break;
                }
            }

            if (changed)
                PresentState();
        }

        private void PollSession()
        {
            if (lan == null)
                return;

            while (lan.TryGetStatus(out string message))
                Status = message;

            if (mode == Mode.Host && IsConnected && peerId != lan.ConnectionId)
            {
                peerId = lan.ConnectionId;
                PresentState();
            }

            // A burst of packets never takes ownership of an entire rendering frame.
            for (int count = 0; count < 32 && lan.TryRead(out string payload); count++)
                Receive(payload);
        }

        private void Receive(string payload)
        {
            SessionMessage message;
            try
            {
                message = JsonUtility.FromJson<SessionMessage>(payload);
            }
            catch (ArgumentException)
            {
                Status = "Получено повреждённое сообщение.";
                return;
            }

            if (message == null || message.version != ProtocolVersion)
            {
                if (mode == Mode.Host && IsConnected)
                    SendMessage(new SessionMessage { kind = MessageKind.Rejection, error = "Версии игры не совпадают." });
                Status = "Версии игры не совпадают.";
                return;
            }

            if (mode == Mode.Host && message.kind == MessageKind.Order && message.command != null)
            {
                // The host assigns permissions independently of the payload.
                if (TryApply(GuestRole, message.command, out string error))
                    PresentState();
                else if (IsConnected)
                    SendMessage(new SessionMessage { kind = MessageKind.Rejection, error = error });
            }
            else if (mode == Mode.Guest)
            {
                if (message.kind == MessageKind.Snapshot && message.state != null)
                {
                    if (message.guestRole != ColonyRole.Civilian && message.guestRole != ColonyRole.Military)
                        return;
                    Role = message.guestRole;
                    State = message.state;
                    guestMayResumeAt = Time.realtimeSinceStartup + message.resumeLockSeconds;
                    Status = "";
                    map.Render(State);
                }
                else if (message.kind == MessageKind.Rejection && !string.IsNullOrEmpty(message.error))
                {
                    Status = message.error;
                }
            }
        }

        private void UpdateMapInput()
        {
            if (cameraMovement.IsFreelyRotating)
            {
                map.HidePreview();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CancelPlacement();
                ClearSelection();
                return;
            }

            Vector3 pointer = Input.mousePosition;
            if (hud.IsOverPanel(pointer))
            {
                map.HidePreview();
                return;
            }

            Ray ray = mapCamera.ScreenPointToRay(pointer);
            bool clicked = Input.GetMouseButtonDown(0);
            if (IsDemolishing)
            {
                if (State.ended)
                    CancelMapTool();
                else if (clicked)
                {
                    map.Pick(ray, out _, out int id);
                    selectedBuildingId = id > 0 ? id : -1;
                }
                return;
            }
            if (clicked)
            {
                map.Pick(ray, out selectedPersonId, out selectedBuildingId);
                if (selectedPersonId > 0 || selectedBuildingId != -1)
                {
                    CancelPlacement();
                    return;
                }
            }
            if (!IsPlacing)
                return;
            if (State.ended)
            {
                CancelPlacement();
                return;
            }
            if (!map.TryPickPosition(ray, SnapToGrid, out ColonyFootprint footprint))
            {
                map.HidePreview();
                return;
            }

            bool canPlace = ColonyDevelopment.PlacementError(State, SelectedBuilding, footprint) == null;
            map.ShowPreview(footprint, SelectedBuilding, canPlace);
            if (clicked)
                Send(new ColonyCommand
                {
                    kind = CommandKind.Place,
                    building = SelectedBuilding,
                    x = (int)footprint.X,
                    z = (int)footprint.Z,
                    freePlacement = !SnapToGrid,
                    positionX = footprint.X,
                    positionZ = footprint.Z
                });
        }

        private void OnGUI() => hud.Draw(this);

        private void OnDestroy()
        {
            lan?.Dispose();
            map?.Dispose();
            if (cameraMovement != null)
            {
                cameraMovement.IsPointerOverInterface = null;
                cameraMovement.CancelMapTool = null;
                cameraMovement.ResolveMovement = null;
                cameraMovement.enabled = cameraWasEnabled;
            }
            if (legacyInterface != null)
                legacyInterface.SetActive(true);
            Application.runInBackground = ranInBackground;
        }
    }
}
