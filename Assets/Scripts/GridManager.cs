using UnityEngine;

public class GridManager : MonoBehaviour
{
    [SerializeField] private float cellSize = 1f;

    [SerializeField] private int gridWidth = 100;
    [SerializeField] private int gridHeight = 100;

    // Что находится в каждой клетке
    private CellType[,] cells;


    private void Awake()
    {
        cells = new CellType[gridWidth, gridHeight];
    }


    // Перевод позиции в мире в координаты клетки
    public Vector2Int WorldToCell(Vector3 worldPosition)
    {
        int x = Mathf.FloorToInt(worldPosition.x / cellSize);
        int z = Mathf.FloorToInt(worldPosition.z / cellSize);

        return new Vector2Int(x, z);
    }


    // Перевод координат клетки обратно в позицию в мире
    public Vector3 CellToWorld(Vector2Int cell)
    {
        float x = (cell.x + 0.5f) * cellSize;
        float z = (cell.y + 0.5f) * cellSize;

        return new Vector3(x, 0f, z);
    }


    // Узнать, что находится в клетке
    public CellType GetCellType(Vector2Int cell)
    {
        if (!IsInsideGrid(cell))
            return CellType.OutOfBounds;

        return cells[cell.x, cell.y];
    }


    // Изменить содержимое клетки
    public void SetCellType(Vector2Int cell, CellType type)
    {
        if (!IsInsideGrid(cell))
            return;

        cells[cell.x, cell.y] = type;
    }


    // Проверить, свободна ли клетка
    public bool IsCellFree(Vector2Int cell)
    {
        if (!IsInsideGrid(cell))
            return false;

        return cells[cell.x, cell.y] == CellType.Empty;
    }


    // Проверить, находится ли клетка внутри карты
    private bool IsInsideGrid(Vector2Int cell)
    {
        return cell.x >= 0 &&
               cell.x < gridWidth &&
               cell.y >= 0 &&
               cell.y < gridHeight;
    }
}


// Тип содержимого клетки
public enum CellType
{
    Empty,
    Building,
    Road,
    OutOfBounds
}