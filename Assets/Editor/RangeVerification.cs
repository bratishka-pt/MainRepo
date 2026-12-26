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
                var models = (Array)Field(range, "models");
                var model = models.GetValue(0);
                Check((int)Field(model, "bricks") == 21099, "worn model");
                foreach (string lod in new[] { "near", "far" })
                    Debug.Log($"HM10 {lod} triangles {((Mesh)Field(model, lod)).triangles.Length / 3}");
            }
            else if (stage == 1)
            {
                Capture("HM10-intact");
                Call("NextModel");
                Call("Place", origin, Quaternion.identity);
                Call("Place", origin + 18 * Vector3.right, Quaternion.Euler(0, 90, 0));
                Check(((IList)Field(range, "houses")).Count == 2, "overlap protection and second house");
                var model = ((Array)Field(range, "models")).GetValue(1);
                Check((int)Field(model, "bricks") == 20153, "original model");
                Call("NextModel");
            }
            else if (stage >= 2 && stage <= 5)
            {
                int weapon = stage - 2;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Call("SetTool", weapon);
                Call("Fire", new Ray(origin + new Vector3(3.12f, 2.43f, -12), Vector3.forward));
                Call("AdvanceShots", .5f);
                int lost = (int)Field(range, "lastLoss");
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
                if (Time.realtimeSinceStartup - shotTime < 3) return;
                Capture("HM10-ruins");
                Call("Clear");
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
                }
                shotTime = Time.realtimeSinceStartup;
            }
            else if (stage == 8)
            {
                var debris = Field(range, "debris");
                int active = (int)debris.GetType().GetProperty("Active").GetValue(debris);
                Check(active <= 128, $"stress budget {active}");
            }
            else if (stage == 9)
            {
                if (Time.realtimeSinceStartup - shotTime < 10) return;
                var debris = Field(range, "debris");
                int active = (int)debris.GetType().GetProperty("Active").GetValue(debris);
                Check(active == 0, $"settled {active}");
                Call("Clear");
                Check(((IList)Field(range, "houses")).Count == 0, "clear");
                game.Leave();
            }
            else if (stage == 10)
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
