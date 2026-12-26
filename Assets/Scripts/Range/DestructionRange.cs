using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
    internal sealed partial class DestructionRange : IDisposable
    {
        private struct Shot
        {
            public Transform tracer;
            public Vector3 origin, direction;
            public float remaining, speed, radius, power;
        }

        // Separate stage outside the colony camera frustum and terrain colliders.
        private static readonly Vector3 Origin = new(0, 500, 0);
        private static readonly float[] Radii = { .028f, .65f, 2.25f, 5.4f };
        private static readonly float[] Powers = { 1.12f, 1.95f, 3.6f, 6.1f };
        private static readonly float[] Speeds = { 145, 95, 62, 42 };
        private readonly Camera map, camera;
        private readonly Light sun;
        private readonly Quaternion originalLight;
        private readonly Transform root, ghost;
        private readonly MeshFilter ghostMesh;
        private readonly RangeModel[] models = new RangeModel[2];
        private readonly RangeMesh builder = new();
        private readonly RangeSupport support = new();
        private readonly List<RangeHouse> houses = new();
        private readonly List<Material> materials = new();
        private readonly Material houseMat, preview;
        private readonly Texture2D grime;
        private readonly RangeDebris debris;
        private readonly Shot[] shots = new Shot[16];
        private int weapon = 2, variant, turns;
        private int lastLoss;
        private bool building, canPlace, exit;
        private float cooldown, elapsed;
        private int frames;
        private Vector3 pivot;
        private float distance, yaw, pitch;
        private string stats = "";
        private RangeModel Selected => models[variant] ??= new RangeModel(variant == 0 ? "Worn" : "Standard", builder);

        public DestructionRange(Camera map)
        {
            this.map = map;
            root = new GameObject("Destruction range").transform;
            root.position = Origin;
            camera = Child("Range camera").AddComponent<Camera>();
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 175;
            camera.fieldOfView = 46;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.75f, .82f, .87f);
            var rendering = camera.GetUniversalAdditionalCameraData();
            camera.allowHDR = false;
            rendering.volumeLayerMask = 0;
            rendering.stopNaN = true;
            rendering.renderPostProcessing = true;
            rendering.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            foreach (var light in Object.FindObjectsByType<Light>())
            {
                if (light.type != LightType.Directional) continue;
                sun = light;
                originalLight = sun.transform.rotation;
                sun.transform.rotation = Quaternion.Euler(38, 42, 0);
                break;
            }

            houseMat = NewMaterial(0, Color.white);
            var mask = Resources.Load<TextAsset>("Range/Grime");
            var bytes = mask.bytes;
            grime = new Texture2D(BitConverter.ToUInt16(bytes, 0), BitConverter.ToUInt16(bytes, 2),
                TextureFormat.R8, true, true)
            {
                name = "HM10 Weather", wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear, anisoLevel = 4
            };
            grime.SetPixelData(bytes, 0, 4);
            grime.Apply(true, true);
            Resources.UnloadAsset(mask);
            houseMat.SetTexture("_Grime", grime);
            houseMat.SetTexture("_Brick", Resources.Load<Texture2D>("Range/Brick"));
            foreach (string key in new[] { "Slabs", "Concrete", "Roof", "Metal", "Glass" })
                houseMat.SetTexture("_" + key, Resources.Load<Texture2D>("Range/HM10_" + key));
            var floor = NewMaterial(1, Color.white);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "Range floor";
            ground.transform.SetParent(root, false);
            ground.transform.localScale = new Vector3(380, .5f, 380);
            ground.transform.localPosition = Vector3.down * .25f;
            ground.GetComponent<Renderer>().sharedMaterial = floor;
            preview = NewMaterial(4, Color.white);
            ghost = Child("Placement").transform;
            ghostMesh = ghost.gameObject.AddComponent<MeshFilter>();
            ghost.gameObject.AddComponent<MeshRenderer>().sharedMaterial = preview;
            ghost.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ghost.gameObject.SetActive(false);

            var trail = NewMaterial(2, new Color(1f, .83f, .32f));
            for (int i = 0; i < shots.Length; i++)
            {
                var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                obj.GetComponent<Collider>().enabled = false;
                obj.GetComponent<Renderer>().sharedMaterial = trail;
                obj.transform.SetParent(root, false);
                obj.SetActive(false);
                shots[i].tracer = obj.transform;
            }
            var dust = new Material(Resources.Load<Shader>("Range/Dust"));
            materials.Add(dust);
            var fragments = new Material(houseMat) { enableInstancing = true };
            fragments.EnableKeyword("RANGE_RUBBLE");
            materials.Add(fragments);
            debris = new RangeDebris(root, fragments, dust);
            Reset();
            map.enabled = false;
        }

        private Material NewMaterial(int mode, Color color)
        {
            var material = new Material(Resources.Load<Shader>("Range/Range"));
            material.SetFloat("_Mode", mode);
            material.SetColor("_Tint", color);
            material.SetTexture("_Concrete", Resources.Load<Texture2D>("Range/HM10_Concrete"));
            materials.Add(material);
            return material;
        }

        private GameObject Child(string name)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(root, false);
            return obj;
        }

        private void Clear()
        {
            foreach (var house in houses) house.Dispose();
            houses.Clear();
            debris.Clear();
            for (int i = 0; i < shots.Length; i++)
            {
                shots[i].remaining = 0;
                shots[i].tracer.gameObject.SetActive(false);
            }
            lastLoss = 0;
            cooldown = 0;
            SetTool(-1);
        }

        private void Reset()
        {
            Clear();
            pivot = Origin + new Vector3(.65f, 2.65f, -.6f);
            distance = 21;
            yaw = -26;
            pitch = 16;
            turns = 0;
            Place(Origin, Quaternion.identity);
            SetTool(weapon);
            SetCamera();
        }

        private bool Fits(Vector3 position, Quaternion rotation)
        {
            Bounds bounds = RangeHouse.Footprint(Selected, position, rotation);
            if (Mathf.Abs(bounds.center.x) + bounds.extents.x > 54 ||
                Mathf.Abs(bounds.center.z) + bounds.extents.z > 54) return false;
            foreach (var house in houses)
                if (house.footprint.Intersects(bounds)) return false;
            return true;
        }

        private void Place(Vector3 position, Quaternion rotation)
        {
            if (Fits(position, rotation))
                houses.Add(new RangeHouse(root, Selected, houseMat, position, rotation));
        }

        private void SetTool(int index)
        {
            building = index < 0;
            if (building) ghostMesh.sharedMesh = Selected.far;
            else weapon = index;
            ghost.gameObject.SetActive(false);
        }

        private void SetCamera()
        {
            var rot = Quaternion.Euler(pitch, yaw, 0);
            Vector3 position = pivot - rot * Vector3.forward * distance;
            position.y = Mathf.Max(Origin.y + .28f, position.y);
            camera.transform.SetPositionAndRotation(position, rot);
        }

        private void Navigate(float dt)
        {
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxisRaw("Mouse X") * 3f;
                pitch = Mathf.Clamp(pitch - Input.GetAxisRaw("Mouse Y") * 3f, -10, 87);
            }
            float x = Input.GetAxisRaw("Horizontal");
            float z = Input.GetAxisRaw("Vertical");
            float y = (Input.GetKey(KeyCode.E) ? 1 : 0) - (Input.GetKey(KeyCode.Q) ? 1 : 0);
            pivot += Quaternion.Euler(0, yaw, 0) * new Vector3(x, y, z) * (dt * (3 + distance * .48f));
            if (Input.GetMouseButton(2))
                pivot -= Quaternion.Euler(0, yaw, 0) * new Vector3(Input.GetAxisRaw("Mouse X"), 0,
                    Input.GetAxisRaw("Mouse Y")) * (.035f * distance);
            pivot.x = Mathf.Clamp(pivot.x, -58, 58);
            pivot.z = Mathf.Clamp(pivot.z, -58, 58);
            pivot.y = Mathf.Clamp(pivot.y, Origin.y + .2f, Origin.y + 13);
            distance = Mathf.Clamp(distance * Mathf.Pow(.86f, Input.mouseScrollDelta.y), .7f, 90);
            SetCamera();
        }

        public bool Step()
        {
            if (exit || Input.GetKeyDown(KeyCode.Escape)) return false;
            float dt = Mathf.Min(.06f, Time.deltaTime);
            Navigate(dt);
            if (Input.GetKeyDown(KeyCode.B)) SetTool(-1);
            if (Input.GetKeyDown(KeyCode.R)) turns = (turns + 1) % 4;
            if (Input.GetKeyDown(KeyCode.Tab)) NextModel();
            for (int i = 0; i < Radii.Length; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) SetTool(i);

            Vector3 pointer = Input.mousePosition;
            Ray ray = camera.ScreenPointToRay(pointer);
            bool over = pointer.y < 103 * Scale || pointer.y > Screen.height - 65 * Scale ||
                pointer.x < 0 || pointer.x > Screen.width || Input.GetMouseButton(1) || Input.GetMouseButton(2);
            cooldown -= dt;
            if (building)
            {
                canPlace = false;
                var plane = new Plane(Vector3.up, Origin);
                if (!over && plane.Raycast(ray, out float t) && t < 155)
                {
                    Vector3 pos = ray.GetPoint(t);
                    pos.x = Mathf.Round(pos.x * 2) * .5f;
                    pos.z = Mathf.Round(pos.z * 2) * .5f;
                    pos.y = Origin.y;
                    var rot = Quaternion.Euler(0, turns * 90, 0);
                    ghost.SetPositionAndRotation(pos, rot);
                    ghost.gameObject.SetActive(true);
                    canPlace = Fits(pos, rot);
                    preview.SetColor("_Tint", canPlace ? new Color(.35f, .89f, .7f) : new Color(.96f, .31f, .2f));
                    if (canPlace && Input.GetMouseButtonDown(0))
                    {
                        Place(pos, rot);
                        ghost.gameObject.SetActive(false);
                    }
                }
                else ghost.gameObject.SetActive(false);
            }
            else if (!over && (Input.GetMouseButtonDown(0) || weapon == 0 && Input.GetMouseButton(0)) && cooldown <= 0)
                Fire(ray);

            AdvanceShots(dt);
            foreach (var h in houses) h.UpdateLOD(camera.transform.position);
            debris.Step(dt);
            frames++;
            elapsed += Time.unscaledDeltaTime;
            if (elapsed >= .4f)
            {
                stats = $"{frames / elapsed:0} FPS    Домов  {houses.Count}    Отделилось  {lastLoss}    Обломков  {debris.Parts}    Лежит  {debris.Settled}";
                elapsed = 0;
                frames = 0;
            }
            return true;
        }

        private void NextModel()
        {
            variant = 1 - variant;
            SetTool(-1);
        }

        private void Fire(Ray ray)
        {
            for (int i = 0; i < shots.Length; i++)
            {
                ref var shot = ref shots[i];
                if (shot.remaining > 0) continue;
                shot.origin = ray.origin;
                shot.direction = ray.direction;
                shot.remaining = 165;
                shot.speed = Speeds[weapon];
                shot.radius = Radii[weapon];
                shot.power = Powers[weapon];
                shot.tracer.rotation = Quaternion.LookRotation(ray.direction);
                float width = .016f + .022f * weapon;
                shot.tracer.localScale = new Vector3(width, width, .44f + weapon * .24f);
                cooldown = .085f + .06f * weapon;
                return;
            }
        }

        private void AdvanceShots(float dt)
        {
            for (int i = 0; i < shots.Length; i++)
            {
                ref Shot s = ref shots[i];
                if (s.remaining <= 0) continue;
                float step = Mathf.Min(s.speed * dt, s.remaining);
                // Sweep the whole segment, so even a fast round can't skip a thin wall.
                if (Physics.Raycast(s.origin, s.direction, out var hit, step, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
                {
                    lastLoss = 0;
                    foreach (var house in houses)
                        lastLoss += house.Hit(hit.point, s.direction, s.radius, s.power, debris, support);
                    debris.Puff(hit.point, s.radius);
                    s.remaining = 0;
                }
                else
                {
                    s.origin += s.direction * step;
                    s.remaining -= step;
                    // Offset the visible tracer toward the muzzle, converging at the cursor.
                    s.tracer.position = s.origin + (camera.transform.right * .24f - camera.transform.up * .32f)
                        * Mathf.Clamp01(1 - (165 - s.remaining) / 18);
                }
                s.tracer.gameObject.SetActive(s.remaining > 0);
            }
        }

        public void Dispose()
        {
            root.gameObject.SetActive(false);
            foreach (var h in houses) h.Dispose();
            foreach (var model in models) model?.Dispose();
            debris.Dispose();
            foreach (var mat in materials) Object.Destroy(mat);
            Object.Destroy(grime);
            Object.Destroy(root.gameObject);
            if (sun != null) sun.transform.rotation = originalLight;
            if (map != null) map.enabled = true;
        }
    }
}
