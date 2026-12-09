using UnityEngine;

public class CameraMovement : MonoBehaviour
{
    [Header("Movement")]
    [SerializeField] float moveSpeed = 25f;
    [SerializeField] float fastMultiplier = 2.5f;
    [SerializeField] float dragSpeed = 0.6f;

    [Header("Zoom")]
    [SerializeField] float zoomSpeed = 800f;
    [SerializeField] float minHeight = 12f;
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

    public System.Func<Vector2, bool> IsPointerOverInterface { get; set; }

    void Start()
    {
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = angles.x;
    }

    void Update()
    {
        bool usePointer = IsPointerOverInterface?.Invoke(Input.mousePosition) != true;
        MoveWithKeyboard();
        if (usePointer)
            DragWithMiddleMouse();
        RotateCamera(usePointer);
        if (usePointer)
            ZoomCamera();
        ClampPosition();
    }

    void MoveWithKeyboard()
    {
        float horizontal = Input.GetAxisRaw("Horizontal");
        float vertical = Input.GetAxisRaw("Vertical");

        Vector3 forward = transform.forward;
        Vector3 right = transform.right;
        forward.y = 0;
        right.y = 0;

        Vector3 direction = (forward.normalized * vertical + right.normalized * horizontal);
        float speed = moveSpeed * (Input.GetKey(KeyCode.LeftShift) ? fastMultiplier : 1f);

        transform.position += direction * speed * Time.deltaTime;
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

        transform.position += (right.normalized * x + forward.normalized * z);
    }

    void RotateCamera(bool usePointer)
    {
        if (usePointer && Input.GetMouseButton(1))
        {
            yaw += Input.GetAxis("Mouse X") * rotationSpeed * Time.deltaTime;
            pitch -= Input.GetAxis("Mouse Y") * rotationSpeed * Time.deltaTime;
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);

            transform.rotation = Quaternion.Euler(pitch, yaw, 0);
        }

        if (Input.GetKey(KeyCode.Q))
            transform.Rotate(Vector3.up, -rotationSpeed * Time.deltaTime, Space.World);

        if (Input.GetKey(KeyCode.E))
            transform.Rotate(Vector3.up, rotationSpeed * Time.deltaTime, Space.World);
    }

    void ZoomCamera()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        Vector3 position = transform.position;

        position += transform.forward * scroll * zoomSpeed * Time.deltaTime;
        position.y = Mathf.Clamp(position.y, minHeight, maxHeight);

        transform.position = position;
    }

    void ClampPosition()
    {
        Vector3 position = transform.position;
        position.x = Mathf.Clamp(position.x, minBounds.x, maxBounds.x);
        position.z = Mathf.Clamp(position.z, minBounds.y, maxBounds.y);

        transform.position = position;
    }
}
