using UnityEngine;

public class CityGrid : MonoBehaviour
{
    [Header("Размер карты в клетках")]
    [SerializeField] private int columns = 50;
    [SerializeField] private int rows = 50;
    [SerializeField] private float cellSize = 4f;

    public float CellSize => cellSize;

    private bool[,] occupied;

    private void Awake()
    {
        occupied = new bool[columns, rows];
    }

    public bool WorldToCell(Vector3 worldPosition, out Vector2Int cell)
    {
        int x = Mathf.FloorToInt(
            (worldPosition.x - transform.position.x) / cellSize
        );

        int z = Mathf.FloorToInt(
            (worldPosition.z - transform.position.z) / cellSize
        );

        cell = new Vector2Int(x, z);

        return x >= 0 && x < columns &&
               z >= 0 && z < rows;
    }

    public Vector3 GetCellCenter(Vector2Int cell)
    {
        return transform.position + new Vector3(
            (cell.x + 0.5f) * cellSize,
            0f,
            (cell.y + 0.5f) * cellSize
        );
    }

    public bool CanPlace(Vector2Int origin, Vector2Int size)
    {
        for (int x = origin.x; x < origin.x + size.x; x++)
        {
            for (int z = origin.y; z < origin.y + size.y; z++)
            {
                bool outsideMap =
                    x < 0 || x >= columns ||
                    z < 0 || z >= rows;

                if (outsideMap || occupied[x, z])
                    return false;
            }
        }

        return true;
    }

    public void SetOccupied(Vector2Int origin, Vector2Int size, bool value)
    {
        for (int x = origin.x; x < origin.x + size.x; x++)
        {
            for (int z = origin.y; z < origin.y + size.y; z++)
            {
                if (x >= 0 && x < columns && z >= 0 && z < rows)
                    occupied[x, z] = value;
            }
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0f, 0.8f, 1f, 0.35f);

        for (int x = 0; x <= columns; x++)
        {
            Vector3 start = transform.position + new Vector3(x * cellSize, 0f, 0f);
            Vector3 end = start + new Vector3(0f, 0f, rows * cellSize);

            Gizmos.DrawLine(start, end);
        }

        for (int z = 0; z <= rows; z++)
        {
            Vector3 start = transform.position + new Vector3(0f, 0f, z * cellSize);
            Vector3 end = start + new Vector3(columns * cellSize, 0f, 0f);

            Gizmos.DrawLine(start, end);
        }
    }
}