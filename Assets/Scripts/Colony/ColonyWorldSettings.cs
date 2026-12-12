using UnityEngine;

namespace ColonyPrototype
{
    public enum TerrainQualityPreset
    {
        Standard = 0, // Обычное качество (без POM, одиночный масштаб, легче для слабых ПК)
        High = 1      // Высокое качество (с POM вблизи камеры, анти-тайлинг, трипланарные склоны)
    }

    [CreateAssetMenu(fileName = "ColonyWorldSettings", menuName = "Colony/World Settings")]
    public sealed class ColonyWorldSettings : ScriptableObject
    {
        [Header("Камера (скорость, колесо, наклон)")]
        [Tooltip("Скорость перемещения камеры клавишами WASD и Shift/Ctrl (было 25).")]
        public float cameraMoveSpeed = 48f;

        [Tooltip("Скорость перетаскивания камеры средней кнопкой мыши (было 0.6).")]
        public float cameraDragSpeed = 1.15f;

        [Tooltip("Скорость поворота камеры клавишами Q/E и мышью (было 140).")]
        public float cameraRotationSpeed = 230f;

        [Tooltip("Сила приближения/отдаления колесом мыши за один полный шаг оси (один щелчок ≈ 0.1 * значение).")]
        public float cameraZoomSpeed = 75f;

        [Tooltip("Минимальный угол наклона вверх (отрицательный = взгляд выше горизонта, до почти вертикали).")]
        [Range(-86f, 0f)]
        public float cameraMinPitch = -82f;

        [Tooltip("Максимальный угол наклона вниз.")]
        [Range(30f, 86f)]
        public float cameraMaxPitch = 82f;

        [Tooltip("Максимальная высота камеры над землёй, м.")]
        public float cameraMaxHeightAboveGround = 120f;

        [Tooltip("Минимальный зазор камеры над рельефом, м.")]
        public float cameraMinGroundClearance = 1.6f;

        [Header("Размер карты и детализация")]
        [Tooltip("Размер карты по X и Z в метрах (5000 = 5x5 км).")]
        public float mapSize = 5000f;

        [Tooltip("Разрешение карты высот (2049 ≈ 2.44м/точку, 4097 ≈ 1.22м/точку).")]
        public int heightmapResolution = 2049;

        [Tooltip("Разрешение текстур биомов и окраски поверхности.")]
        public int surfaceTextureResolution = 1024;

        [Tooltip("Максимальная высота TerrainData в метрах (должна вмещать краевые горы).")]
        public float maxTerrainHeight = 320f;

        [Tooltip("Базовая высота внутренней части карты (оставляет запас под каньоны и русла).")]
        public float baseInteriorElevation = 36f;

        [Tooltip("Перепад высот внутри карты (компактный масштаб относительно зданий 1×1 м).")]
        public float interiorReliefRange = 46f;

        [Header("Зерно генерации")]
        [Tooltip("Если включено, используется фиксированное зерно ниже.")]
        public bool useFixedSeed = false;

        [Tooltip("Фиксированное зерно для воспроизводимой генерации.")]
        public int fixedSeed = 421337;

        [Tooltip("Версия генератора рельефа (проверяется при загрузке сохранений).")]
        public int generatorVersion = 2;

        [Header("Масштаб рельефа и формы земли (компактнее и кучнее)")]
        [Tooltip("Длина волны крупного слоя (плато, возвышенности, низины), м.")]
        public float largeNoiseScale = 340f;

        [Tooltip("Длина волны среднего слоя (холмы и неровности склонов), м.")]
        public float mediumNoiseScale = 95f;

        [Tooltip("Вес среднего слоя шума.")]
        public float mediumNoiseWeight = 0.28f;

        [Tooltip("Длина волны мелкого слоя (лёгкая шероховатость), м.")]
        public float fineNoiseScale = 22f;

        [Tooltip("Вес мелкого слоя шума (слабый, чтобы не портить ровные площадки).")]
        public float fineNoiseWeight = 0.025f;

        [Tooltip("Уровень начала плато (0..1). Выше этого порога вершины выравниваются.")]
        [Range(0.45f, 0.85f)]
        public float plateauThreshold = 0.64f;

        [Tooltip("Сила выравнивания вершины плато (0..1).")]
        [Range(0.3f, 0.98f)]
        public float plateauFlatness = 0.86f;

        [Tooltip("Доля карты с резкими уступами/обрывами (0..1).")]
        [Range(0.05f, 0.45f)]
        public float escarpmentCoverage = 0.24f;

        [Tooltip("Количество проходов сглаживания после генерации высот (кроме уступов).")]
        [Range(0, 3)]
        public int smoothingPasses = 1;

        [Header("Стартовая площадка")]
        [Tooltip("Радиус ровной площадки вокруг точки высадки (50, 51), м.")]
        public float startFlatRadius = 26f;

        [Tooltip("Ширина плавного перехода от стартовой площадки к рельефу, м.")]
        public float startBlendWidth = 18f;

        [Header("Горное кольцо по краю карты")]
        [Tooltip("Ширина сплошной полосы высоких гор по краю карты, м.")]
        public float borderMountainWidth = 240f;

        [Tooltip("Высота горного кольца над базовым рельефом, м.")]
        public float borderMountainHeight = 200f;

        [Tooltip("Дополнительный отступ камеры от подножия горного кольца, м.")]
        public float cameraBorderMargin = 65f;

        [Header("Объекты на поверхности (масштаб под здания)")]
        [Tooltip("Количество узких каньонов/оврагов на всю карту.")]
        [Range(0, 60)]
        public int canyonCount = 26;

        [Tooltip("Минимальная/максимальная полуширина каньона, м.")]
        public Vector2 canyonHalfWidthRange = new Vector2(4.2f, 6.8f);

        [Tooltip("Минимальная/максимальная глубина каньона, м.")]
        public Vector2 canyonDepthRange = new Vector2(5.0f, 9.0f);

        [Tooltip("Минимальная/максимальная длина каньона, м.")]
        public Vector2 canyonLengthRange = new Vector2(55f, 130f);

        [Tooltip("Количество пересохших русел на всю карту.")]
        [Range(0, 80)]
        public int dryRiverbedCount = 38;

        [Tooltip("Минимальная/максимальная полуширина русла, м.")]
        public Vector2 riverbedHalfWidthRange = new Vector2(2.0f, 3.4f);

        [Tooltip("Минимальная/максимальная глубина русла, м.")]
        public Vector2 riverbedDepthRange = new Vector2(0.8f, 1.6f);

        [Tooltip("Максимальное количество небольших озерец на всю карту.")]
        [Range(0, 40)]
        public int pondCount = 22;

        [Tooltip("Минимальный/максимальный радиус озерца, м.")]
        public Vector2 pondRadiusRange = new Vector2(5.0f, 10.5f);

        [Tooltip("Количество скальных массивов и отдельных скал на карте.")]
        [Range(0, 3000)]
        public int rockCount = 1500;

        [Tooltip("Общий множитель размера скал (под масштаб зданий).")]
        [Range(0.2f, 2f)]
        public float rockScaleMultiplier = 0.48f;

        [Tooltip("Минимальный отступ от скалы для строительства, м.")]
        public float rockBuildClearance = 1.0f;

        [Header("Биомы и текстуры (Assets/Textures/Planet)")]
        [Tooltip("Профиль качества поверхности (Высокое / Обычное).")]
        public TerrainQualityPreset qualityPreset = TerrainQualityPreset.High;

        [Tooltip("Длина волны пятен биомов (крупные естественные области), м.")]
        public float biomeNoiseScale = 220f;

        [Tooltip("Ширина зоны плавного перехода между биомами (0.15..0.5).")]
        [Range(0.1f, 0.6f)]
        public float biomeBlendWidth = 0.34f;

        [Tooltip("Размер повторения текстур земли, м (меньше = крупнее камни/песок).")]
        public float textureTileSize = 4.5f;

        [Tooltip("Размер повторения скальной текстуры на склонах и обрывах, м.")]
        public float rockTileSize = 5.5f;

        [Tooltip("Выразительность перехода по карте высот текстур (проступание камешков на границе).")]
        [Range(0.05f, 1f)]
        public float heightBlendContrast = 0.32f;

        [Tooltip("Сила карты нормалей (объём бугорков и трещин).")]
        [Range(0f, 2f)]
        public float normalMapStrength = 1.15f;

        [Tooltip("Скрытие повторения (смешивание в двух масштабах с поворотом).")]
        public bool enableAntiTiling = true;

        [Header("Параллакс с учётом перекрытия (POM)")]
        [Tooltip("Простой переключатель: выключите для слабых компьютеров.")]
        public bool enableParallaxOcclusion = true;

        [Tooltip("Сила глубины параллакса (высота выдавливания камней и трещин).")]
        [Range(0f, 0.12f)]
        public float pomHeightScale = 0.042f;

        [Tooltip("Расстояние от камеры, на котором параллакс начинает ослабевать, м.")]
        public float pomFadeStartDistance = 20f;

        [Tooltip("Расстояние от камеры, на котором параллакс полностью отключается, м.")]
        public float pomFadeEndDistance = 52f;

        [Tooltip("Максимум шагов расчёта параллакса вблизи камеры.")]
        [Range(4, 24)]
        public int pomMaxSteps = 14;

        [Header("Наборы текстур планеты (назначаются из Assets/Textures/Planet)")]
        public Texture2D sandyDiffuse;
        public Texture2D sandyNormal;
        public Texture2D sandyHeight;
        public Texture2D sandyRoughness;

        public Texture2D riverDiffuse;
        public Texture2D riverNormal;
        public Texture2D riverHeight;
        public Texture2D riverRoughness;

        public Texture2D rockySteppeDiffuse;
        public Texture2D rockySteppeNormal;
        public Texture2D rockySteppeHeight;
        public Texture2D rockySteppeRoughness;

        public Texture2D cliffRockDiffuse;
        public Texture2D cliffRockNormal;
        public Texture2D cliffRockHeight;
        public Texture2D cliffRockRoughness;

        [Header("Правила строительства")]
        [Tooltip("Обычный размер здания (опорное значение), м.")]
        public float standardBuildingSize = 5f;

        [Tooltip("Максимальная разница высот под основанием здания, м.")]
        public float maxBuildHeightDiff = 0.5f;

        [Tooltip("Максимальный допустимый наклон земли под зданием, градусы.")]
        public float maxBuildSlopeDegrees = 5f;

        [Header("Выравнивание земли игроком")]
        [Tooltip("Размер квадрата правки земли, м.")]
        public float terraformBrushSize = 5f;

        [Tooltip("Шаг поднятия/опускания за одно нажатие, м.")]
        public float terraformStepHeight = 0.5f;

        [Tooltip("Ширина плавного слияния краёв правки с окружающей землёй, м.")]
        public float terraformBlendMargin = 4.5f;

        [Tooltip("Максимальное отклонение высоты от исходной (сгенерированной), м.")]
        public float terraformMaxDelta = 5f;

        [Header("Жители на склонах")]
        [Tooltip("Угол, с которого начинается замедление жителей, градусы.")]
        public float slopeSlowdownStartDegrees = 5f;

        [Tooltip("Угол, на котором достигается полное замедление (для плавного перехода), градусы.")]
        public float slopeSlowdownFullDegrees = 11f;

        [Tooltip("Множитель скорости жителей на склонах (0.5 = вдвое медленнее).")]
        [Range(0.1f, 1f)]
        public float slopeSpeedMultiplier = 0.5f;

        [Tooltip("Угол наклона, выше которого склон непроходим, градусы.")]
        [Range(20f, 70f)]
        public float impassableSlopeDegrees = 40f;

        [Header("Туман и видимость")]
        [Tooltip("Дальность полной видимости от ближайшей постройки, м.")]
        public float visibilityRadius = 500f;

        [Tooltip("Расстояние, на котором туман сгущается до полной непрозрачности, м.")]
        public float fogFadeDistance = 100f;

        [Tooltip("Цвет густого серо-фиолетового тумана.")]
        public Color fogColor = new Color(0.41f, 0.36f, 0.47f, 1f);

        [Tooltip("Плотность сгущения тумана (кривая перехода).")]
        [Range(0.5f, 3f)]
        public float fogDensityPower = 1.25f;

        [Header("Освещение и тени")]
        [Tooltip("Угол солнца над горизонтом, градусы (30–40°).")]
        [Range(15f, 65f)]
        public float sunElevationDegrees = 35f;

        [Tooltip("Азимут солнца, градусы.")]
        public float sunAzimuthDegrees = -38f;

        [Tooltip("Дальность теней (URP), м.")]
        public float shadowDistance = 260f;

        [Header("Цветовые оттенки сухой планеты (гармонизация с туманом)")]
        public Color lowlandColor = new Color(0.95f, 0.87f, 0.78f, 1f);
        public Color midlandColor = new Color(0.90f, 0.81f, 0.74f, 1f);
        public Color plateauColor = new Color(0.86f, 0.76f, 0.70f, 1f);
        public Color slopeRockColor = new Color(0.74f, 0.68f, 0.67f, 1f);
        public Color mountainColor = new Color(0.58f, 0.52f, 0.57f, 1f);
        public Color riverbedColor = new Color(0.76f, 0.71f, 0.67f, 1f);
        public Color moistGroundColor = new Color(0.56f, 0.53f, 0.52f, 1f);
        public Color waterColor = new Color(0.21f, 0.34f, 0.38f, 0.86f);

        [Header("Сохранения")]
        [Tooltip("Количество слотов сохранения.")]
        [Range(1, 30)]
        public int saveSlotCount = 10;

        public static ColonyWorldSettings CreateRuntimeDefault()
        {
            return CreateInstance<ColonyWorldSettings>();
        }

        public int SanitizedHeightmapResolution()
        {
            if (heightmapResolution >= 4097) return 4097;
            if (heightmapResolution >= 2049) return 2049;
            if (heightmapResolution >= 1025) return 1025;
            return 513;
        }
    }
}
