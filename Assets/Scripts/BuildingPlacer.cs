using UnityEngine;

public class BuildingPlacer : MonoBehaviour
{
    public GameObject buildingPrefab;

    [SerializeField] private float buildingOffsetY = 0.5f;
    [SerializeField] private GridManager gridManager;

    private GameObject preview;

    // Клетка, над которой сейчас находится preview
    private Vector2Int currentCell;


    public void SelectBuilding()
    {
        // Если уже есть preview — удаляем его
        if (preview != null)
            Destroy(preview);

        // Проверяем, назначен ли prefab
        if (buildingPrefab == null)
        {
            Debug.LogError("Не назначен Building Prefab.");
            return;
        }

        // Создаём preview
        preview = Instantiate(buildingPrefab);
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

            // Перемещаем preview в центр клетки
            preview.transform.position =
                cellPosition + Vector3.up * buildingOffsetY;
        }


        // ЛКМ — построить
        if (Input.GetMouseButtonDown(0))
        {
            // Проверяем, свободна ли клетка
            if (gridManager.IsCellFree(currentCell))
            {
                // Помечаем клетку как занятую зданием
                gridManager.SetCellType(
                    currentCell,
                    CellType.Building
                );

                // Preview превращается в настоящее здание
                preview = null;
            }
            else
            {
                Debug.Log("Эта клетка уже занята!");
            }
        }


        // ПКМ — отменить строительство
        if (Input.GetMouseButtonDown(1))
        {
            Destroy(preview);
            preview = null;
        }
    }
}