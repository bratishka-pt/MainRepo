using UnityEngine;

public class BuildingPlacer : MonoBehaviour
{
    public GameObject buildingPrefab;

    [SerializeField] private float buildingOffsetY = 0.5f;
    [SerializeField] private GridManager gridManager;

    private GameObject preview;

    public void SelectBuilding()
    {
        if (preview != null)
            Destroy(preview);

        if (buildingPrefab == null)
        {
            Debug.LogError("Не назначен Building Prefab.");
            return;
        }

        preview = Instantiate(buildingPrefab);
    }

    private void Update()
    {
        if (preview == null)
            return;

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);

        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            // Определяем, в какую клетку попала мышь
            Vector2Int cell = gridManager.WorldToCell(hit.point);

            // Получаем центр этой клетки
            Vector3 cellPosition = gridManager.CellToWorld(cell);

            // Перемещаем preview
            preview.transform.position =
                cellPosition + Vector3.up * buildingOffsetY;
        }

        // ЛКМ — поставить здание
        if (Input.GetMouseButtonDown(0))
        {
            preview = null;
        }

        // ПКМ — отмена
        if (Input.GetMouseButtonDown(1))
        {
            Destroy(preview);
            preview = null;
        }
    }
}