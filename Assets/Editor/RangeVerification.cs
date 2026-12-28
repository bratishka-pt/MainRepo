using System;
using System.Collections;
using System.IO;
using System.Reflection;
using ColonyPrototype;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public static class RangeVerification
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const string Key = "HM10Smoke";
    private static ColonyRuntime game;
    private static object range;
    private static int stage, frame;
    private static double deadline;
    private static bool failed;
    private static double shotTime;
    private static int expected;

    private static void VerifyDoor(object house, string variant)
    {
        var model = Field(house, "model");
        var root = (Transform)Field(house, "root");
        var material = (Material)Field(range, "houseMat");
        var door = Resources.Load<Texture2D>("Range/HM10_Door");
        Check(door != null && material.GetTexture("_Door") == door, variant + " door texture");
        foreach (string lod in new[] { "near", "far" })
        {
            var uv = new System.Collections.Generic.List<Vector4>();
            ((Mesh)Field(model, lod)).GetUVs(0, uv);
            Check(uv.FindAll(v => v.z == 10 && v.x >= 0 && v.x <= 1 && v.y >= 0 && v.y <= 1).Count == 4 * 36,
                variant + " " + lod + " door panel and frame");
        }
        var cam = (Camera)Field(range, "camera");
        cam.transform.SetPositionAndRotation(root.TransformPoint(0, 1.36f, -7.8f), root.rotation);
        Capture("HM10-door-" + variant);
    }

    private static void VerifyStrength(object house)
    {
        var parts = (Array)Field(Field(house, "model"), "parts");
        int outer = -1, support = -1, glass = -1, foundation = -1, panel = -1;
        for (int i = 0; i < parts.Length; i++)
        {
            object part = parts.GetValue(i);
            int mat = (int)Field(part, "material");
            string role = Field(part, "role").ToString();
            if (mat == 0 && role == "Regular") outer = i;
            if (role == "InteriorSupport") support = i;
            if (mat == 5) glass = i;
            if (role == "Foundation") foundation = i;
            if (mat == 1 && role == "Regular") panel = i;
        }
        var fracture = house.GetType().GetMethod("Fracture", Flags);
        bool Breaks(int i, float pressure) => (bool)fracture.Invoke(house, new object[] { i, pressure });
        Check(Breaks(glass, .4f) && !Breaks(outer, .4f), "window weaker than masonry");
        Check(Breaks(outer, 1.12f) && !Breaks(support, 1.12f), "bullet vs facade and core");
        Check(!Breaks(support, 1.95f) && Breaks(support, 1.95f), "repeated damage weakens support");
        Check(Breaks(panel, 3.6f) && !Breaks(foundation, 3.6f), "concrete vs foundation");
        Check(Breaks(foundation, 6.1f), "heavy impact breaks foundation");
    }

    private static int Count(string name)
    {
        var debris = Field(range, "debris");
        return (int)debris.GetType().GetProperty(name).GetValue(debris);
    }

    private static void Capture(string name)
    {
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        Directory.CreateDirectory("Builds");
        var cam = (Camera)Field(range, "camera");
        var target = RenderTexture.GetTemporary(1200, 675, 24);
        var previous = RenderTexture.active;
        cam.targetTexture = target;
        cam.Render();
        RenderTexture.active = target;
        var tex = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
        File.WriteAllBytes("Builds/" + name + ".jpg", tex.EncodeToJPG(94));
        int clipped = 0;
        Color32[] pixels = tex.GetPixels32();
        foreach (var px in pixels)
            if (px.r >= 253 && px.g >= 253 && px.b >= 253) clipped++;
        Check(clipped == 0, name + " clipped whites " + clipped);
        if (name == "HM10-closeup-rubble")
        {
            int warmBrick = 0, texturedBrickSteps = 0;
            for (int idx = 0; idx < pixels.Length - 1; idx++)
            {
                Color32 px = pixels[idx];
                if (px.r > px.g + 10 && px.g > px.b + 22 && px.r > 115)
                {
                    warmBrick++;
                    Color32 nx = pixels[idx + 1];
                    if (Mathf.Abs(px.r - nx.r) + Mathf.Abs(px.g - nx.g) >= 8)
                        texturedBrickSteps++;
                }
            }
            Check(warmBrick > 12000 && texturedBrickSteps > 2500,
                $"closeup rubble preserves warm textured bricks (warm={warmBrick}, detail={texturedBrickSteps})");
        }
        Object.Destroy(tex);
        RenderTexture.active = previous;
        cam.targetTexture = null;
        RenderTexture.ReleaseTemporary(target);
    }

    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        SessionState.SetBool(Key, true);
        Setup();
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Setup()
    {
        if (!SessionState.GetBool(Key, false)) return;
        deadline = EditorApplication.timeSinceStartup + 150;
        EditorApplication.update -= Step;
        EditorApplication.update += Step;
    }

    private static object Field(object obj, string name) => obj.GetType().GetField(name, Flags).GetValue(obj);
    private static void Call(string method, params object[] args) =>
        range.GetType().GetMethod(method, Flags).Invoke(range, args);

    private static void Check(bool success, string description)
    {
        Debug.Log("HM10 " + description + " " + success);
        if (!success) failed = true;
    }

    private static void Finish(int code)
    {
        SessionState.SetBool(Key, false);
        EditorApplication.update -= Step;
        EditorApplication.Exit(code);
    }

    private static void Step()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException();
            if (!EditorApplication.isPlaying || Time.frameCount < frame + 8) return;
            frame = Time.frameCount;
            Vector3 origin = Vector3.up * 500;
            if (stage == 0)
            {
                game = Object.FindAnyObjectByType<ColonyRuntime>();
                game.StartRange();
                range = Field(game, "range");
                Check(game.State == null && !game.IsInGame, "isolated");
                var grime = (Texture2D)Field(range, "grime");
                Check(grime.width == 2688 && grime.height == 896 && grime.format == TextureFormat.R8, "weather mask");
                var models = (Array)Field(range, "models");
                var model = models.GetValue(0);
                Check((int)Field(model, "bricks") == 20153, "worn model");
                foreach (string lod in new[] { "near", "far" })
                    Debug.Log($"HM10 {lod} triangles {((Mesh)Field(model, lod)).triangles.Length / 3}");
            }
            else if (stage == 1)
            {
                Capture("HM10-intact");
                var cam = (Camera)Field(range, "camera");
                Vector3 start = cam.transform.position;
                Quaternion rotation = cam.transform.rotation;
                for (int i = 0; i < 5; i++)
                {
                    cam.transform.position = origin + new Vector3(i - 2, 2.5f, -7);
                    cam.transform.LookAt(origin + new Vector3(.3f, 2.8f, -4));
                    Capture("HM10-near-" + i);
                }
                cam.transform.SetPositionAndRotation(start, rotation);
                Call("NextModel");
                Call("Place", origin, Quaternion.identity);
                Call("Place", origin + 18 * Vector3.right, Quaternion.Euler(0, 90, 0));
                Check(((IList)Field(range, "houses")).Count == 2, "overlap protection and second house");
                var model = ((Array)Field(range, "models")).GetValue(1);
                Check((int)Field(model, "bricks") == 20153, "original model");
                Call("NextModel");
                Call("Place", origin - 18 * Vector3.right, Quaternion.identity);
                var houses = (IList)Field(range, "houses");
                VerifyDoor(houses[0], "Worn");
                VerifyDoor(houses[1], "Standard");
                cam.transform.SetPositionAndRotation(start, rotation);
                Check((Vector4)Field(houses[0], "weather") != (Vector4)Field(houses[2], "weather"), "house variation");
                VerifyStrength(houses[2]);
                cam.transform.position = start - 18 * Vector3.right;
                Capture("HM10-variation");
                cam.transform.SetPositionAndRotation(start, rotation);
            }
            else if (stage >= 2 && stage <= 5)
            {
                int weapon = stage - 2;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Call("SetTool", weapon);
                Call("Fire", new Ray(origin + new Vector3(3.12f, 2.43f, -12), Vector3.forward));
                Call("AdvanceShots", .5f);
                int lost = (int)Field(range, "lastLoss");
                Check(Count("Parts") == lost, "all parts transferred");
                Debug.Log($"HM10 shot time {timer.Elapsed.TotalMilliseconds:F2} ms");
                Check(lost > 0 && (weapon != 0 || lost < 12), $"weapon {weapon} removed {lost}");
                if (weapon < 3) Call("Reset");
                else shotTime = Time.realtimeSinceStartup;
            }
            else if (stage == 6)
            {
                var debris = Field(range, "debris");
                int active = (int)debris.GetType().GetProperty("Active").GetValue(debris);
                Check(active > 0 && active <= 128, $"physics budget {active}");
                Capture("HM10-hit");
            }
            else if (stage == 7)
            {
                if (Time.realtimeSinceStartup - shotTime < 3.2) return;
                Capture("HM10-ruins");
                // Also capture a 2.4m close-up macro view of fallen bricks & concrete slabs to verify crisp textures!
                var cam = (Camera)Field(range, "camera");
                Vector3 savedPos = cam.transform.position;
                Quaternion savedRot = cam.transform.rotation;
                cam.transform.position = origin + new Vector3(1.8f, 1.55f, -6.2f);
                cam.transform.LookAt(origin + new Vector3(2.4f, .25f, -3.9f));
                Capture("HM10-closeup-rubble");
                // Low side view across the heap to verify bricks & slabs stack in real 3D layers.
                cam.transform.position = origin + new Vector3(7.5f, 1.1f, -8.5f);
                cam.transform.LookAt(origin + new Vector3(2.2f, .45f, -3.6f));
                Capture("HM10-pile-side");
                cam.transform.SetPositionAndRotation(savedPos, savedRot);
                Check(Count("Bricks") > 6500 && Count("Plates") > 0, "brick and slab retention");
                Check(Count("SecondaryShatters") > 0, $"macro wall secondary shatter {Count("SecondaryShatters")}");
                var singleHouses = (IList)Field(range, "houses");
                int activeRenderers = (int)singleHouses[0].GetType().GetProperty("ActiveRenderers", Flags).GetValue(singleHouses[0]);
                int impactCount = (int)singleHouses[0].GetType().GetProperty("ImpactCount", Flags).GetValue(singleHouses[0]);
                Check(activeRenderers == 1, $"cold section recombine to 1 draw call ({activeRenderers})");
                Check(impactCount > 0, $"crack and scorch impacts recorded ({impactCount})");
                var piles = (IDictionary)Field(Field(range, "debris"), "piles");
                int culledFaces = 0;
                foreach (object batch in piles.Values)
                    culledFaces += (int)batch.GetType().GetProperty("CulledFaces", Flags).GetValue(batch);
                Check(culledFaces > 0, $"hidden cluster interior faces stripped ({culledFaces})");
                Call("Clear");
                Check(Count("Parts") == 0, "manual reset clears rubble");
                for (int i = -2; i <= 2; i++)
                    for (int j = -2; j <= 2; j++)
                        Call("Place", origin + new Vector3(i * 19, 0, j * 16), Quaternion.identity);
                Check(((IList)Field(range, "houses")).Count == 25, "25 houses");
                Call("SetTool", 3);
                Physics.SyncTransforms();
                for (int i = -2; i <= 2; i++)
                {
                    Call("Fire", new Ray(origin + new Vector3(i * 19 + 3.12f, 2.43f, -11), Vector3.forward));
                    Call("AdvanceShots", .5f);
                    Check((int)Field(range, "lastLoss") > 1000, "stress impact");
                    expected += (int)Field(range, "lastLoss");
                }
                shotTime = Time.realtimeSinceStartup;
            }
            else if (stage == 8)
            {
                var debris = Field(range, "debris");
                int active = (int)debris.GetType().GetProperty("Active").GetValue(debris);
                Check(active <= 128, $"stress budget {active}");
                Check(Count("Parts") == expected, $"stress transferred {expected}");
            }
            else if (stage == 9)
            {
                if (Time.realtimeSinceStartup - shotTime < 10) return;
                var debris = Field(range, "debris");
                int active = (int)debris.GetType().GetProperty("Active").GetValue(debris);
                Check(active == 0, $"settled {active}");
                Check(Count("Settled") == expected && Count("Moving") == 0,
                    $"resting {Count("Settled")} / {expected}, bricks {Count("Bricks")}, panels {Count("Plates")}");
                Capture("HM10-stress");
                float pileHeight = (float)debris.GetType().GetProperty("MaxPileHeight").GetValue(debris);
                float heapVolume = (float)debris.GetType().GetProperty("HeapVolume").GetValue(debris);
                // ~35k bricks/slabs across 5 houses must form compact, multi-layered 3D ruins (neither flat carpet nor tall pyramid).
                Check(pileHeight >= .32f && pileHeight <= 1.35f && heapVolume >= 22f && heapVolume <= 165f,
                    $"compact non-pyramidal rubble layers (max pile {pileHeight:F2} m, heap {heapVolume:F1} m3)");
                var houses = (IList)Field(range, "houses");
                object center = houses[12];
                int bricksPerImpact = Count("Bricks") / 5;
                // Remove every remaining support in one house, including those
                // beneath already settled fragments. Also exercises buffer growth.
                int last = (int)center.GetType().GetMethod("Hit").Invoke(center, new object[] {
                    origin + 3*Vector3.up, Vector3.forward, 20f, 6.1f, debris, Field(range, "support")
                });
                expected += last;
                Check(Count("DroppedAgain") > 0, $"lost support {Count("DroppedAgain")}");
                Check(Count("Bricks") == 20153 + 4*bricksPerImpact, $"complete house and four craters {Count("Bricks")}");
                Check(Count("Parts") == expected, "second impact retains earlier rubble");
                shotTime = Time.realtimeSinceStartup;
            }
            else if (stage == 10)
            {
                if (Time.realtimeSinceStartup - shotTime < 10) return;
                Capture("HM10-total");
                Check(Count("Settled") == expected, $"all resting {Count("Settled")} / {expected}");
                // Verify rapid-fire concurrent shots never tunnel through brick wall sections mid-split!
                Call("Reset");
                Call("SetTool", 0);
                Vector2[] brickTargets =
                {
                    new Vector2(2.65f, 1.75f), new Vector2(3.05f, 1.75f), new Vector2(3.42f, 1.75f),
                    new Vector2(2.65f, 2.43f), new Vector2(3.12f, 2.43f), new Vector2(3.42f, 2.43f)
                };
                for (int v = 0; v < brickTargets.Length; v++)
                    Call("Fire", new Ray(origin + new Vector3(brickTargets[v].x, brickTargets[v].y, -12f), Vector3.forward));
                Call("AdvanceShots", .25f);
                var shotsArr = (Array)Field(range, "shots");
                int flyingShots = 0;
                for (int sIdx = 0; sIdx < shotsArr.Length; sIdx++)
                    if ((float)Field(shotsArr.GetValue(sIdx), "remaining") > 0f) flyingShots++;
                Check(flyingShots == 0 && Count("Parts") >= 6,
                    $"rapid-fire brick volley zero tunneling (flying={flyingShots}, detached={Count("Parts")})");
                // Verify Weapon 4 ("5 Бомба" — 50x power) obliterates two adjacent intact houses (>40k parts) in one hit
                // and settles into a realistic, compact, flat-topped ruin without floating slabs or a tall pyramid!
                Call("Reset");
                Call("Place", origin + new Vector3(14f, 0f, 0f), Quaternion.identity);
                Call("SetTool", 4);
                Call("Fire", new Ray(origin + new Vector3(3.5f, 2.4f, -14f), Vector3.forward));
                Call("AdvanceShots", .7f);
                int bombLoss = (int)Field(range, "lastLoss");
                Check(bombLoss >= 40306, $"bomb 50x weapon obliterates two houses ({bombLoss})");
                shotTime = Time.realtimeSinceStartup;
            }
            else if (stage == 11)
            {
                if (Time.realtimeSinceStartup - shotTime < 6.5) return;
                var debris = Field(range, "debris");
                float bombPileH = (float)debris.GetType().GetProperty("MaxPileHeight").GetValue(debris);
                Check(Count("Moving") == 0 && bombPileH >= .28f && bombPileH <= 1.25f,
                    $"bomb ruin compact non-pyramidal pile (moving={Count("Moving")}, maxH={bombPileH:F2} m)");
                var cam = (Camera)Field(range, "camera");
                Vector3 savedPos = cam.transform.position;
                Quaternion savedRot = cam.transform.rotation;
                cam.transform.position = origin + new Vector3(6.5f, 1.35f, -12.5f);
                cam.transform.LookAt(origin + new Vector3(6.5f, .42f, 1.5f));
                Capture("HM10-bomb-pile");
                cam.transform.SetPositionAndRotation(savedPos, savedRot);
                Call("Clear");
                Check(((IList)Field(range, "houses")).Count == 0, "clear");
                game.Leave();
            }
            else if (stage == 12)
            {
                Check(Field(game, "range") == null && ((Camera)Field(game, "mapCamera")).enabled, "menu restored");
                game.StartRange();
                game.Leave();
                Check(game.State == null, "restart");
                Finish(failed ? 1 : 0);
            }
            stage++;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            Finish(1);
        }
    }
}
