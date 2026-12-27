using System;

namespace ColonyPrototype
{
    public enum PlanetEvent { Calm, Bloom, Flood, Migration, SilverStorm, Subsidence }

    [Serializable]
    public sealed class FrontierState
    {
        public int[] stock = new int[CargoStock.Count], made = new int[CargoStock.Count], dropped = new int[CargoStock.Count];
        public int suppliers, packBonus, emissions, lastEmissions;
        public string delivery;
        public int[] vegetation = { 90, 85, 92 };
        // One population per species and district. Individuals are moved, never copied, during migration.
        public int[] wild = { 14, 8, 10, 9, 12, 12, 8, 10, 11, 9, 14, 8 };
        public int[] residue = new int[3];
        public int lostSpecies, migrations, bloomCycles;
        public int dustBonus, filterBonus, crisisSite, lastCuts, crisisX, crisisZ;
        public string natureReport = "Биосфера в равновесии.";
        public int[] trust = { 65, 65 }, funds = { 7, 7 };
        public int proposal, proposedBy, decisionId, expires, nextProposal, path, nextPath, pathDays, achieved;
        public int stableDays, breachesAtReview, autonomyDay;
        public int civicUntil, reliefUntil, guardUntil, logisticsUntil, emergencyUntil, nextEmergency;
        public string councilReport = "Совместных решений пока нет.";
        public static readonly string[] Regions = { "Запад", "Долина", "Восток" };
        public static readonly string[] Animals = { "Стеклопряды", "Речные гребни", "Пепельные веера", "Вьючные складни" };
        public static readonly string[] Jobs =
        {
            "Плетут волокно. Мастерская превращает 2 волокна в 2 стройматериала.",
            "Фильтруют воду и снижают загрязнение реки. Питомник нужен у берега или с водопроводом.",
            "Собирают серебряную пыль. Облака рассеиваются быстрее, загрязнение почвы снижается.",
            "Сопровождают носильщиков. Повышают вместимость грузов, в том числе строительных."
        };
        public static readonly string[] Seasons = { "Пробуждение", "Сезон ливней", "Сухой сезон", "Холодный сезон" };
        public static readonly string[] Events = { "Спокойно", "Массовое цветение", "Разлив рек", "Миграция стад", "Серебряная буря", "Просадка грунта" };
        public static readonly string[] Consequences =
        {
            "Сезонные условия без дополнительных происшествий.",
            "Растительность восстанавливается. Фермы дают на 30% больше урожая.",
            "У берегов замедляется движение, транспортные маршруты и вывоз отходов приостанавливаются.",
            "Часть стад переходит в другие районы. Загрязнение дополнительно вытесняет животных.",
            "Ветер поднимает пыль над вскрытыми участками. Перевозки замедляются. Вентиляция смягчает последствия.",
            "Возможна остановка шахты на сутки. Поверхностные фундаменты защищают её от просадки."
        };

        internal static int Region(float x) => x < ColonyLogistics.LandingX - 6 ? 0 :
            x > ColonyLogistics.LandingX + 6 ? 2 : 1;
        internal static int Day(int tick) => tick / ColonySimulation.TicksPerDay;
        internal static int Season(int tick) => Day(tick) / 3 % 4;
        internal static PlanetEvent Weather(int tick) => (Day(tick) % 12) switch
        {
            2 => PlanetEvent.Bloom, 4 => PlanetEvent.Flood, 7 => PlanetEvent.Migration,
            9 => PlanetEvent.SilverStorm, 11 => PlanetEvent.Subsidence, _ => PlanetEvent.Calm
        };
        internal int WildCount(int species) => wild[species] + wild[species + 4] + wild[species + 8];
        internal int Green => (vegetation[0] + vegetation[1] + vegetation[2]) / 3;
        internal float HarvestFactor(ColonyState s, ColonyBuilding b)
        {
            int area = Region(b.Footprint.X);
            float scale = 1f + (Weather(s.tick) == PlanetEvent.Bloom ? 0.30f : 0f);
            if (vegetation[area] < 40) scale -= 0.25f;
            if (s.border.riverPollution >= 20 && b.Served(ServiceKind.Water)) scale -= 0.2f;
            if (Season(s.tick) == 3 && path != 2) scale -= 0.15f;
            if (path == 1) scale += 0.2f;
            return scale;
        }

        internal void Restore(ColonyState s)
        {
            if (s.soil != null) s.soil.protectedCells ??= new System.Collections.Generic.List<long>();
            foreach (ColonyBuilding b in s.buildings)
                if (b.bins == null || b.bins.Length != CargoStock.Count) Array.Resize(ref b.bins, CargoStock.Count);
            if (stock == null || stock.Length != CargoStock.Count) Array.Resize(ref stock, CargoStock.Count);
            if (made == null || made.Length != CargoStock.Count) Array.Resize(ref made, CargoStock.Count);
            dropped = new int[CargoStock.Count];
            if (wild == null || wild.Length != 12) wild = new FrontierState().wild;
            if (vegetation == null || vegetation.Length != 3) vegetation = new FrontierState().vegetation;
            if (residue == null || residue.Length != 3) residue = new int[3];
            if (trust == null || trust.Length != 2) trust = new[] { 65, 65 };
            if (funds == null || funds.Length != 2) funds = new[] { 7, 7 };
        }
    }
}
