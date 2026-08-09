using UnityEngine;

public class RoadPlacer : MonoBehaviour
{
    [SerializeField] private GameObject roadPrefab;
    [SerializeField] private GridManager gridManager;

    [SerializeField] private float roadOffsetY = 0.01f;

    private GameObject preview;

    private Vector2Int currentCell;


    // Вызывается кнопкой "Road"
    public void SelectRoad()
    {
        // Если старый preview существует — удаляем его
        if (preview != null)
            Destroy(preview);

        if (roadPrefab == null)
        {
            Debug.LogError("Не назначен Road Prefab.");
            return;
        }

        // Создаём preview дороги
        preview = Instantiate(roadPrefab);
    }


    private void Update()
    {
        if (preview == null)
            return;

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);

        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            // Определяем клетку под мышью
            currentCell = gridManager.WorldToCell(hit.point);

            // Получаем центр клетки
            Vector3 cellPosition =
                gridManager.CellToWorld(currentCell);

            // Перемещаем preview
            preview.transform.position =
                cellPosition + Vector3.up * roadOffsetY;
        }


        // ЛКМ — поставить дорогу
        if (Input.GetMouseButtonDown(0))
        {
            if (gridManager.IsCellFree(currentCell))
            {
                PlaceRoad();
            }
            else
            {
                Debug.Log("Эта клетка уже занята!");
            }
        }


        // ПКМ — отмена
        if (Input.GetMouseButtonDown(1))
        {
            Destroy(preview);
            preview = null;
        }
    }


    private void PlaceRoad()
    {
        // Запоминаем, что клетка теперь является дорогой
        gridManager.SetCellType(
            currentCell,
            CellType.Road
        );

        // Preview становится настоящей дорогой
        preview = null;

        // Проверяем соседние клетки
        CheckRoadConnections(currentCell);
    }


    private void CheckRoadConnections(Vector2Int cell)
    {
        bool north = IsRoad(cell + Vector2Int.up);
        bool south = IsRoad(cell + Vector2Int.down);
        bool east = IsRoad(cell + Vector2Int.right);
        bool west = IsRoad(cell + Vector2Int.left);

        Debug.Log(
            "Road at " + cell +
            " | N: " + north +
            " S: " + south +
            " E: " + east +
            " W: " + west
        );
    }


    private bool IsRoad(Vector2Int cell)
    {
        return gridManager.GetCellType(cell) == CellType.Road;
    }
}