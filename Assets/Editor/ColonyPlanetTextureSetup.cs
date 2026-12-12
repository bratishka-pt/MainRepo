using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using ColonyPrototype;

public static class ColonyPlanetTextureSetup
{
    private const string SettingsAssetPath = "Assets/Settings/ColonyWorldSettings.asset";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";

    private const string SandyDir = "Assets/Textures/Planet/sandy_gravel_02_4k.blend/textures";
    private const string RiverDir = "Assets/Textures/Planet/river_small_rocks_4k.blend/textures";
    private const string RockySteppeDir = "Assets/Textures/Planet/rocks_ground_03_4k.blend/textures";
    private const string CliffRockDir = "Assets/Textures/Planet/rocks_ground_05_4k.blend/textures";

    [MenuItem("Colony/Setup Planet Textures & Settings")]
    public static void ConfigureAll()
    {
        // Configure optimal mipmaps, anisotropy, normal-map type, linear/sRGB, and VRAM-efficient compression.
        ConfigureTextureSet(
            $"{SandyDir}/sandy_gravel_02_diff_4k.jpg",
            $"{SandyDir}/sandy_gravel_02_nor_gl_4k.exr",
            $"{SandyDir}/sandy_gravel_02_disp_4k.png",
            $"{SandyDir}/sandy_gravel_02_rough_4k.exr");

        ConfigureTextureSet(
            $"{RiverDir}/river_small_rocks_diff_4k.jpg",
            $"{RiverDir}/river_small_rocks_nor_gl_4k.exr",
            $"{RiverDir}/river_small_rocks_disp_4k.png",
            $"{RiverDir}/river_small_rocks_rough_4k.exr");

        ConfigureTextureSet(
            $"{RockySteppeDir}/rocks_ground_03_diff_4k.jpg",
            $"{RockySteppeDir}/rocks_ground_03_nor_gl_4k.exr",
            $"{RockySteppeDir}/rocks_ground_03_disp_4k.png",
            $"{RockySteppeDir}/rocks_ground_03_rough_4k.jpg");

        ConfigureTextureSet(
            $"{CliffRockDir}/rocks_ground_05_diff_4k.jpg",
            $"{CliffRockDir}/rocks_ground_05_nor_gl_4k.exr",
            $"{CliffRockDir}/rocks_ground_05_disp_4k.png",
            $"{CliffRockDir}/rocks_ground_05_rough_4k.jpg");

        AssetDatabase.Refresh();

        ColonyWorldSettings settings = AssetDatabase.LoadAssetAtPath<ColonyWorldSettings>(SettingsAssetPath);
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<ColonyWorldSettings>();
            AssetDatabase.CreateAsset(settings, SettingsAssetPath);
        }

        // Apply updated scale, camera, and biome defaults so existing asset gets the new tuning cleanly.
        ColonyWorldSettings defaults = ScriptableObject.CreateInstance<ColonyWorldSettings>();
        EditorUtility.CopySerialized(defaults, settings);
        settings.name = "ColonyWorldSettings";
        Object.DestroyImmediate(defaults);

        settings.sandyDiffuse = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SandyDir}/sandy_gravel_02_diff_4k.jpg");
        settings.sandyNormal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SandyDir}/sandy_gravel_02_nor_gl_4k.exr");
        settings.sandyHeight = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SandyDir}/sandy_gravel_02_disp_4k.png");
        settings.sandyRoughness = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SandyDir}/sandy_gravel_02_rough_4k.exr");

        settings.riverDiffuse = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RiverDir}/river_small_rocks_diff_4k.jpg");
        settings.riverNormal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RiverDir}/river_small_rocks_nor_gl_4k.exr");
        settings.riverHeight = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RiverDir}/river_small_rocks_disp_4k.png");
        settings.riverRoughness = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RiverDir}/river_small_rocks_rough_4k.exr");

        settings.rockySteppeDiffuse = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RockySteppeDir}/rocks_ground_03_diff_4k.jpg");
        settings.rockySteppeNormal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RockySteppeDir}/rocks_ground_03_nor_gl_4k.exr");
        settings.rockySteppeHeight = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RockySteppeDir}/rocks_ground_03_disp_4k.png");
        settings.rockySteppeRoughness = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RockySteppeDir}/rocks_ground_03_rough_4k.jpg");

        settings.cliffRockDiffuse = AssetDatabase.LoadAssetAtPath<Texture2D>($"{CliffRockDir}/rocks_ground_05_diff_4k.jpg");
        settings.cliffRockNormal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{CliffRockDir}/rocks_ground_05_nor_gl_4k.exr");
        settings.cliffRockHeight = AssetDatabase.LoadAssetAtPath<Texture2D>($"{CliffRockDir}/rocks_ground_05_disp_4k.png");
        settings.cliffRockRoughness = AssetDatabase.LoadAssetAtPath<Texture2D>($"{CliffRockDir}/rocks_ground_05_rough_4k.jpg");

        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();

        var scene = EditorSceneManager.OpenScene(ScenePath);
        ColonyRuntime runtime = Object.FindAnyObjectByType<ColonyRuntime>();
        if (runtime != null)
        {
            var so = new SerializedObject(runtime);
            SerializedProperty prop = so.FindProperty("worldSettings");
            if (prop != null)
            {
                prop.objectReferenceValue = settings;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        Debug.Log("PLANET_TEXTURES_SETUP_OK");
    }

    private static void ConfigureTextureSet(string diffPath, string normPath, string heightPath, string roughPath)
    {
        ConfigureSingle(diffPath, TextureImporterType.Default, sRgb: true, maxSize: 2048, aniso: 8);
        ConfigureSingle(normPath, TextureImporterType.NormalMap, sRgb: false, maxSize: 2048, aniso: 8);
        ConfigureSingle(heightPath, TextureImporterType.Default, sRgb: false, maxSize: 1024, aniso: 4);
        ConfigureSingle(roughPath, TextureImporterType.Default, sRgb: false, maxSize: 1024, aniso: 4);
    }

    private static void ConfigureSingle(string path, TextureImporterType type, bool sRgb, int maxSize, int aniso)
    {
        TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null)
        {
            Debug.LogWarning($"TextureImporter not found at: {path}");
            return;
        }

        bool dirty = false;
        if (importer.textureType != type) { importer.textureType = type; dirty = true; }
        if (importer.sRGBTexture != sRgb) { importer.sRGBTexture = sRgb; dirty = true; }
        if (!importer.mipmapEnabled) { importer.mipmapEnabled = true; dirty = true; }
        if (importer.filterMode != FilterMode.Trilinear) { importer.filterMode = FilterMode.Trilinear; dirty = true; }
        if (importer.wrapMode != TextureWrapMode.Repeat) { importer.wrapMode = TextureWrapMode.Repeat; dirty = true; }
        if (importer.anisoLevel != aniso) { importer.anisoLevel = aniso; dirty = true; }
        if (importer.maxTextureSize != maxSize) { importer.maxTextureSize = maxSize; dirty = true; }
        if (importer.textureCompression != TextureImporterCompression.Compressed)
        {
            importer.textureCompression = TextureImporterCompression.Compressed;
            dirty = true;
        }
        if (importer.streamingMipmaps != true)
        {
            importer.streamingMipmaps = true;
            dirty = true;
        }

        if (dirty)
            importer.SaveAndReimport();
    }
}
