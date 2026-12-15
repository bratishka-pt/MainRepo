using System;
using System.Collections.Generic;

namespace ColonyPrototype
{
    public sealed partial class ColonySimulation
    {
        internal const int PitCapacity = 3;
        internal const float MiningDuration = 10f;
        internal const int FactoryCrew = 4;
        internal const float SecondsPerBrick = 0.5f;
        private readonly Random clayRandom = new Random();

        private bool SendToPit(ColonyCommand command, out string error)
        {
            ColonyBuilding pit = State.buildings.Find(b => b.id == command.buildingId &&
                b.kind == BuildingKind.ClayPit && b.IsComplete);
            if (pit == null)
                return Reject("Выберите готовый глиняный карьер.", out error);
            if (command.personIds == null || command.personIds.Length == 0 ||
                command.personIds.Length > PitCapacity - pit.assignedWorkers)
                return Reject($"Свободных мест в карьере · {PitCapacity - pit.assignedWorkers}.", out error);

            // Validate the entire selection on the host before committing anyone.
            var people = new List<ColonyPerson>();
            foreach (int id in command.personIds)
            {
                ColonyPerson person = State.logistics.people.Find(p => p.id == id);
                if (person == null || !person.CanMine || people.Contains(person))
                    return Reject("Проверьте выбор. Нужны доступные гражданские жители.", out error);
                people.Add(person);
            }

            foreach (ColonyPerson person in people)
            {
                foreach (ColonyBuilding office in State.buildings)
                    if (office.designerId == person.id) office.designerId = 0;
                person.pitId = pit.id;
                person.clayYield = clayRandom.Next(80, 101);
                person.miningSeconds = 0f;
            }
            ReassignWorkers();
            State.eventText = $"В глиняный карьер №{pit.id} отправлено жителей · {people.Count}.";
            return Accept(out error);
        }

        // Credit only workers who were at their workplace at the start of this step.
        private bool AdvanceClay(float seconds)
        {
            bool changed = false;
            foreach (ColonyBuilding kiln in State.buildings)
            {
                if (kiln.kind != BuildingKind.BrickFactory || !kiln.IsComplete ||
                    logistics.WorkersAt(kiln, ColonyJob.KilnWorker) != FactoryCrew)
                    continue;
                float remaining = seconds * State.society.WorkRate / 100f;
                while (remaining > 0f && (kiln.clayBatch > 0 || kiln.bins[(int)ColonyCargo.Clay] > 0) &&
                    kiln.bins[(int)ColonyCargo.Bricks] < 100)
                {
                    if (kiln.clayBatch == 0) StartBatch(kiln);
                    changed = true;
                    float duration = kiln.clayBatch * SecondsPerBrick;
                    float step = Math.Min(remaining, duration - kiln.kilnSeconds);
                    kiln.kilnSeconds += step;
                    remaining -= step;
                    if (kiln.kilnSeconds < duration) break;
                    kiln.bins[(int)ColonyCargo.Bricks] += kiln.clayBatch;
                    State.today.bricksIn += kiln.clayBatch;
                    kiln.clayBatch = 0;
                    kiln.kilnSeconds = 0f;
                }
            }

            bool losses = false;
            List<ColonyPerson> residents = State.logistics.people;
            for (int i = residents.Count - 1; i >= 0; i--)
            {
                ColonyPerson person = residents[i];
                if (person.pitId == 0 || person.insideBuildingId != person.pitId) continue;
                changed = true;
                person.miningSeconds += seconds;
                if (person.miningSeconds < MiningDuration || !logistics.RemovePerson(person.id)) continue;
                ColonyBuilding pit = State.buildings.Find(b => b.id == person.pitId);
                if (pit != null)
                {
                    int stored = Math.Min(person.clayYield, Math.Max(0, 100 - pit.bins[(int)ColonyCargo.Clay]));
                    pit.bins[(int)ColonyCargo.Clay] += stored;
                    logistics.LeaveClay(pit, person.clayYield - stored);
                }
                State.today.clayIn += person.clayYield;
                State.population--;
                State.today.residentsOut++;
                State.deaths++;
                losses = true;
                State.eventText = $"{person.firstName} {person.lastName} погиб в карьере. Добыто глины · {person.clayYield}.";
            }
            if (losses)
            {
                ReassignWorkers();
                if (State.population == 0) End(false, "Колония потеряла всех жителей.");
            }
            return changed;
        }

        private void StartBatch(ColonyBuilding kiln)
        {
            kiln.clayBatch = Math.Min(kiln.bins[(int)ColonyCargo.Clay], 100 - kiln.bins[(int)ColonyCargo.Bricks]);
            State.today.clayOut += kiln.clayBatch;
            kiln.bins[(int)ColonyCargo.Clay] -= kiln.clayBatch;
        }
    }
}
