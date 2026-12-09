namespace ColonyPrototype
{
    public enum ResearchKind { FortifiedPositions, FieldPacks, ModularAssembly }

    internal sealed class BuildingPlan
    {
        internal readonly string Name;
        internal readonly int Materials;
        internal readonly int CrewLimit;
        internal readonly int FoundationWork;
        internal readonly int AssemblyWork;

        internal int TotalWork => FoundationWork + AssemblyWork;

        internal BuildingPlan(string name, int materials, int crewLimit, int foundationWork, int assemblyWork)
        {
            Name = name;
            Materials = materials;
            CrewLimit = crewLimit;
            FoundationWork = foundationWork;
            AssemblyWork = assemblyWork;
        }
    }

    internal sealed class ResearchPlan
    {
        internal readonly string Name;
        internal readonly string Effect;
        internal readonly ResearchKind? Requires;
        internal readonly int Duration;
        internal const int BlueprintCost = 1;

        internal ResearchPlan(string name, string effect, ResearchKind? requires, int duration)
        {
            Name = name;
            Effect = effect;
            Requires = requires;
            Duration = duration;
        }
    }

    internal static class ColonyDevelopment
    {
        private static readonly BuildingPlan[] Buildings =
        {
            new BuildingPlan("Жилой модуль", 10, 2, 6, 12),
            new BuildingPlan("Ферма", 12, 2, 4, 10),
            new BuildingPlan("Блокпост", 16, 2, 8, 16),
            new BuildingPlan("Дорога", 2, 1, 2, 3)
        };

        private static readonly ResearchPlan[] Research =
        {
            new ResearchPlan("Усиленные позиции", "+1 к стойкости каждого защитника в бою", null, 1),
            new ResearchPlan("Полевые ранцы", "+6 ед. к вместимости носильщика", ResearchKind.FortifiedPositions, 2),
            new ResearchPlan("Сборные конструкции", "+50% к скорости работы строителей", ResearchKind.FortifiedPositions, 2)
        };

        internal static BuildingPlan GetBuilding(BuildingKind kind)
        {
            int index = (int)kind;
            return index >= 0 && index < Buildings.Length ? Buildings[index] : null;
        }

        internal static ResearchPlan GetResearch(ResearchKind kind)
        {
            int index = (int)kind;
            return index >= 0 && index < Research.Length ? Research[index] : null;
        }
    }
}
