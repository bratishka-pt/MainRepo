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
        // Weapon 4 ("5 Бомба") delivers 50x the peak destructive power of Weapon 3 ("4 Тяжёлый").
        private static readonly Vector3 Origin = new Vector3(0, 500, 0);
        private static readonly float[] Radii = { .028f, .65f, 2.25f, 5.4f, 32f };
        private static readonly float[] Powers = { 1.12f, 1.95f, 3.6f, 6.1f, 305f };
        private static readonly float[] Speeds = { 145, 95, 62, 42, 34 };
        private readonly Camera map, camera;
        private readonly CameraMovement cameraMovement;
        private readonly Light sun;
        private readonly Quaternion originalLight;
        private readonly Transform root, ghost;
        private readonly MeshFilter ghostMesh;
        private readonly RangeModel[] models = new RangeModel[2];
        private readonly RangeMesh builder = new RangeMesh();
        private readonly RangeSupport support = new RangeSupport();
        private readonly List<RangeHouse> houses = new List<RangeHouse>();
        private readonly List<Material> materials = new List<Material>();
        private readonly Material houseMat, preview;
        private readonly Texture2D grime;
        private readonly RangeDebris debris;
        private readonly Shot[] shots = new Shot[16];
        private int weapon = 2, variant, turns;
        private int lastLoss;
        private bool building, canPlace, exit;
        private float cooldown, elapsed;
        private int frames;
        private string stats = "";
        private RangeModel Selected => models[variant] ??= new RangeModel(variant == 0 ? "Worn" : "Standard", builder);

        public DestructionRange(Camera map, ColonyWorldSettings settings = null)
        {
            this.map = map;
            root = new GameObject("Destruction range").transform;
            root.position = Origin;
            camera = Child("Range camera").AddComponent<Camera>();
            camera.nearClipPlane = .05f;
            camera.farClipPlane = map != null ? Mathf.Max(map.farClipPlane, 1200f) : 1200f;
            camera.fieldOfView = 46;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.75f, .82f, .87f);
            cameraMovement = camera.gameObject.AddComponent<CameraMovement>();
            cameraMovement.ApplySettings(settings);
            cameraMovement.SetBounds(new Vector2(-120f, -120f), new Vector2(120f, 120f), Origin.y + 120f);
            cameraMovement.SampleGroundHeight = _ => Origin.y;
            cameraMovement.IsPointerOverInterface = IsPointerOverHud;
            var rendering = camera.GetUniversalAdditionalCameraData();
            camera.allowHDR = false;
            rendering.volumeLayerMask = 0;
            rendering.stopNaN = true;
            rendering.renderPostProcessing = true;
            rendering.requiresDepthTexture = true;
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
            houseMat.SetFloat("_GroundY", Origin.y);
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
            foreach (string key in new[] { "Slabs", "Concrete", "Roof", "Metal", "Glass", "Door" })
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

            var dustShader = Resources.Load<Shader>("Range/Dust");
            var dustMat = NewEffectMaterial(dustShader, 0, Color.white);
            var sparkMat = NewEffectMaterial(dustShader, 1, Color.white);
            var gritMat = NewEffectMaterial(dustShader, 2, Color.white);
            var shockMat = NewEffectMaterial(dustShader, 3, Color.white);

            var fragments = new Material(houseMat) { enableInstancing = true };
            fragments.EnableKeyword("RANGE_RUBBLE");
            materials.Add(fragments);

            var cullCompute = Resources.Load<ComputeShader>("Range/RangeRubbleCull");
            debris = new RangeDebris(root, fragments, houseMat, floor, dustMat, sparkMat, gritMat, shockMat,
                cullCompute, houses);
            Reset();
            if (map != null) map.enabled = false;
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

        private Material NewEffectMaterial(Shader shader, int effectMode, Color tint)
        {
            var mat = new Material(shader);
            mat.SetFloat("_EffectMode", effectMode);
            mat.SetColor("_Tint", tint);
            materials.Add(mat);
            return mat;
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
            turns = 0;
            Place(Origin, Quaternion.identity);
            SetTool(weapon);
            const float startYaw = -26f;
            const float startPitch = 16f;
            var rot = Quaternion.Euler(startPitch, startYaw, 0f);
            Vector3 startPos = Origin + new Vector3(.65f, 2.65f, -.6f) - rot * Vector3.forward * 21f;
            cameraMovement.SetPose(startPos, startYaw, startPitch);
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
            {
                houses.Add(new RangeHouse(root, Selected, houseMat, position, rotation));
                Physics.SyncTransforms();
            }
        }

        private void SetTool(int index)
        {
            building = index < 0;
            if (building) ghostMesh.sharedMesh = Selected.far;
            else weapon = index;
            ghost.gameObject.SetActive(false);
        }

        private bool IsPointerOverHud(Vector2 pointer) =>
            pointer.y < 103 * Scale || pointer.y > Screen.height - 65 * Scale ||
            pointer.x < 0 || pointer.x > Screen.width;

        public bool Step()
        {
            if (exit || (Input.GetKeyDown(KeyCode.Escape) && !cameraMovement.IsFreelyRotating && !cameraMovement.ConsumedEscapeThisFrame)) return false;
            float dt = Mathf.Min(.06f, Time.deltaTime);
            if (Input.GetKeyDown(KeyCode.B)) SetTool(-1);
            if (Input.GetKeyDown(KeyCode.R)) turns = (turns + 1) % 4;
            if (Input.GetKeyDown(KeyCode.Tab)) NextModel();
            for (int i = 0; i < Radii.Length; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) SetTool(i);

            Vector3 pointer = Input.mousePosition;
            Ray ray = camera.ScreenPointToRay(pointer);
            bool over = cameraMovement.IsFreelyRotating || IsPointerOverHud(pointer) || Input.GetMouseButton(2);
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
            Vector3 camPos = camera.transform.position;
            foreach (var h in houses) h.Step(dt, camPos, debris);
            Vector3 sunDir = sun != null ? sun.transform.forward : new Vector3(-.4f, -.78f, -.47f);
            debris.Step(dt, camera, sunDir);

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
                shot.remaining = 220;
                shot.speed = Speeds[weapon];
                shot.radius = Radii[weapon];
                shot.power = Powers[weapon];
                shot.tracer.rotation = Quaternion.LookRotation(ray.direction);
                float width = weapon == 4 ? .16f : (.016f + .022f * weapon);
                float length = weapon == 4 ? 1.55f : (.44f + weapon * .24f);
                shot.tracer.localScale = new Vector3(width, width, length);
                cooldown = weapon == 4 ? .42f : (.085f + .06f * weapon);
                return;
            }
        }

        private void AdvanceShots(float dt)
        {
            bool prevBackfaces = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            try
            {
                for (int i = 0; i < shots.Length; i++)
                {
                    ref Shot s = ref shots[i];
                    if (s.remaining <= 0) continue;
                    float step = Mathf.Min(s.speed * dt, s.remaining);
                    // Sweep the whole segment with backface hits enabled and colliders kept synced,
                    // so even rapid-fire rounds or interior shots never tunnel through brick sections.
                    if (Physics.Raycast(s.origin, s.direction, out var hit, step, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore))
                    {
                        lastLoss = 0;
                        foreach (var house in houses)
                            lastLoss += house.Hit(hit.point, s.direction, s.radius, s.power, debris, support);
                        debris.Puff(hit.point, s.radius, hit.normal, s.direction);
                        s.remaining = 0;
                    }
                    else
                    {
                        s.origin += s.direction * step;
                        s.remaining -= step;
                        // Offset the visible tracer toward the muzzle, converging at the cursor.
                        s.tracer.position = s.origin + (camera.transform.right * .24f - camera.transform.up * .32f)
                            * Mathf.Clamp01(1 - (220 - s.remaining) / 18);
                    }
                    s.tracer.gameObject.SetActive(s.remaining > 0);
                }
            }
            finally
            {
                Physics.queriesHitBackfaces = prevBackfaces;
            }
        }

        public void Dispose()
        {
            if (cameraMovement != null) cameraMovement.enabled = false;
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
