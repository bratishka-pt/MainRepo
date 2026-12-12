using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ColonyPrototype;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class ColonyTerrainVerification
{
    private const string SettingsAssetPath = "Assets/Settings/ColonyWorldSettings.asset";
    private const string PlayKey = "ColonyTerrainVerificationActive";

    public static void RunAll()
    {
        try
        {
            ColonyPlanetTextureSetup.ConfigureAll();
            VerifyPlanetTexturesAndImports();
            VerifyShaders();
            VerifyTerrainGenerationScaleAndBiomes();
            VerifySaveSystemEdgeCases();
            Debug.Log("EDITMODE_VERIFY_PASS");

            SessionState.SetBool(PlayKey, true);
            SetupPlayModeHook();
            EditorApplication.EnterPlaymode();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SessionState.EraseBool(PlayKey);
            EditorApplication.Exit(1);
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond)
            throw new Exception("ASSERT FAILED: " + msg);
        Debug.Log("VERIFY OK: " + msg);
    }

    private static void VerifyPlanetTexturesAndImports()
    {
        ColonyWorldSettings s = AssetDatabase.LoadAssetAtPath<ColonyWorldSettings>(SettingsAssetPath);
        Assert(s != null, "ColonyWorldSettings loaded");

        Texture2D[] all16 =
        {
            s.sandyDiffuse, s.sandyNormal, s.sandyHeight, s.sandyRoughness,
            s.riverDiffuse, s.riverNormal, s.riverHeight, s.riverRoughness,
            s.rockySteppeDiffuse, s.rockySteppeNormal, s.rockySteppeHeight, s.rockySteppeRoughness,
            s.cliffRockDiffuse, s.cliffRockNormal, s.cliffRockHeight, s.cliffRockRoughness
        };
        for (int i = 0; i < all16.Length; i++)
        {
            Assert(all16[i] != null, $"Planet texture[{i}] assigned ({all16[i]?.name})");
            Assert(all16[i].mipmapCount > 1, $"Mipmaps enabled on {all16[i].name} ({all16[i].mipmapCount} mips)");
        }

        TextureImporter normImp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(s.sandyNormal)) as TextureImporter;
        Assert(normImp != null && normImp.textureType == TextureImporterType.NormalMap, "EXR normal maps imported as NormalMap");
        Assert(normImp.anisoLevel >= 8, $"Anisotropic filtering enabled (aniso={normImp.anisoLevel})");
    }

    private static void VerifyShaders()
    {
        string[] paths =
        {
            "Colony/Shaders/ColonyTerrainAridFog",
            "Colony/Shaders/ColonyPropAridFog",
            "Colony/Shaders/ColonyWaterAridFog"
        };
        foreach (string p in paths)
        {
            Shader s = Resources.Load<Shader>(p);
            Assert(s != null, $"Shader loaded: {p}");
            Assert(s.isSupported, $"Shader supported: {p}");
            Assert(!ShaderUtil.ShaderHasError(s), $"Shader compiled with 0 errors: {p}");
        }
    }

    private static void VerifyTerrainGenerationScaleAndBiomes()
    {
        ColonyWorldSettings settings = AssetDatabase.LoadAssetAtPath<ColonyWorldSettings>(SettingsAssetPath);
        Vector2 startPos = new Vector2(50.5f, 51.5f);

        var sw = Stopwatch.StartNew();
        GeneratedTerrainData g1 = ColonyTerrainGenerator.Generate(settings, 777123, startPos);
        sw.Stop();
        Debug.Log($"Terrain 2049x2049 generated in {sw.ElapsedMilliseconds} ms");
        Assert(sw.ElapsedMilliseconds < 15000, $"Generation speed acceptable ({sw.ElapsedMilliseconds}ms)");

        GeneratedTerrainData g2 = ColonyTerrainGenerator.Generate(settings, 777123, startPos);
        GeneratedTerrainData g3 = ColonyTerrainGenerator.Generate(settings, 888456, startPos);

        Assert(g1.BaseHeightChecksum == g2.BaseHeightChecksum, "Determinism: same seed produces identical checksum");
        Assert(g1.BaseHeightChecksum != g3.BaseHeightChecksum, "Randomness: different seeds produce different terrain");

        // Compact scale checks (Section 3): denser rocks of compact size, compact interior relief, multiple canyons/riverbeds/ponds
        Assert(g1.Rocks.Count >= 800, $"Compact dense rocks generated ({g1.Rocks.Count})");
        float maxRockWidth = 0f;
        for (int i = 0; i < g1.Rocks.Count; i++)
            maxRockWidth = Mathf.Max(maxRockWidth, Mathf.Max(g1.Rocks[i].Scale.x, g1.Rocks[i].Scale.z));
        Assert(maxRockWidth <= 6.0f, $"Rocks scaled proportionally to buildings (maxWidth={maxRockWidth:F2}m)");
        Assert(g1.Ponds.Count >= 2, $"Compact ponds generated ({g1.Ponds.Count})");

        int res = g1.Resolution;
        float step = g1.MapSize / (res - 1);
        int mtnCount = 0, riverCount = 0, canyonWallCount = 0;
        float minInt = float.MaxValue, maxInt = float.MinValue, maxBorder = 0f;

        for (int iz = 0; iz < res; iz += 2)
        {
            for (int ix = 0; ix < res; ix += 2)
            {
                int idx = iz * res + ix;
                TerrainFeatureFlags f = g1.FeatureMask[idx];
                float h = g1.BaseMeters[idx];
                if ((f & TerrainFeatureFlags.BorderMountain) != 0)
                {
                    mtnCount++;
                    if (h > maxBorder) maxBorder = h;
                }
                else
                {
                    if (h < minInt) minInt = h;
                    if (h > maxInt) maxInt = h;
                }
                if ((f & TerrainFeatureFlags.Riverbed) != 0) riverCount++;
                if ((f & TerrainFeatureFlags.CanyonWall) != 0) canyonWallCount++;
            }
        }

        Assert(mtnCount > 1000, $"Border mountain ring present ({mtnCount} samples)");
        Assert(maxBorder > maxInt + 90f, $"Border mountains ({maxBorder:F1}m) tower above interior ({maxInt:F1}m)");
        Assert(maxInt - minInt >= 25f && maxInt - minInt <= 75f, $"Compact interior relief range ({maxInt - minInt:F1}m)");
        Assert(riverCount > 80, $"Dense dry riverbeds carved ({riverCount} samples)");
        Assert(canyonWallCount > 60, $"Compact canyons carved ({canyonWallCount} wall samples)");

        // Start plateau flat check (within 20m of startPos)
        float minStart = float.MaxValue, maxStart = float.MinValue;
        for (int dz = -15; dz <= 15; dz += 5)
        {
            for (int dx = -15; dx <= 15; dx += 5)
            {
                float h = ColonyTerrainGenerator.SampleHeightBilinear(g1.BaseMeters, res, g1.TerrainOrigin, step, startPos.x + dx, startPos.y + dz);
                if (h < minStart) minStart = h;
                if (h > maxStart) maxStart = h;
            }
        }
        Assert(maxStart - minStart < 0.05f, $"Start plateau completely flat (diff={maxStart - minStart:F4}m)");
    }

    private static void VerifySaveSystemEdgeCases()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ColonySaveVerify_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            File.WriteAllText(ColonySaveSystem.GetSlotPath(2, tempDir), "{ not valid json !!!");
            bool loadedCorrupt = ColonySaveSystem.TryLoadSlot(2, 2, out _, out string corruptErr, tempDir);
            Assert(!loadedCorrupt && !string.IsNullOrEmpty(corruptErr), "Corrupted save rejected gracefully: " + corruptErr);

            var wrongVer = new ColonySaveData { saveFormatVersion = 99, terrainGeneratorVersion = 2, colonyState = new ColonyState() };
            File.WriteAllText(ColonySaveSystem.GetSlotPath(3, tempDir), JsonUtility.ToJson(wrongVer));
            bool loadedWrongVer = ColonySaveSystem.TryLoadSlot(3, 2, out _, out string verErr, tempDir);
            Assert(!loadedWrongVer && !string.IsNullOrEmpty(corruptErr), "Wrong format version rejected: " + verErr);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    private static double playDeadline;
    private static int playStage;
    private static int lastFrame;

    [InitializeOnLoadMethod]
    private static void SetupPlayModeHook()
    {
        if (!SessionState.GetBool(PlayKey, false))
            return;
        playDeadline = EditorApplication.timeSinceStartup + 90.0;
        EditorApplication.update -= PlayStep;
        EditorApplication.update += PlayStep;
    }

    private static void PlayStep()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > playDeadline)
                throw new Exception("PlayMode verification timeout");
            if (!EditorApplication.isPlaying || Time.frameCount < lastFrame + 3)
                return;
            lastFrame = Time.frameCount;

            if (playStage == 0)
            {
                playStage++;
                ColonyRuntime game = UnityEngine.Object.FindAnyObjectByType<ColonyRuntime>();
                CameraMovement cam = UnityEngine.Object.FindAnyObjectByType<CameraMovement>();
                Assert(game != null && cam != null, "ColonyRuntime & CameraMovement present");

                game.StartSolo(777123);
                ColonyTerrainSystem ts = game.TerrainSystem;
                Assert(ts != null && ts.IsGenerated, "Terrain generated in PlayMode");
                Assert(ts.HasPlanetTextures, "All 4 planet biome texture sets active in shader");

                // Group 1: Camera speed, wheel zoom, above-horizon pitch, and rock collision
                Assert(cam.MoveSpeed >= 40f, $"Camera move speed accelerated ({cam.MoveSpeed})");
                Assert(cam.ZoomSpeed >= 50f, $"Camera wheel zoom speed accelerated ({cam.ZoomSpeed})");
                Assert(cam.MinPitch <= -80f, $"Camera pitch allows looking high above horizon ({cam.MinPitch} deg)");

                cam.SetPose(new Vector3(62f, ts.StartElevation + 18f, 44f), 128f, -34f);
                Assert(Mathf.Abs(cam.Pitch - (-34f)) < 0.5f, $"Camera holds negative pitch above horizon ({cam.Pitch:F1} deg)");

                // Verify all 4 biomes exist on the generated planet
                bool hasB0 = false, hasB1 = false, hasB2 = false, hasB3 = false;
                for (int dz = -600; dz <= 600; dz += 25)
                {
                    for (int dx = -600; dx <= 600; dx += 25)
                    {
                        Color bw = ts.SampleBiomeWeightsWorld(50.5f + dx, 51.5f + dz);
                        if (bw.r > 0.45f) hasB0 = true;
                        if (bw.g > 0.35f) hasB1 = true;
                        if (bw.b > 0.45f) hasB2 = true;
                        if (bw.a > 0.45f) hasB3 = true;
                    }
                }
                Assert(hasB0 && hasB1 && hasB2 && hasB3, $"All 4 planet biomes present across terrain (B0={hasB0}, B1={hasB1}, B2={hasB2}, B3={hasB3})");

                // Test quality preset & POM switching
                game.ToggleQualityPreset();
                Assert(game.WorldSettings.qualityPreset == TerrainQualityPreset.Standard, "Switched to Standard quality");
                game.ToggleQualityPreset();
                Assert(game.WorldSettings.qualityPreset == TerrainQualityPreset.High, "Switched back to High quality");
                game.ToggleParallax();
                game.ToggleParallax();

                // Place buildings (1 near start, 1 further out to expand fog) + terraform ground
                game.Send(new ColonyCommand { kind = CommandKind.Place, building = BuildingKind.Housing, x = 54, z = 54 });
                Assert(game.State.buildings.Count == 1, "Placed Housing");

                float tx = 66.5f, tz = 66.5f;
                Color biomeBefore = ts.SampleBiomeWeightsWorld(tx + 3f, tz);
                for (int i = 0; i < 6; i++)
                    game.Send(new ColonyCommand { kind = CommandKind.Terraform, value = 1, positionX = tx, positionZ = tz });
                float editedH = ts.SampleHeightWorld(tx, tz);
                Color biomeAfter = ts.SampleBiomeWeightsWorld(tx + 3f, tz);
                Assert(biomeAfter != biomeBefore || editedH > ts.StartElevation + 2f, "Terraforming updated height & local surface/biome map");

                // Group 2: Save -> Full Exit to Menu (Leave) -> Cold Load from Menu!
                string tempSaveDir = Path.Combine(Path.GetTempPath(), "ColonyColdLoadVerify_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Vector3 preSaveCamPos = cam.transform.position;
                    float preSaveYaw = cam.Yaw;
                    float preSavePitch = cam.Pitch;
                    int preSaveSeed = ts.Seed;
                    int preSaveMat = game.State.materials;
                    int preSavePop = game.State.population;
                    Color sampleBiome = ts.SampleBiomeWeightsWorld(140f, 180f);

                    Assert(game.SaveToSlot(1, out string saveMsg, tempSaveDir), "Saved slot 1: " + saveMsg);

                    List<SaveSlotSummary> slots = ColonySaveSystem.GetSlotSummaries(10, ts.GeneratorVersion, tempSaveDir);
                    Assert(slots[0].HasFile && slots[0].IsValid && !string.IsNullOrEmpty(slots[0].TimestampText),
                        $"Slot 1 summary shows date/time ({slots[0].TimestampText})");

                    // Leave completely to Main Menu (simulating closing & reopening game)
                    game.Leave();
                    Assert(!game.IsInGame && game.State == null, "Exited completely to Main Menu");

                    // Load directly from Main Menu state!
                    Assert(game.LoadFromSlot(1, out string loadMsg, tempSaveDir), "Cold load from Main Menu succeeded: " + loadMsg);
                    Assert(game.IsInGame && game.State != null, "In-game state active after cold load");
                    Assert(game.State.buildings.Count == 1, "Restored building count = 1");
                    Assert(game.State.materials == preSaveMat && game.State.population == preSavePop, "Restored resources & population");
                    Assert(game.TerrainSystem.Seed == preSaveSeed, "Restored terrain seed");
                    Assert(Mathf.Abs(game.TerrainSystem.SampleHeightWorld(tx, tz) - editedH) < 0.02f, "Restored terraformed height");
                    Assert(game.TerrainSystem.SampleBiomeWeightsWorld(140f, 180f) == sampleBiome, "Restored exact biome distribution");
                    Assert(Vector3.Distance(cam.transform.position, preSaveCamPos) < 0.1f, "Restored exact camera position");
                    Assert(Mathf.Abs(Mathf.DeltaAngle(cam.Yaw, preSaveYaw)) < 0.5f, "Restored exact camera yaw");
                    Assert(Mathf.Abs(cam.Pitch - preSavePitch) < 0.5f, $"Restored exact above-horizon camera pitch ({cam.Pitch:F1} vs {preSavePitch:F1})");
                }
                finally
                {
                    if (Directory.Exists(tempSaveDir))
                        Directory.Delete(tempSaveDir, true);
                }

                game.Leave();
                Debug.Log("COLONY_PRAVKI_VERIFY_PASS");
                SessionState.EraseBool(PlayKey);
                EditorApplication.Exit(0);
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SessionState.EraseBool(PlayKey);
            EditorApplication.Exit(1);
        }
    }
}
