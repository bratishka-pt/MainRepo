using System.Collections.Generic;
using UnityEngine;

public class GridManager : MonoBehaviour
{
    [SerializeField] private float cellSize = 1f;

    [SerializeField] private int gridWidth = 100;
    [SerializeField] private int gridHeight = 100;

    private readonly Dictionary<Vector2Int, CellType> cells = new Dictionary<Vector2Int, CellType>();
    private int minX;
    private int minZ;
    private int maxX;
    private int maxZ;

    private void Awake()
    {
        minX = 0;
        minZ = 0;
        maxX = gridWidth - 1;
        maxZ = gridHeight - 1;
    }

    public void SetPlayableBounds(int minCellX, int maxCellX, int minCellZ, int maxCellZ)
    {
        minX = minCellX;
        maxX = maxCellX;
        minZ = minCellZ;
        maxZ = maxCellZ;
    }

    public void ClearAll()
    {
        cells.Clear();
    }

    public Vector2Int WorldToCell(Vector3 worldPosition)
    {
        int x = Mathf.FloorToInt(worldPosition.x / cellSize);
        int z = Mathf.FloorToInt(worldPosition.z / cellSize);
        return new Vector2Int(x, z);
    }

    public Vector3 CellToWorld(Vector2Int cell)
    {
        float x = (cell.x + 0.5f) * cellSize;
        float z = (cell.y + 0.5f) * cellSize;
        return new Vector3(x, 0f, z);
    }

    public CellType GetCellType(Vector2Int cell)
    {
        if (!IsInsideGrid(cell))
            return CellType.OutOfBounds;

        return cells.TryGetValue(cell, out CellType type) ? type : CellType.Empty;
    }

    public void SetCellType(Vector2Int cell, CellType type)
    {
        if (!IsInsideGrid(cell))
            return;

        if (type == CellType.Empty)
            cells.Remove(cell);
        else
            cells[cell] = type;
    }

    public bool IsCellFree(Vector2Int cell)
    {
        if (!IsInsideGrid(cell))
            return false;

        return !cells.TryGetValue(cell, out CellType type) || type == CellType.Empty;
    }

    private bool IsInsideGrid(Vector2Int cell)
    {
        return cell.x >= minX &&
               cell.x <= maxX &&
               cell.y >= minZ &&
               cell.y <= maxZ;
    }
}

public enum CellType
{
    Empty,
    Building,
    Road,
    OutOfBounds
}
