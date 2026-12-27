using System;

namespace ColonyPrototype
{
    public sealed partial class ColonySimulation
    {
        private bool AdvanceOperations(float seconds)
        {
            bool caravan = combat.AdvanceCaravan(seconds);
            if (!State.battle.active && State.battle.fighters.Count == 0) return caravan;
            BattleResult result = combat.Advance(seconds);
            bool lost = false;
            foreach (int id in combat.Casualties)
            {
                if (!logistics.RemovePerson(id)) continue;
                State.population--;
                State.deaths++;
                State.today.residentsOut++;
                lost = true;
            }
            if (lost) ReassignWorkers();
            if (State.population == 0) End(false, "Последние колонисты погибли, плацдарм потерян.");
            else if (result != BattleResult.Fighting)
            {
                combat.Finish(result);
                if (result != BattleResult.Repelled && (State.border.incident == Incident.Blockade ||
                    State.border.incident == Incident.Raid))
                {
                    State.raidArea.opensAtTick = State.tick + (result == BattleResult.Partial ? 1 : RaidClosureTicks);
                    logistics.RefreshRaidObstacles();
                }
                else OpenRaidArea();
                State.eventText = State.border.report;
                ReassignWorkers();
            }
            return true;
        }

        private void BeginRaid()
        {
            if (!combat.Begin())
            {
                State.nextRaidTick = Math.Max(State.nextRaidTick, State.tick + 4);
                State.eventText = State.border.report ?? "Временно нет доступных путей из местных поселений.";
                return;
            }
            State.eventText = State.border.Title + ". " + State.border.Goal;
        }

        private void UpdateRaidWarning()
        {
            if (State.ended || State.battle.active || State.raidArea.IsClosed || State.nextRaidTick <= 0 ||
                State.nextRaidTick - State.tick > RaidWarningTicks) return;
            combat.Plan();
        }

        internal static bool Volunteer(ColonyPerson p) => !p.detached && p.service == ServiceStatus.Civilian &&
            p.cargo == 0 && p.pitId == 0 && p.job != ColonyJob.Designer && p.job != ColonyJob.Doctor;

        internal static int SupportWindow(bool urgent) => TicksPerDay * (urgent ? 1 : 3);

        internal static string SupportName(int kind) =>
            kind == 1 ? "Резервисты" : kind == 2 ? "Норма пайков" : "Медкомплекты";

        internal static int SupportAvailable(ColonyState state, int kind)
        {
            if (kind == 2) return Math.Max(0, MaxRations - state.garrisonRationLimit);
            if (kind == 3)
            {
                bool staffed = state.buildings.Exists(b => b.kind == BuildingKind.Hospital && b.IsComplete &&
                    state.logistics.people.Exists(p => p.job == ColonyJob.Doctor && !p.Striking && !p.detached && p.insideBuildingId == b.id));
                return staffed ? Math.Min(state.materials, CargoStock.Room(state, ColonyCargo.Medicine)) : 0;
            }
            int available = 0;
            foreach (ColonyPerson p in state.logistics.people)
                if (Volunteer(p) && p.id != state.border.civilian) available++;
            return available;
        }

        private void FinishSupport(string result)
        {
            BorderState front = State.border;
            front.message = $"{SupportName(front.request)} · {result}";
            front.answerUntil = State.tick + TicksPerDay;
            front.request = front.requested = front.requestDeadline = 0;
            front.urgent = false;
            State.eventText = front.message;
        }

        private void ExpireSupport()
        {
            BorderState front = State.border;
            if (front.request != 0 && State.tick >= front.requestDeadline)
                FinishSupport("срок истёк, помощь не выделена.");
        }

        private bool Support(ColonyCommand cmd, out string error)
        {
            BorderState front = State.border;
            if (cmd.kind == CommandKind.RequestSupport)
            {
                if (cmd.value < 1 || cmd.value > 3 || cmd.targetId < 1 || cmd.targetId > 10)
                    return Reject("Выберите вид и количество помощи.", out error);
                if (front.request != 0) return Reject("Предыдущий запрос ещё открыт.", out error);
                if (cmd.value == 2 && cmd.targetId > SupportAvailable(State, 2))
                    return Reject("Норма гарнизона превысит допустимый предел.", out error);
                front.urgent = cmd.urgent;
                front.requestDeadline = State.tick + SupportWindow(cmd.urgent);
                front.answerUntil = 0;
                front.request = cmd.value;
                front.requested = cmd.targetId;
                front.requestId++;
                front.message = "Запрос передан администрации.";
                State.eventText = front.message;
                return Accept(out error);
            }
            if (cmd.kind == CommandKind.CancelSupport)
            {
                if (front.request == 0 || cmd.targetId != front.requestId)
                    return Reject("Запрос уже закрыт или заменён.", out error);
                FinishSupport("запрос отозван гарнизоном.");
                return Accept(out error);
            }
            bool direct = cmd.kind == CommandKind.PackMedicine;
            if (!direct && (front.request == 0 || cmd.targetId != front.requestId || cmd.value < 0 ||
                cmd.value > front.requested))
                return Reject("Запрос изменился. Обновите решение.", out error);
            int amount = direct ? 1 : cmd.value;
            int request = direct ? 3 : front.request;
            if (amount == 0) front.message = "Запрос отклонён.";
            else if (request == 1)
            {
                var people = State.logistics.people.FindAll(p => Volunteer(p) && p.id != front.civilian);
                if (people.Count < amount) return Reject("Недостаточно доступных жителей.", out error);
                people.Sort((a, b) => (a.job == ColonyJob.Idle ? 0 : 1).CompareTo(b.job == ColonyJob.Idle ? 0 : 1));
                for (int i = 0; i < amount; i++)
                {
                    people[i].civilianJob = people[i].job;
                    people[i].service = ServiceStatus.Reserve;
                }
                front.message = $"Зачислено в резерв · {amount}. Мобилизация доступна в части.";
            }
            else if (request == 2)
            {
                if (State.garrisonRationLimit + amount > MaxRations) return Reject("Достигнут предел нормы.", out error);
                State.garrisonRationLimit += amount;
                front.message = $"Норма снабжения увеличена на {amount}. Нужна доставка со склада.";
            }
            else
            {
                if (!State.buildings.Exists(b => b.kind == BuildingKind.Hospital && b.IsComplete &&
                    logistics.WorkersAt(b, ColonyJob.Doctor) > 0))
                    return Reject("Нужен госпиталь с врачом на месте.", out error);
                if (State.materials < amount) return Reject("Не хватает стройматериалов для медкомплектов.", out error);
                if (amount > CargoStock.Room(State, ColonyCargo.Medicine)) return Reject("Не хватает места для комплектов на корабле.", out error);
                State.materials -= amount;
                State.today.materialsOut += amount;
                State.medicine += amount;
                if (!direct) front.message = $"Подготовлено медкомплектов · {amount}.";
            }
            if (!direct)
            {
                string result = amount == 0 ? front.message : $"выделено {amount} из {front.requested}. " + front.message;
                FinishSupport(result);
            }
            State.eventText = direct ? $"Медкомплектов · {State.medicine}" : front.message;
            return Accept(out error);
        }
    }
}
