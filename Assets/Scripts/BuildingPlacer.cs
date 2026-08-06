using UnityEngine;

public class BuildingPlacer : MonoBehaviour
{
    public GameObject buildingPrefab;

    private GameObject preview;

    public void SelectBuilding()
    {
        if (preview != null)
            Destroy(preview);

        preview = Instantiate(buildingPrefab);
    }

    void Update()
    {
        if (preview == null)
            return;

        // Луч из камеры в курсор
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);

        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            preview.transform.position = hit.point + Vector3.up * 0.5f;
        }

        // ЛКМ - поставить
        if (Input.GetMouseButtonDown(0))
        {
            preview = null;
        }

        // ПКМ - отменить
        if (Input.GetMouseButtonDown(1))
        {
            Destroy(preview);
            preview = null;
        }
    }
}