using UnityEngine;

public class CameraMovement : MonoBehaviour
{
    [Header("Movement")]
    [SerializeField] float moveSpeed = 25f;
    [SerializeField] float dragSpeed = 0.6f;

    [Header("Zoom")]
    [SerializeField] float zoomSpeed = 420f;
    [SerializeField] float maxHeight = 80f;

    [Header("Rotation")]
    [SerializeField] float rotationSpeed = 140f;
    [SerializeField] float minPitch = 35f;
    [SerializeField] float maxPitch = 75f;

    [Header("Map Bounds")]
    [SerializeField] Vector2 minBounds = new Vector2(-200, -200);
    [SerializeField] Vector2 maxBounds = new Vector2(200, 200);

    float yaw;
    float pitch;
    CursorLockMode previousCursorLock;
    bool previousCursorVisibility;

    public System.Func<Vector2, bool> IsPointerOverInterface { get; set; }
    public System.Func<Vector3, Vector3, Vector3> ResolveMovement { get; set; }
    public System.Func<bool> CancelMapTool { get; set; }
    public bool IsFreelyRotating { get; private set; }

    void Start()
    {
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = angles.x;
    }

    void Update()
    {
        Vector3 start = transform.position;
        bool usePointer = IsPointerOverInterface?.Invoke(Input.mousePosition) != true;
        UpdateRotationMode(usePointer);
        MoveWithKeyboard();
        if (usePointer && !IsFreelyRotating)
            DragWithMiddleMouse();
        RotateCamera();
        if (usePointer && !IsFreelyRotating)
            ZoomCamera();
        ClampPosition(start);
    }

    void UpdateRotationMode(bool usePointer)
    {
        if (IsFreelyRotating && (Input.GetKeyDown(KeyCode.Escape) || Cursor.lockState != CursorLockMode.Locked))
        {
            StopFreeRotation();
            return;
        }
        if (!Input.GetMouseButtonDown(1))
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

    void MoveWithKeyboard()
    {
        float horizontal = Input.GetAxisRaw("Horizontal");
        float vertical = Input.GetAxisRaw("Vertical");

        Vector3 forward = transform.forward;
        Vector3 right = transform.right;
        forward.y = 0;
        right.y = 0;

        bool raise = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool lower = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        float height = (raise ? 1f : 0f) - (lower ? 1f : 0f);
        Vector3 direction = forward.normalized * vertical + right.normalized * horizontal + Vector3.up * height;
        transform.position += direction * moveSpeed * Time.deltaTime;
    }

    void DragWithMiddleMouse()
    {
        if (!Input.GetMouseButton(2))
            return;

        float x = -Input.GetAxis("Mouse X") * dragSpeed;
        float z = -Input.GetAxis("Mouse Y") * dragSpeed;

        Vector3 right = transform.right;
        Vector3 forward = transform.forward;
        right.y = 0;
        forward.y = 0;
        transform.position += right.normalized * x + forward.normalized * z;
    }

    void RotateCamera()
    {
        float turn = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
        float tilt = 0f;
        if (IsFreelyRotating)
        {
            turn += Input.GetAxis("Mouse X");
            tilt = -Input.GetAxis("Mouse Y");
        }
        if (turn == 0f && tilt == 0f)
            return;

        float step = rotationSpeed * Time.deltaTime;
        yaw = Mathf.Repeat(yaw + turn * step, 360f);
        pitch = Mathf.Clamp(pitch + tilt * step, minPitch, maxPitch);
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    void ZoomCamera()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        transform.position += transform.forward * scroll * zoomSpeed * Time.deltaTime;
    }

    void ClampPosition(Vector3 start)
    {
        Vector3 position = transform.position;
        position.x = Mathf.Clamp(position.x, minBounds.x, maxBounds.x);
        position.y = Mathf.Min(position.y, maxHeight);
        position.z = Mathf.Clamp(position.z, minBounds.y, maxBounds.y);
        transform.position = ResolveMovement != null ? ResolveMovement(start, position) : position;
    }

    // Construction and LAN snapshots may change the surface after Update.
    void LateUpdate()
    {
        if (ResolveMovement != null)
            transform.position = ResolveMovement(transform.position, transform.position);
    }
}
