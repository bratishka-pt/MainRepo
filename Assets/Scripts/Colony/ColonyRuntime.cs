using System;
using System.Collections.Generic;
using System.Net.Sockets;
using UnityEngine;

namespace ColonyPrototype
{
    public enum TerraformMode { None, Raise, Lower }

    public sealed partial class ColonyRuntime : MonoBehaviour
    {
        private const float TickDuration = ColonySimulation.TickDuration;
        private const float MovementStep = 0.125f;
        private const float PauseReservation = 30f;
        internal const int ProtocolVersion = 28;

        [SerializeField] private Camera mapCamera;
        [SerializeField] private Terrain terrain;
        [SerializeField] private GridManager grid;
        [SerializeField] private GameObject legacyInterface;
        [SerializeField] private Material buildingMaterial;
        [SerializeField] private ColonyWorldSettings worldSettings;

        private enum Mode { Menu, Solo, Host, Guest }
        private enum MessageKind { Unknown, Order, Snapshot, Rejection, Ready }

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
            public bool hostInMenu;
            public int worldRevision;
            public int terrainSeed;
            public int riverLayout;
            public List<TerrainDeltaEntry> terrainDeltas;
        }

        private readonly ColonyHud hud = new ColonyHud();
        private Range.DestructionRange range;
        private ColonyTerrainSystem terrainSystem;
        private ColonyMapView map;
        private ColonyGlassweavers glassweavers;
        private CameraMovement cameraMovement;
        private ColonySimulation simulation;
        private ColonyLanSession lan;
        private IReadOnlyList<string> firstNames;
        private IReadOnlyList<string> lastNames;
        private Mode mode;
        private float timeToTick;
        private float timeSinceMovementStep;
        private float guestMayResumeAt;
        private int peerId;
        private ColonyInvite onlineInvite;
        private bool internetReady;
        private float syncDeadline;
        private int worldRevision;
        private bool cameraWasEnabled;
        private bool ranInBackground;
        private int selectedPersonId;
        private int selectedBuildingId = -1;
        private float rejectionUntil;
        internal bool HostInMenu { get; private set; }
        private int guestTerrainSeed;
        private readonly SoilSurvey previewSoil = new SoilSurvey();
        private readonly SoilSurvey appliedSoil = new SoilSurvey();

        private ColonyRole GuestRole => Role == ColonyRole.Civilian ? ColonyRole.Military : ColonyRole.Civilian;
        public bool InspectingLanding => selectedBuildingId == ColonyMapView.LandingId;
        public ColonyBuilding InspectedBuilding => selectedBuildingId > 0
            ? State?.buildings.Find(building => building.id == selectedBuildingId) : null;

        public ColonyState State { get; private set; }
        public ColonyTerrainSystem TerrainSystem => terrainSystem;
        public ColonyWorldSettings WorldSettings => terrainSystem != null ? terrainSystem.Settings : worldSettings;
        public ColonyRole Role { get; private set; } = ColonyRole.Solo;
        public string Status { get; private set; } = "";
        public string ToolHoverHint { get; private set; } = "";
        public string SoilHint { get; private set; } = "";
        public string WaterHint { get; private set; } = "";
        public bool SoilHazard => previewSoil.Hazard;
        public bool IsInGame => mode != Mode.Menu;
        public bool IsConnected => lan != null && lan.IsConnected &&
            internetReady && peerId == lan.ConnectionId;
        internal bool InternetWaiting => onlineInvite != null && !internetReady;
        internal bool InternetHost => onlineInvite != null && mode == Mode.Host;
        internal bool InternetFinished { get; private set; }
        internal bool RoomRegistered { get; private set; }
        internal string NetworkName => PublicRoom.Code != null ? "Интернет открыт" : onlineInvite?.LocalRoom == true ? "Комната" : "Интернет";
        internal bool InternetSyncing => peerId != 0 && !internetReady && onlineInvite != null;
        internal ColonyInvite OnlineInvite => onlineInvite;
        internal ColonyPublicRoom PublicRoom { get; } = new ColonyPublicRoom();

        internal void OpenPublicRoom()
        {
            if (InternetHost && RoomRegistered && InternetWaiting && onlineInvite.LocalRoom)
                PublicRoom.Open(onlineInvite);
        }
        public bool IsPlacing { get; private set; }
        public bool IsDemolishing { get; private set; }
        public TerraformMode ActiveTerraform { get; private set; }
        public bool IsTerraforming => ActiveTerraform != TerraformMode.None;
        public bool SnapToGrid { get; private set; }
        public int PlacementTurns { get; private set; }
        public bool SurfaceFoundation { get; private set; }
        public bool IsEscapeMenuOpen { get; private set; }
        public bool CanSaveOrLoad => mode == Mode.Solo || mode == Mode.Host;
        public int SaveSlotCount => WorldSettings != null ? WorldSettings.saveSlotCount : 10;
        public ColonyPerson SelectedPerson => selectedPersonId > 0
            ? State?.logistics.people.Find(person => person.id == selectedPersonId) : null;
        public BuildingKind SelectedBuilding { get; private set; }
        public float ResumeLockedSeconds => mode == Mode.Guest && State != null && State.paused
            ? Mathf.Max(0, guestMayResumeAt - Time.realtimeSinceStartup) : 0;

        private void Awake()
        {
            if (legacyInterface != null)
                legacyInterface.SetActive(false);

            firstNames = LoadNames("Colony/CitizenFirstNames");
            lastNames = LoadNames("Colony/CitizenLastNames");

            Vector3 cellOrigin = grid.CellToWorld(Vector2Int.zero);
            float cellSize = grid.CellToWorld(Vector2Int.right).x - cellOrigin.x;
            terrainSystem = new ColonyTerrainSystem(terrain, worldSettings, transform, cellOrigin.x, cellOrigin.z, cellSize);
            terrainSystem.ApplyLightingSettings();

            cameraMovement = mapCamera.GetComponent<CameraMovement>();
            cameraWasEnabled = cameraMovement.enabled;
            cameraMovement.enabled = false;
            cameraMovement.IsPointerOverInterface = hud.IsOverPanel;
            cameraMovement.CancelMapTool = CancelMapTool;

            ranInBackground = Application.runInBackground;
            Application.runInBackground = true;

            map = new ColonyMapView(grid, terrain, buildingMaterial, transform, terrainSystem);
            glassweavers = new ColonyGlassweavers(terrainSystem, grid, transform);
            cameraMovement.ResolveMovement = map.ResolveCameraMovement;
            cameraMovement.SampleGroundHeight = map.SurfaceHeight;
            cameraMovement.ApplySettings(terrainSystem.Settings);

            if (mapCamera != null)
            {
                mapCamera.farClipPlane = Mathf.Max(mapCamera.farClipPlane, 1800f);
                mapCamera.backgroundColor = terrainSystem.Settings.fogColor;
            }
        }

        public void ToggleQualityPreset()
        {
            if (terrainSystem == null) return;
            TerrainQualityPreset next = terrainSystem.Settings.qualityPreset == TerrainQualityPreset.High
                ? TerrainQualityPreset.Standard
                : TerrainQualityPreset.High;
            terrainSystem.SetQualityPreset(next);
        }

        public void ToggleParallax()
        {
            if (terrainSystem == null) return;
            terrainSystem.SetParallaxEnabled(!terrainSystem.Settings.enableParallaxOcclusion);
        }

        public void StartRange()
        {
            if (mode != Mode.Menu || range != null) return;
            range = new Range.DestructionRange(mapCamera, WorldSettings);
        }

        public void StartSolo(int? customSeed = null)
        {
            Begin(Mode.Solo, ColonyRole.Solo);
            CreateSimulation(customSeed);
        }

        public void StartHost(int port, ColonyRole hostRole) => HostSession(port, hostRole, null);

        internal void HostOnline(int localPort, int publicPort, string address, bool tailscale, ColonyRole hostRole)
        {
            try
            {
                HostSession(localPort, hostRole, ColonyInvite.Create(address, publicPort, tailscale));
            }
            catch (Exception error) when (error is ArgumentException || error is System.Security.Cryptography.CryptographicException)
            {
                Status = "Не удалось создать приглашение. " + error.Message;
            }
        }

        internal void HostRoom(string address, ColonyRole hostRole)
        {
            try
            {
                HostSession(ColonyRoom.Port, hostRole, ColonyRoom.Create(address));
            }
            catch (Exception error) when (error is ArgumentException || error is System.Security.Cryptography.CryptographicException)
            {
                Status = "Не удалось создать комнату. " + error.Message;
            }
        }

        private void HostSession(int port, ColonyRole hostRole, ColonyInvite invite)
        {
            if (hostRole != ColonyRole.Civilian && hostRole != ColonyRole.Military) return;
            Begin(Mode.Host, hostRole);
            try
            {
                onlineInvite = invite;
                lan = ColonyLanSession.Host(port, invite);
                CreateSimulation();
                Status = invite == null ? $"Ожидаем второго игрока на порту {port}." :
                    invite.LocalRoom ? "Регистрация на локальном сервере…" : "Ожидаем второго игрока.";
            }
            catch (Exception error) when (error is SocketException || error is ArgumentException ||
                                          error is InvalidOperationException || error is NotSupportedException)
            {
                Leave();
                Status = "Не удалось открыть сессию. " + error.Message +
                    (invite?.Tailscale == true ? " Проверьте адрес этого компьютера в Tailscale." : "");
            }
        }

        public void Join(string address, int port) => JoinSession(address, port, null);

        internal void JoinOnline(ColonyInvite invite)
        {
            if (invite != null) JoinSession(invite.Host, invite.Port, invite);
        }

        private void JoinSession(string address, int port, ColonyInvite invite)
        {
            Begin(Mode.Guest, ColonyRole.Military);
            try
            {
                onlineInvite = invite;
                lan = ColonyLanSession.Join(address, port, invite);
                Status = "Подключаемся к хосту…";
            }
            catch (Exception error) when (error is SocketException || error is ArgumentException ||
                                          error is InvalidOperationException || error is NotSupportedException)
            {
                Leave();
                Status = "Не удалось подключиться. " + error.Message;
            }
        }

        public void Leave()
        {
            range?.Dispose();
            range = null;
            PublicRoom.Dispose();
            NetworkLayer = -1;
            StopOrders();
            hud.CancelLookup();
            lan?.Dispose();
            lan = null;
            simulation = null;
            State = null;
            peerId = 0;
            onlineInvite = null;
            InternetFinished = false;
            RoomRegistered = false;
            internetReady = false;
            syncDeadline = 0;
            worldRevision = 0;
            guestMayResumeAt = 0;
            guestTerrainSeed = 0;
            rejectionUntil = 0;
            HostInMenu = false;
            hud.CloseRoster();
            hud.CloseSidePanels();
            mode = Mode.Menu;
            Status = "";
            ToolHoverHint = "";
            CloseEscapeMenu(restorePause: false);
            CancelPlacement();
            ClearSelection();
            map?.Reset();
            glassweavers?.Reset();
            grid?.ClearAll();
            if (cameraMovement != null)
            {
                cameraMovement.InputSuspended = false;
                cameraMovement.enabled = false;
            }
            terrainSystem?.SetFogEnabled(false);
        }

        public void SelectBuilding(BuildingKind kind)
        {
            if (State == null || State.ended || !ColonySimulation.CanBuild(Role, kind))
                return;

            StopOrders();
            CancelLink();
            IsDemolishing = false;
            ActiveTerraform = TerraformMode.None;
            map?.HideTerraformPreview();
            SelectedBuilding = kind;
            PlacementTurns = 0;
            SurfaceFoundation = false;
            SoilHint = "";
            IsPlacing = true;
            ToolHoverHint = "";
            ClearSelection();
        }

        public void ToggleDemolition()
        {
            if (State == null || State.ended || Role == ColonyRole.Military)
                return;
            StopOrders();
            bool enable = !IsDemolishing;
            CancelPlacement();
            ClearSelection();
            IsDemolishing = enable;
        }

        public void ToggleTerraform(bool raise)
        {
            if (State == null || State.ended || Role == ColonyRole.Military)
                return;

            StopOrders();
            TerraformMode desired = raise ? TerraformMode.Raise : TerraformMode.Lower;
            bool enable = ActiveTerraform != desired;
            CancelPlacement();
            ClearSelection();
            ActiveTerraform = enable ? desired : TerraformMode.None;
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
            if (!Linking && !IsPlacing && !IsDemolishing && !IsTerraforming)
                return false;
            CancelPlacement();
            ClearSelection();
            return true;
        }

        public void CancelPlacement()
        {
            CancelLink();
            IsDemolishing = false;
            IsPlacing = false;
            SurfaceFoundation = false;
            ActiveTerraform = TerraformMode.None;
            ToolHoverHint = "";
            SoilHint = "";
            map?.HidePreview();
            map?.HideTerraformPreview();
        }

        public void ToggleGrid() => SnapToGrid = !SnapToGrid;

        internal void ToggleFoundation()
        {
            if (!IsPlacing || State == null || State.ended || !ColonySimulation.CanBuild(Role, SelectedBuilding))
                return;
            BuildingPlan plan = ColonyDevelopment.GetBuilding(SelectedBuilding);
            if (SurfaceFoundation || State.HasResearch(plan.SurfaceDrawing))
                SurfaceFoundation = !SurfaceFoundation;
        }

        internal void InspectOccupant(int buildingId, int personId)
        {
            if (State == null || !State.logistics.people.Exists(p => p.id == personId && p.insideBuildingId == buildingId))
                return;
            selectedBuildingId = -1;
            selectedPersonId = personId;
        }

        public void ClearSelection()
        {
            selectedPersonId = 0;
            selectedBuildingId = -1;
        }

        public void OpenEscapeMenu()
        {
            if (!IsInGame || State == null || IsEscapeMenuOpen)
                return;

            IsEscapeMenuOpen = true;
            CancelPlacement();
            ClearSelection();
            hud.OnOpenEscapeMenu(this);
            if (mode == Mode.Host && IsConnected) SendWorld();
            if (cameraMovement != null)
                cameraMovement.InputSuspended = true;
        }

        public void CloseEscapeMenu(bool restorePause = true)
        {
            if (!IsEscapeMenuOpen)
                return;

            IsEscapeMenuOpen = false;
            hud.OnCloseEscapeMenu();
            if (cameraMovement != null)
                cameraMovement.InputSuspended = false;
            // The menu freezes the host's clock independently of the shared pause.
            if (restorePause && mode == Mode.Host && IsConnected) SendWorld();
        }

        public bool SaveToSlot(int slotNumber, out string message, string overrideDirectory = null)
        {
            if (State == null || simulation == null || terrainSystem == null || !terrainSystem.IsGenerated)
            {
                message = "Нет активной игры для сохранения.";
                return false;
            }
            if (!CanSaveOrLoad)
            {
                message = "Сохранять игру может только одиночный игрок или хост.";
                return false;
            }

            int ticksPerDay = ColonySimulation.TicksPerDay;
            Vector3 camPos = mapCamera != null ? mapCamera.transform.position : Vector3.zero;
            float camYaw = cameraMovement != null ? cameraMovement.Yaw : 0f;
            float camPitch = cameraMovement != null ? cameraMovement.Pitch : 53f;

            var saveData = new ColonySaveData
            {
                saveFormatVersion = ColonySaveSystem.CurrentFormatVersion,
                gameDay = State.tick / ticksPerDay + 1,
                gameTickInDay = State.tick % ticksPerDay + 1,
                population = State.population,
                buildingCount = State.buildings.Count,
                terrainSeed = terrainSystem.Seed,
                riverLayout = terrainSystem.RiverLayout,
                terrainGeneratorVersion = terrainSystem.GeneratorVersion,
                baseHeightChecksumHex = terrainSystem.BaseHeightChecksum.ToString("X16"),
                terrainDeltas = terrainSystem.ExportTerrainDeltas(),
                exploredVisibilityCenters = terrainSystem.ExportVisibilityCenters(),
                colonyState = State,
                simulationSnapshot = simulation.CaptureRuntimeSnapshot(),
                timeToTick = timeToTick,
                timeSinceMovementStep = timeSinceMovementStep,
                pausedState = State.paused,
                cameraX = camPos.x,
                cameraY = camPos.y,
                cameraZ = camPos.z,
                cameraYaw = camYaw,
                cameraPitch = camPitch
            };

            if (!ColonySaveSystem.TrySaveSlot(slotNumber, saveData, out string error, overrideDirectory))
            {
                message = error;
                return false;
            }

            message = $"Игра сохранена в слот {slotNumber}.";
            Status = message;
            return true;
        }

        public bool LoadFromSlot(int slotNumber, out string message, string overrideDirectory = null)
        {
            if (IsInGame && !CanSaveOrLoad)
            {
                message = "Загружать игру может только одиночный игрок или хост.";
                return false;
            }

            int expectedGenVersion = terrainSystem != null ? terrainSystem.GeneratorVersion : WorldSettings.generatorVersion;
            if (!ColonySaveSystem.TryLoadSlot(slotNumber, expectedGenVersion, out ColonySaveData loaded, out string error, overrideDirectory))
            {
                message = error;
                Status = error;
                return false;
            }

            try
            {
                // If loading directly from the Main Menu after reopening the game, initialize Solo mode cleanly.
                if (!IsInGame)
                    Begin(Mode.Solo, ColonyRole.Solo);

                NetworkLayer = -1;
                StopOrders();
                hud.CloseRoster();
                hud.CloseSidePanels();
                CancelPlacement();
                ClearSelection();
                map.Reset();
                grid.ClearAll();

                SetupTerrain(loaded.terrainSeed, loaded.terrainDeltas, loaded.riverLayout, loaded.colonyState);
                terrainSystem.SetFogEnabled(true);
                map.SetExtraExploredCenters(loaded.exploredVisibilityCenters);

                if (!string.IsNullOrEmpty(loaded.baseHeightChecksumHex) &&
                    !string.Equals(loaded.baseHeightChecksumHex, terrainSystem.BaseHeightChecksum.ToString("X16"), StringComparison.OrdinalIgnoreCase))
                {
                    Debug.LogWarning($"ColonySave: terrain checksum mismatch for seed {loaded.terrainSeed}.");
                }

                simulation = ColonySimulation.RestoreFromSave(loaded.colonyState, loaded.simulationSnapshot, firstNames, lastNames, terrainSystem);
                State = simulation.State;
                State.paused = loaded.pausedState;
                guestMayResumeAt = 0;
                timeToTick = Mathf.Clamp(loaded.timeToTick, 0f, TickDuration);
                timeSinceMovementStep = Mathf.Clamp(loaded.timeSinceMovementStep, 0f, MovementStep * 4f);

                // Acknowledgments for an older world must never resume a newly loaded game.
                if (mode == Mode.Host)
                {
                    worldRevision++;
                    internetReady = false;
                    syncDeadline = Time.realtimeSinceStartup + 120f;
                }
                CloseEscapeMenu(restorePause: false);
                PresentState();
                if (mode == Mode.Host && peerId != 0) SendWorld();

                if (cameraMovement != null)
                {
                    cameraMovement.enabled = cameraWasEnabled;
                    cameraMovement.ApplySettings(terrainSystem.Settings);
                    cameraMovement.SetPose(new Vector3(loaded.cameraX, loaded.cameraY, loaded.cameraZ), loaded.cameraYaw, loaded.cameraPitch);
                }

                message = $"Загружено сохранение из ячейки {slotNumber}.";
                Status = message;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                message = "Ошибка при восстановлении мира: " + ex.Message;
                Status = message;
                return false;
            }
        }

        public void Send(ColonyCommand command)
        {
            if (State == null || InternetWaiting || HostInMenu)
                return;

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

        private void CreateSimulation(int? customSeed = null)
        {
            int seed = customSeed ?? terrainSystem.ChooseNewSeed();
            SetupTerrain(seed, null);

            simulation = new ColonySimulation(firstNames, lastNames, terrainSystem);
            State = simulation.State;
            PositionCameraAtStart();
            map.Render(State);
        }

        private void SetupTerrain(int seed, IReadOnlyList<TerrainDeltaEntry> deltas,
            int riverLayout = 0, ColonyState existingColony = null, bool preserveFauna = false)
        {
            Vector3 landingWorld = grid.CellToWorld(new Vector2Int(ColonyLogistics.LandingX, ColonyLogistics.LandingZ));
            terrainSystem.Generate(seed, new Vector2(landingWorld.x, landingWorld.z), deltas, riverLayout, existingColony);
            if (!preserveFauna)
                glassweavers.Reset();

            Vector2 playableMin = terrainSystem.PlayableWorldMin;
            Vector2 playableMax = terrainSystem.PlayableWorldMax;
            Vector2Int minCell = grid.WorldToCell(new Vector3(playableMin.x, 0f, playableMin.y));
            Vector2Int maxCell = grid.WorldToCell(new Vector3(playableMax.x, 0f, playableMax.y));
            grid.SetPlayableBounds(minCell.x, maxCell.x, minCell.y, maxCell.y);

            if (cameraMovement != null)
            {
                cameraMovement.ApplySettings(terrainSystem.Settings);
                float maxCamWorldY = Mathf.Max(terrainSystem.StartElevation + 140f, terrainSystem.MaxTerrainHeight - 65f);
                cameraMovement.SetBounds(terrainSystem.CameraWorldMin, terrainSystem.CameraWorldMax, maxCamWorldY);
            }

            map.RefreshTerrainAnchors();
        }

        private void PositionCameraAtStart()
        {
            Vector2 start = terrainSystem.StartWorldPos;
            float startY = terrainSystem.StartElevation;
            Vector3 camPos = new Vector3(start.x - 2.5f, startY + 23f, start.y - 16.5f);
            if (cameraMovement != null)
                cameraMovement.SetPose(camPos, 0f, 53f);
            else if (mapCamera != null)
                mapCamera.transform.SetPositionAndRotation(camPos, Quaternion.Euler(53f, 0f, 0f));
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
            if (command.kind == CommandKind.Terraform)
                return ApplyTerraformCommand(role, command, out error);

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

            guestMayResumeAt = requestPause && mode == Mode.Host && role == Role ? now + PauseReservation : 0;
            return true;
        }

        private bool ApplyTerraformCommand(ColonyRole role, ColonyCommand command, out string error)
        {
            error = "";
            if (role != ColonyRole.Civilian && role != ColonyRole.Solo)
            {
                error = "Изменение рельефа недоступно вашей роли.";
                return false;
            }
            if (State.ended)
            {
                error = "Сессия завершена.";
                return false;
            }
            if (!terrainSystem.ValidateTerraform(command.positionX, command.positionZ, command.value, State.buildings, out error))
                return false;

            if (!terrainSystem.Terraform(command.positionX, command.positionZ, command.value,
                State.soil, appliedSoil, true))
            {
                error = "Рельеф на этом участке не изменился.";
                return false;
            }

            simulation.NotifyTerrainChanged(appliedSoil);
            map.RefreshTerrainAnchors();
            return true;
        }

        private void PresentState()
        {
            map.Render(State);
            if (mode == Mode.Host && IsConnected) SendWorld();
        }

        private void SendWorld()
        {
            SendMessage(new SessionMessage
            {
                kind = MessageKind.Snapshot,
                worldRevision = worldRevision,
                state = State,
                hostInMenu = IsEscapeMenuOpen,
                guestRole = GuestRole,
                resumeLockSeconds = Mathf.Max(0, guestMayResumeAt - Time.realtimeSinceStartup),
                terrainSeed = terrainSystem.Seed,
                riverLayout = terrainSystem.RiverLayout,
                terrainDeltas = terrainSystem.ExportTerrainDeltas()
            });
        }

        private void SendMessage(SessionMessage message)
        {
            message.version = ProtocolVersion;
            if (peerId == 0) return;
            message.worldRevision = worldRevision;
            lan.Send(JsonUtility.ToJson(message), message.kind == MessageKind.Snapshot, peerId);
        }

        private void Update()
        {
            if (range != null)
            {
                if (!range.Step()) Leave();
                return;
            }
            hud.PollLookup();
            PublicRoom.Poll(onlineInvite);
            PollSession();
            if (InternetWaiting && !IsEscapeMenuOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (InternetHost) OpenEscapeMenu();
                    else Leave();
                }
                return;
            }
            if (State == null)
                return;

            glassweavers.Prepare(State);

            if (HandleEscapeKey())
                return;

            if (IsEscapeMenuOpen)
            {
                map.HidePreview();
                map.HideTerraformPreview();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Space) && !State.ended && (mode == Mode.Solo || IsConnected))
                Send(new ColonyCommand { kind = CommandKind.TogglePause });

            if (!HostInMenu && !State.paused && !State.ended && (mode == Mode.Solo || IsConnected))
            {
                float elapsed = Mathf.Min(Time.unscaledDeltaTime, MovementStep * 4f);
                if (simulation != null)
                    AdvanceSimulation(elapsed);

                if (!State.ended)
                {
                    map.AnimatePeople(elapsed);
                    glassweavers.Advance(elapsed);
                }
            }

            UpdateMapInput();
            map.ShowPersonSelection(selectedPersonId);
        }

        private bool HandleEscapeKey()
        {
            if (!Input.GetKeyDown(KeyCode.Escape))
                return false;

            // If CameraMovement already consumed Escape this frame to stop free rotation, do nothing else.
            if (cameraMovement != null && cameraMovement.ConsumedEscapeThisFrame)
                return true;

            if (IsEscapeMenuOpen)
            {
                if (!hud.TryStepBackEscapeMenu())
                    CloseEscapeMenu();
                return true;
            }

            if (hud.IsResearchOpen)
            {
                hud.CloseResearch();
                return true;
            }

            if (hud.CloseRoster()) return true;
            if (OrdersMode) { StopOrders(); return true; }

            // First press cancels active tool or selection (preserving existing Escape behavior).
            if (Linking || IsPlacing || IsDemolishing || IsTerraforming || selectedPersonId > 0 || selectedBuildingId != -1)
            {
                CancelPlacement();
                ClearSelection();
                return true;
            }

            if (hud.CloseSidePanels()) return true;

            // Nothing to cancel -> open Escape Save/Load pause menu.
            OpenEscapeMenu();
            return true;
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
            {
                rejectionUntil = 0;
                Status = message;
            }

            if (rejectionUntil > 0 && Time.realtimeSinceStartup >= rejectionUntil)
            {
                rejectionUntil = 0;
                Status = "";
            }
            // Direct LAN and invitations both require a ready acknowledgment for the current world.
            {
                InternetFinished = lan.Finished;
                RoomRegistered = lan.RoomRegistered;
                int current = lan.ActiveConnection;
                if (peerId != current)
                {
                    peerId = current;
                    HostInMenu = false;
                    rejectionUntil = 0;
                    internetReady = false;
                    StopOrders();
                    CancelPlacement();
                    ClearSelection();
                    hud.CloseRoster();
                    hud.CloseResearch();
                    hud.CloseSidePanels();
                    if (current == 0)
                    {
                        if (mode == Mode.Guest) CloseEscapeMenu(restorePause: false);
                        return;
                    }
                    syncDeadline = Time.realtimeSinceStartup + 120f;
                    if (mode == Mode.Host) SendWorld();
                }
                if (current == 0) return;
                if (!internetReady && Time.realtimeSinceStartup > syncDeadline)
                {
                    lan.Drop(current, "Время синхронизации истекло. Подключитесь снова.");
                    return;
                }
            }
            for (int count = 0; count < 32 && lan.TryRead(out string payload, peerId); count++)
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
                lan.Drop(peerId, Status);
                return;
            }

            if (message == null || message.version != ProtocolVersion)
            {
                if (mode == Mode.Host && IsConnected)
                    SendMessage(new SessionMessage { kind = MessageKind.Rejection, error = "Версии игры не совпадают." });
                Status = "Версии игры не совпадают.";
                lan.Drop(peerId, Status);
                return;
            }

            if (mode == Mode.Host)
            {
                if (message.worldRevision != worldRevision) return;
                if (message.kind == MessageKind.Ready && !internetReady)
                {
                    internetReady = true;
                    Status = "";
                    // An Esc menu may have opened or closed during the initial transfer.
                    SendWorld();
                    return;
                }
                if (!IsConnected) return;
            }

            if (mode == Mode.Host && message.kind == MessageKind.Order && message.command != null)
            {
                if (IsEscapeMenuOpen)
                    SendMessage(new SessionMessage { kind = MessageKind.Rejection, error = "Хост открыл меню. Повторите приказ после закрытия." });
                else if (TryApply(GuestRole, message.command, out string error))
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
                    bool newWorld = !internetReady || message.worldRevision != worldRevision;
                    if (newWorld && State != null)
                    {
                        StopOrders();
                        CancelPlacement();
                        ClearSelection();
                        hud.CloseRoster();
                        hud.CloseResearch();
                        hud.CloseSidePanels();
                        CloseEscapeMenu(restorePause: false);
                        map.Reset();
                        grid.ClearAll();
                    }
                    if (newWorld || State == null || guestTerrainSeed != message.terrainSeed || terrainSystem.RiverLayout != message.riverLayout ||
                        State.soil.terrainRevision != message.state.soil.terrainRevision ||
                        (message.terrainDeltas != null && message.terrainDeltas.Count != terrainSystem.ModifiedVertexCount))
                    {
                        bool firstInit = State == null || newWorld;
                        bool preserveFauna = !firstInit && guestTerrainSeed == message.terrainSeed &&
                            terrainSystem.RiverLayout == message.riverLayout;
                        guestTerrainSeed = message.terrainSeed;
                        SetupTerrain(message.terrainSeed, message.terrainDeltas, message.riverLayout,
                            preserveFauna: preserveFauna);
                        if (firstInit)
                            PositionCameraAtStart();
                    }
                    Role = message.guestRole;
                    State = message.state;
                    guestMayResumeAt = Time.realtimeSinceStartup + message.resumeLockSeconds;
                    HostInMenu = message.hostInMenu;
                    if (newWorld) rejectionUntil = 0;
                    if (rejectionUntil == 0) Status = "";
                    map.Render(State);
                    if (newWorld)
                    {
                        worldRevision = message.worldRevision;
                        SendMessage(new SessionMessage { kind = MessageKind.Ready });
                        internetReady = true;
                    }
                }
                else if (message.kind == MessageKind.Rejection && !string.IsNullOrEmpty(message.error))
                {
                    if (message.worldRevision != worldRevision) return;
                    rejectionUntil = Time.realtimeSinceStartup + 5f;
                    Status = message.error;
                }
            }
        }

        private void UpdateMapInput()
        {
            SoilHint = "";
            WaterHint = "";
            if (cameraMovement.IsFreelyRotating)
            {
                map.HidePreview();
                map.HideTerraformPreview();
                ToolHoverHint = "";
                return;
            }

            if (Linking)
            {
                if (!hud.IsResearchOpen && !hud.IsRosterOpen) LinkInput();
                return;
            }
            if (!hud.IsResearchOpen && !hud.IsRosterOpen && !State.ended && Role != ColonyRole.Civilian &&
                Input.GetKeyDown(KeyCode.B)) ToggleOrders();
            if (OrdersMode)
            {
                if (State.ended) StopOrders();
                else UpdateOrders();
                return;
            }

            if (IsPlacing && !State.ended && !hud.IsResearchOpen && !hud.IsRosterOpen)
            {
                if (Input.GetKeyDown(KeyCode.R))
                    PlacementTurns = (PlacementTurns + 1) % 4;
                if (Input.GetKeyDown(KeyCode.F))
                    ToggleFoundation();
            }

            Vector3 pointer = Input.mousePosition;
            if (hud.IsOverPanel(pointer))
            {
                map.HidePreview();
                map.HideTerraformPreview();
                ToolHoverHint = "";
                return;
            }

            Ray ray = mapCamera.ScreenPointToRay(pointer);
            bool clicked = Input.GetMouseButtonDown(0);

            if (IsDemolishing)
            {
                map.HidePreview();
                map.HideTerraformPreview();
                if (State.ended)
                    CancelMapTool();
                else if (clicked)
                {
                    map.Pick(ray, out _, out int id);
                    selectedBuildingId = id > 0 ? id : -1;
                }
                return;
            }

            if (IsTerraforming)
            {
                if (State.ended)
                {
                    CancelMapTool();
                    return;
                }
                if (!map.TryPickWorldPoint(ray, out Vector3 hitPos))
                {
                    map.HideTerraformPreview();
                    ToolHoverHint = "Укажите видимый участок земли в пределах 500 м от построек.";
                    return;
                }

                int dir = ActiveTerraform == TerraformMode.Raise ? 1 : -1;
                bool valid = terrainSystem.ValidateTerraform(hitPos.x, hitPos.z, dir, State.buildings, out string reason);
                if (valid && !terrainSystem.Terraform(hitPos.x, hitPos.z, dir, State.soil, previewSoil, false))
                {
                    valid = false;
                    reason = "Рельеф на этом участке не изменится.";
                }
                ToolHoverHint = valid ? "" : reason;
                map.ShowTerraformPreview(hitPos, terrainSystem.Settings.terraformBrushSize, dir > 0, valid);
                if (valid)
                {
                    SoilHint = previewSoil.Describe(State);
                    map.ShowSoilPreview(previewSoil);
                }

                if (clicked)
                {
                    if (valid)
                    {
                        Send(new ColonyCommand
                        {
                            kind = CommandKind.Terraform,
                            value = dir,
                            positionX = hitPos.x,
                            positionZ = hitPos.z
                        });
                    }
                    else
                    {
                        Status = reason;
                    }
                }
                return;
            }

            if (clicked)
            {
                map.Pick(ray, out selectedPersonId, out selectedBuildingId);
                if (!State.ended && !IsPlacing && Role == ColonyRole.Military && SelectedPerson is ColonyPerson soldier && soldier.Serving)
                {
                    ToggleOrders();
                    if (OrdersMode) PickUnit(soldier);
                    return;
                }
                if ((InspectedBuilding != null && !ColonySimulation.CanBuild(Role, InspectedBuilding.kind)) ||
                    (InspectingLanding && Role == ColonyRole.Military))
                {
                    ClearSelection();
                    return;
                }
                if (selectedPersonId > 0 || selectedBuildingId != -1)
                {
                    CancelPlacement();
                    return;
                }
            }

            if (!IsPlacing)
            {
                ToolHoverHint = "";
                return;
            }
            if (State.ended)
            {
                CancelPlacement();
                return;
            }
            if (!map.TryPickPosition(ray, SelectedBuilding, SnapToGrid, PlacementTurns, out ColonyFootprint footprint))
            {
                map.HidePreview();
                ToolHoverHint = "Место недоступно или скрыто туманом.";
                return;
            }

            string placementError = ColonyDevelopment.PlacementError(State, SelectedBuilding, footprint,
                SurfaceFoundation, terrainSystem);
            bool canPlace = placementError == null;
            ToolHoverHint = placementError ?? "";
            map.ShowPreview(footprint, SelectedBuilding, canPlace, SurfaceFoundation);
            if (canPlace)
            {
                BuildingPlan plan = ColonyDevelopment.GetBuilding(SelectedBuilding);
                if (SelectedBuilding == BuildingKind.Quarry)
                    WaterHint = terrainSystem.RiverDistance(footprint);
                int depth = plan.CutDepthCm(SurfaceFoundation);
                previewSoil.Foundation(State.soil, terrainSystem, footprint, depth);
                string baseInfo = SurfaceFoundation ? $"{plan.SurfaceName} · +{plan.ExtraWork} чел.·с" : $"Выемка {depth} см";
                SoilHint = $"{baseInfo} · {previewSoil.Describe(State)}";
                if (previewSoil.Hazard)
                    SoilHint += State.HasResearch(plan.SurfaceDrawing)
                        ? " · F — без выемки"
                        : $" · без выемки по чертежу «{ColonyDevelopment.GetResearch(plan.SurfaceDrawing).Name}»";
                if (SelectedBuilding == BuildingKind.Quarry || SelectedBuilding == BuildingKind.Outpost)
                {
                    Settlement vein = State.border.VeinAt(footprint);
                    if (vein != null) SoilHint += SelectedBuilding == BuildingKind.Quarry
                        ? $" · Жила {vein.oreLeft} · " + (vein.ActiveVein ? "+2 сырья" : vein.VeinStatus)
                        : $" · Охват жилы {vein.veinX}, {vein.veinZ}";
                }
                map.ShowSoilPreview(previewSoil);
            }
            if (clicked)
                Send(new ColonyCommand
                {
                    kind = CommandKind.Place,
                    building = SelectedBuilding,
                    surfaceFoundation = SurfaceFoundation,
                    quarterTurns = PlacementTurns,
                    x = Mathf.FloorToInt(footprint.X),
                    z = Mathf.FloorToInt(footprint.Z),
                    freePlacement = !SnapToGrid,
                    positionX = footprint.X,
                    positionZ = footprint.Z
                });
        }

        private void OnGUI()
        {
            if (range != null)
            {
                range.Draw();
                return;
            }
            hud.Draw(this);
            // Ctrl selects rows in a roster and otherwise adjusts camera height.
            if (cameraMovement != null)
                cameraMovement.InputSuspended = InternetWaiting || hud.IsRosterOpen || hud.IsResearchOpen || IsEscapeMenuOpen;
        }

        private void OnDestroy()
        {
            range?.Dispose();
            PublicRoom.Dispose();
            hud.CancelLookup();
            lan?.Dispose();
            glassweavers?.Reset();
            map?.Dispose();
            terrainSystem?.Dispose();
            if (cameraMovement != null)
            {
                cameraMovement.GivingOrders = false;
                cameraMovement.IsPointerOverInterface = null;
                cameraMovement.CancelMapTool = null;
                cameraMovement.ResolveMovement = null;
                cameraMovement.SampleGroundHeight = null;
                cameraMovement.InputSuspended = false;
                cameraMovement.enabled = cameraWasEnabled;
            }
            if (legacyInterface != null)
                legacyInterface.SetActive(true);
            Application.runInBackground = ranInBackground;
        }
    }
}
