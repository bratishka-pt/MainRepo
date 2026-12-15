using UnityEngine;
using ColonyPrototype;

public class CameraMovement : MonoBehaviour
{
    [Header("Movement")]
    [SerializeField] float moveSpeed = 48f;
    [SerializeField] float dragSpeed = 1.15f;

    [Header("Zoom")]
    [SerializeField] float zoomSpeed = 75f;
    [SerializeField] float maxHeight = 120f;
    [SerializeField] float maxAbsoluteHeight = 250f;
    [SerializeField] float minGroundClearance = 1.6f;

    [Header("Rotation")]
    [SerializeField] float rotationSpeed = 230f;
    [SerializeField] float minPitch = -82f;
    [SerializeField] float maxPitch = 82f;

    [Header("Map Bounds")]
    [SerializeField] Vector2 minBounds = new Vector2(-2150, -2150);
    [SerializeField] Vector2 maxBounds = new Vector2(2250, 2250);

    float yaw;
    float pitch;
    CursorLockMode previousCursorLock;
    bool previousCursorVisibility;
    int escapeConsumedFrame = -1;

    public System.Func<Vector2, bool> IsPointerOverInterface { get; set; }
    public System.Func<Vector3, Vector3, Vector3> ResolveMovement { get; set; }
    public System.Func<Vector3, float> SampleGroundHeight { get; set; }
    public System.Func<bool> CancelMapTool { get; set; }
    public bool GivingOrders { get; set; }
    public bool InputSuspended { get; set; }
    public bool IsFreelyRotating { get; private set; }
    public bool ConsumedEscapeThisFrame => escapeConsumedFrame == Time.frameCount;
    public float Yaw => yaw;
    public float Pitch => pitch;
    public float MoveSpeed => moveSpeed;
    public float ZoomSpeed => zoomSpeed;
    public float MinPitch => minPitch;
    public float MaxPitch => maxPitch;

    public void ApplySettings(ColonyWorldSettings settings)
    {
        if (settings == null)
            return;
        moveSpeed = Mathf.Max(5f, settings.cameraMoveSpeed);
        dragSpeed = Mathf.Max(0.1f, settings.cameraDragSpeed);
        rotationSpeed = Mathf.Max(20f, settings.cameraRotationSpeed);
        zoomSpeed = Mathf.Max(5f, settings.cameraZoomSpeed);
        minPitch = Mathf.Clamp(settings.cameraMinPitch, -86f, 0f);
        maxPitch = Mathf.Clamp(settings.cameraMaxPitch, 30f, 86f);
        maxHeight = Mathf.Max(20f, settings.cameraMaxHeightAboveGround);
        minGroundClearance = Mathf.Max(0.5f, settings.cameraMinGroundClearance);
    }

    public void SetBounds(Vector2 min, Vector2 max, float maxWorldHeight = 250f)
    {
        minBounds = min;
        maxBounds = max;
        maxAbsoluteHeight = maxWorldHeight;
    }

    public void SetPose(Vector3 position, float newYaw, float newPitch)
    {
        StopFreeRotation();
        yaw = Mathf.Repeat(newYaw, 360f);
        pitch = Mathf.Clamp(NormalizeSignedAngle(newPitch), minPitch, maxPitch);
        transform.SetPositionAndRotation(position, Quaternion.Euler(pitch, yaw, 0f));
        ClampPosition(position);
    }

    void Start()
    {
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = Mathf.Clamp(NormalizeSignedAngle(angles.x), minPitch, maxPitch);
    }

    void Update()
    {
        if (InputSuspended)
        {
            StopFreeRotation();
            return;
        }

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        Vector3 start = transform.position;
        bool usePointer = IsPointerOverInterface?.Invoke(Input.mousePosition) != true;
        UpdateRotationMode(usePointer);
        MoveWithKeyboard(dt);
        if (usePointer && !IsFreelyRotating)
            DragWithMiddleMouse();
        RotateCamera(dt);
        if (usePointer && !IsFreelyRotating)
            ZoomCamera();
        ClampPosition(start);
    }

    void UpdateRotationMode(bool usePointer)
    {
        if (IsFreelyRotating && (Input.GetKeyDown(KeyCode.Escape) || Cursor.lockState != CursorLockMode.Locked))
        {
            if (Input.GetKeyDown(KeyCode.Escape))
                escapeConsumedFrame = Time.frameCount;
            StopFreeRotation();
            return;
        }
        if (GivingOrders || !Input.GetMouseButtonDown(1))
            return;

        if (IsFreelyRotating)
            StopFreeRotation();
        else if (usePointer && CancelMapTool?.Invoke() != true)
        {
            previousCursorLock = Cursor.lockState;
            previousCursorVisibility = Cursor.visible;
            IsFreelyRotating = true;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    void StopFreeRotation()
    {
        if (!IsFreelyRotating)
            return;

        IsFreelyRotating = false;
        Cursor.lockState = previousCursorLock;
        Cursor.visible = previousCursorVisibility;
    }

    void OnDisable() => StopFreeRotation();

    void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
            StopFreeRotation();
    }

    void MoveWithKeyboard(float dt)
    {
        float horizontal = Input.GetAxisRaw("Horizontal");
        float vertical = Input.GetAxisRaw("Vertical");

        // Project yaw onto XZ plane so WASD stays horizontal even when looking straight up at the sky.
        Quaternion yawOnly = Quaternion.Euler(0f, yaw, 0f);
        Vector3 forward = yawOnly * Vector3.forward;
        Vector3 right = yawOnly * Vector3.right;

        bool raise = !GivingOrders && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
        bool lower = !GivingOrders && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));
        float height = (raise ? 1f : 0f) - (lower ? 1f : 0f);
        Vector3 direction = forward * vertical + right * horizontal + Vector3.up * height;
        if (direction.sqrMagnitude > 1f)
            direction.Normalize();
        transform.position += direction * moveSpeed * dt;
    }

    void DragWithMiddleMouse()
    {
        if (!Input.GetMouseButton(2))
            return;

        float x = -Input.GetAxis("Mouse X") * dragSpeed;
        float z = -Input.GetAxis("Mouse Y") * dragSpeed;

        Quaternion yawOnly = Quaternion.Euler(0f, yaw, 0f);
        Vector3 right = yawOnly * Vector3.right;
        Vector3 forward = yawOnly * Vector3.forward;
        transform.position += right * x + forward * z;
    }

    void RotateCamera(float dt)
    {
        float keyTurn = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
        float mouseTurn = 0f;
        float mouseTilt = 0f;
        if (IsFreelyRotating)
        {
            mouseTurn = Input.GetAxis("Mouse X");
            mouseTilt = -Input.GetAxis("Mouse Y");
        }
        if (keyTurn == 0f && mouseTurn == 0f && mouseTilt == 0f)
            return;

        float keyStep = rotationSpeed * dt;
        // Mouse delta is per-frame; scale cleanly by rotationSpeed so look responsiveness matches speed settings.
        float mouseScale = rotationSpeed * 0.015f;
        yaw = Mathf.Repeat(yaw + keyTurn * keyStep + mouseTurn * mouseScale, 360f);
        pitch = Mathf.Clamp(pitch + mouseTilt * mouseScale, minPitch, maxPitch);
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    void ZoomCamera()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) < 0.0001f)
            return;

        // ScrollWheel is already a discrete notch delta (~0.1 per click), so do not multiply by deltaTime.
        transform.position += transform.forward * (scroll * zoomSpeed);
    }

    void ClampPosition(Vector3 start)
    {
        Vector3 position = transform.position;
        position.x = Mathf.Clamp(position.x, minBounds.x, maxBounds.x);
        position.z = Mathf.Clamp(position.z, minBounds.y, maxBounds.y);
        float groundY = SampleGroundHeight != null ? SampleGroundHeight(position) : 0f;
        float ceiling = Mathf.Min(groundY + maxHeight, maxAbsoluteHeight);
        position.y = Mathf.Clamp(position.y, groundY + minGroundClearance, Mathf.Max(groundY + minGroundClearance, ceiling));
        transform.position = ResolveMovement != null ? ResolveMovement(start, position) : position;
    }

    // Construction and LAN snapshots may change the surface after Update.
    void LateUpdate()
    {
        if (ResolveMovement != null)
            transform.position = ResolveMovement(transform.position, transform.position);
    }

    private static float NormalizeSignedAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        if (angle < -180f) angle += 360f;
        return angle;
    }
}
