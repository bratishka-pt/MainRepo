using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace ColonyPrototype
{
    [Serializable]
    public struct SavedVector2
    {
        public float x;
        public float z;
    }

    [Serializable]
    public sealed class ColonySaveData
    {
        public int saveFormatVersion = ColonySaveSystem.CurrentFormatVersion;
        public long savedAtUtcTicks;
        public string savedAtLocalText;
        public int gameDay;
        public int gameTickInDay;
        public int population;
        public int buildingCount;

        public int terrainSeed;
        public int riverLayout;
        public int terrainGeneratorVersion;
        public string baseHeightChecksumHex;
        public List<TerrainDeltaEntry> terrainDeltas = new List<TerrainDeltaEntry>();
        public List<SavedVector2> exploredVisibilityCenters = new List<SavedVector2>();

        public ColonyState colonyState;
        public ColonySimulationSnapshot simulationSnapshot;
        public float timeToTick;
        public float timeSinceMovementStep;
        public bool pausedState;

        public float cameraX;
        public float cameraY;
        public float cameraZ;
        public float cameraYaw;
        public float cameraPitch;
    }

    public readonly struct SaveSlotSummary
    {
        public readonly int SlotNumber;
        public readonly bool HasFile;
        public readonly bool IsValid;
        public readonly string TimestampText;
        public readonly string GameTimeText;
        public readonly string DetailsText;
        public readonly string ErrorText;

        public SaveSlotSummary(int slotNumber, bool hasFile, bool isValid,
            string timestampText, string gameTimeText, string detailsText, string errorText)
        {
            SlotNumber = slotNumber;
            HasFile = hasFile;
            IsValid = isValid;
            TimestampText = timestampText;
            GameTimeText = gameTimeText;
            DetailsText = detailsText;
            ErrorText = errorText;
        }
    }

    public static class ColonySaveSystem
    {
        public const int CurrentFormatVersion = 12;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, true);

        public static string SaveDirectory => Path.Combine(Application.persistentDataPath, "ColonySaves");

        public static string GetSlotPath(int slotNumber, string overrideDirectory = null)
        {
            string dir = string.IsNullOrEmpty(overrideDirectory) ? SaveDirectory : overrideDirectory;
            return Path.Combine(dir, $"slot_{slotNumber:D2}.json");
        }

        public static bool TrySaveSlot(int slotNumber, ColonySaveData data, out string error, string overrideDirectory = null)
        {
            error = null;
            if (slotNumber < 1)
            {
                error = "Некорректный номер слота сохранения.";
                return false;
            }
            if (data == null || data.colonyState == null)
            {
                error = "Нет данных игры для сохранения.";
                return false;
            }

            string dir = string.IsNullOrEmpty(overrideDirectory) ? SaveDirectory : overrideDirectory;
            string finalPath = GetSlotPath(slotNumber, dir);
            string tmpPath = finalPath + ".tmp";
            string bakPath = finalPath + ".bak";

            try
            {
                Directory.CreateDirectory(dir);
                data.saveFormatVersion = CurrentFormatVersion;
                DateTime nowUtc = DateTime.UtcNow;
                data.savedAtUtcTicks = nowUtc.Ticks;
                data.savedAtLocalText = nowUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

                string json = JsonUtility.ToJson(data, false);
                if (string.IsNullOrEmpty(json))
                {
                    error = "Не удалось подготовить данные сохранения.";
                    return false;
                }

                byte[] bytes = Utf8NoBom.GetBytes(json);

                // Safe atomic write: write to temp file and flush to disk before replacing existing save.
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(finalPath))
                {
                    File.Replace(tmpPath, finalPath, bakPath, true);
                    TryDeleteQuietly(bakPath);
                }
                else
                {
                    File.Move(tmpPath, finalPath);
                }

                return true;
            }
            catch (IOException ioEx)
            {
                TryDeleteQuietly(tmpPath);
                error = "Ошибка записи (возможно, недостаточно места на диске): " + ioEx.Message;
                return false;
            }
            catch (UnauthorizedAccessException authEx)
            {
                TryDeleteQuietly(tmpPath);
                error = "Нет прав доступа к папке сохранений: " + authEx.Message;
                return false;
            }
            catch (Exception ex)
            {
                TryDeleteQuietly(tmpPath);
                error = "Не удалось сохранить игру: " + ex.Message;
                return false;
            }
        }

        public static bool TryLoadSlot(int slotNumber, int expectedGeneratorVersion, out ColonySaveData data, out string error, string overrideDirectory = null)
        {
            data = null;
            error = null;
            string path = GetSlotPath(slotNumber, overrideDirectory);
            if (!File.Exists(path))
            {
                error = $"Слот {slotNumber} пуст.";
                return false;
            }

            try
            {
                string json = File.ReadAllText(path, Utf8NoBom);
                if (string.IsNullOrWhiteSpace(json))
                {
                    error = $"Файл слота {slotNumber} пуст или повреждён.";
                    return false;
                }

                ColonySaveData parsed = JsonUtility.FromJson<ColonySaveData>(json);
                if (parsed == null)
                {
                    error = $"Файл слота {slotNumber} повреждён.";
                    return false;
                }

                if (parsed.saveFormatVersion <= 0)
                {
                    error = $"Файл слота {slotNumber} повреждён (нет версии формата).";
                    return false;
                }

                if (parsed.saveFormatVersion < 7)
                {
                    error = "Мир создан до обновления экономики. Начните новую игру.";
                    return false;
                }

                if (parsed.saveFormatVersion > CurrentFormatVersion)
                {
                    error = $"Несовместимая версия сохранения (файл v{parsed.saveFormatVersion}, требуется v{CurrentFormatVersion}).";
                    return false;
                }

                if (parsed.terrainGeneratorVersion != expectedGeneratorVersion)
                {
                    error = $"Несовместимая версия генератора рельефа (файл v{parsed.terrainGeneratorVersion}, текущая v{expectedGeneratorVersion}).";
                    return false;
                }

                if (parsed.colonyState == null || parsed.colonyState.buildings == null ||
                    parsed.colonyState.logistics == null || parsed.colonyState.logistics.people == null)
                {
                    error = $"Данные колонии в слоте {slotNumber} повреждены.";
                    return false;
                }

                // Version 7 had only brick orders. Keep those intact and grant the missing industrial stock once.
                if (parsed.saveFormatVersion == 7)
                    parsed.colonyState.materials = ColonyState.StartingMaterials;
                if (parsed.saveFormatVersion < 10)
                {
                    parsed.colonyState.city = new CityState();
                    parsed.colonyState.society = new SocietyState();
                }
                if (parsed.saveFormatVersion < 11)
                    parsed.colonyState.frontier = new FrontierState();
                if (parsed.saveFormatVersion < 12)
                {
                    parsed.colonyState.army = new ArmyState();
                    parsed.saveFormatVersion = CurrentFormatVersion;
                }

                if (parsed.colonyState.fortifications == null || parsed.colonyState.fortifications.Length < 3)
                    parsed.colonyState.fortifications = new int[3];
                if (parsed.terrainDeltas == null)
                    parsed.terrainDeltas = new List<TerrainDeltaEntry>();
                if (parsed.exploredVisibilityCenters == null)
                    parsed.exploredVisibilityCenters = new List<SavedVector2>();

                data = parsed;
                return true;
            }
            catch (DecoderFallbackException)
            {
                error = $"Файл слота {slotNumber} повреждён (неверная кодировка).";
                return false;
            }
            catch (ArgumentException)
            {
                error = $"Файл слота {slotNumber} повреждён (ошибка формата JSON).";
                return false;
            }
            catch (IOException ioEx)
            {
                error = $"Не удалось прочитать слот {slotNumber}: " + ioEx.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = $"Ошибка загрузки слота {slotNumber}: " + ex.Message;
                return false;
            }
        }

        public static List<SaveSlotSummary> GetSlotSummaries(int slotCount, int expectedGeneratorVersion, string overrideDirectory = null)
        {
            int count = Mathf.Clamp(slotCount, 1, 30);
            var list = new List<SaveSlotSummary>(count);
            for (int i = 1; i <= count; i++)
            {
                string path = GetSlotPath(i, overrideDirectory);
                if (!File.Exists(path))
                {
                    list.Add(new SaveSlotSummary(i, false, false, "", "", "Свободный слот", null));
                    continue;
                }

                if (TryLoadSlot(i, expectedGeneratorVersion, out ColonySaveData data, out string err, overrideDirectory))
                {
                    string ts = string.IsNullOrEmpty(data.savedAtLocalText) ? "—" : data.savedAtLocalText;
                    string gameTime = $"День {Mathf.Max(1, data.gameDay)} · такт {Mathf.Clamp(data.gameTickInDay, 1, ColonySimulation.TicksPerDay)}/{ColonySimulation.TicksPerDay}";
                    string details = $"Жителей: {data.population} · Построек: {data.buildingCount}";
                    list.Add(new SaveSlotSummary(i, true, true, ts, gameTime, details, null));
                }
                else
                {
                    list.Add(new SaveSlotSummary(i, true, false, "", "", "", err));
                }
            }
            return list;
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }
    }
}
