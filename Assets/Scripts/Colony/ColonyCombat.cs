using System;
using System.Collections.Generic;
using System.Numerics;

namespace ColonyPrototype
{
    [Serializable]
    public sealed class ColonyFighter
    {
        public int id;
        public bool attacker;
        public int health;
        public float x;
        public float z;
        public float facingX;
        public float facingZ;
        public int shot;
        public float shotX;
        public float shotZ;
        public float reload;
        public float lane;

        internal float Reload { get => reload; set => reload = value; }
        internal float Lane { get => lane; set => lane = value; }
        internal Vector2 Position
        {
            get => new Vector2(x, z);
            set { x = value.X; z = value.Y; }
        }
    }

    [Serializable]
    public sealed class ColonyBattleState
    {
        public bool active;
        public int defendersAlive;
        public int attackersAlive;
        public int defenderLosses;
        public int attackerLosses;
        public List<ColonyFighter> fighters = new List<ColonyFighter>();
    }

    [Serializable]
    public sealed class ColonyCombatSnapshot
    {
        public float objectiveX;
        public float objectiveZ;
        public float approachX;
        public float approachZ;
        public int initialDefenders;
        public int initialAttackers;
        public int nextRaiderId;
        public float time;
        public float captureTime;
    }

    internal enum BattleResult { Fighting, Repelled, Breach }

    internal sealed class ColonyCombat
    {
        private const float BattleDuration = 22f;
        private const float CaptureDuration = 2f;
        private const float GuardRange = 6f;
        private const float RaiderRange = 5f;
        private const float Spacing = 1.15f;
        private static readonly Vector2[] Directions =
        {
            new Vector2(1f, 0f), new Vector2(0.7071f, 0.7071f), new Vector2(0f, 1f),
            new Vector2(-0.7071f, 0.7071f), new Vector2(-1f, 0f), new Vector2(-0.7071f, -0.7071f),
            new Vector2(0f, -1f), new Vector2(0.7071f, -0.7071f)
        };

        private readonly ColonyState state;
        private readonly ColonyLogistics logistics;
        private readonly List<int> casualties = new List<int>();
        private Vector2 objective;
        private Vector2 approach;
        private int initialDefenders;
        private int initialAttackers;
        private int nextRaiderId;
        private int[] damage = Array.Empty<int>();
        private float time;
        private float captureTime;

        internal ColonyCombat(ColonyState state, ColonyLogistics logistics)
        {
            this.state = state;
            this.logistics = logistics;
        }

        internal ColonyCombatSnapshot CaptureSnapshot() => new ColonyCombatSnapshot
        {
            objectiveX = objective.X,
            objectiveZ = objective.Y,
            approachX = approach.X,
            approachZ = approach.Y,
            initialDefenders = initialDefenders,
            initialAttackers = initialAttackers,
            nextRaiderId = nextRaiderId,
            time = time,
            captureTime = captureTime
        };

        internal void RestoreSnapshot(ColonyCombatSnapshot snap)
        {
            casualties.Clear();
            if (snap == null)
                return;
            objective = new Vector2(snap.objectiveX, snap.objectiveZ);
            approach = new Vector2(snap.approachX, snap.approachZ);
            initialDefenders = snap.initialDefenders;
            initialAttackers = snap.initialAttackers;
            nextRaiderId = snap.nextRaiderId;
            time = snap.time;
            captureTime = snap.captureTime;
            damage = new int[Math.Max(1, state.battle.fighters.Count)];
        }

        internal void Begin(IReadOnlyList<ColonyPerson> defenders)
        {
            ColonyBattleState battle = state.battle;
            battle.active = true;
            battle.fighters.Clear();
            casualties.Clear();
            time = 0f;
            captureTime = 0f;
            approach = SectorDirection(state.incomingSector);
            Vector2 across = Across(approach);
            objective = FindObjective();
            initialDefenders = defenders.Count;
            initialAttackers = Math.Max(1, (state.raidStrength + 1) / 2);
            damage = new int[initialDefenders + initialAttackers];

            int protection = state.fortifications[state.incomingSector]
                + (state.HasResearch(ResearchKind.FortifiedPositions) ? 1 : 0);
            for (int i = 0; i < defenders.Count; i++)
            {
                ColonyPerson defender = defenders[i];
                AddFighter(defender.id, false, new Vector2(defender.x, defender.z), 3 + protection,
                    Lane(i, initialDefenders), approach);
            }

            for (int i = 0; i < initialAttackers; i++)
            {
                float lane = Lane(i, initialAttackers);
                Vector2 spawn = objective + approach * (9f + i % 2) + across * lane;
                AddFighter(--nextRaiderId, true, FindOpenPosition(spawn), 2, lane, -approach);
            }
            UpdateCounts();
        }

        internal BattleResult Advance(float seconds)
        {
            time += seconds;
            casualties.Clear();
            List<ColonyFighter> fighters = state.battle.fighters;
            foreach (ColonyFighter fighter in fighters)
            {
                if (fighter.health <= 0)
                    continue;

                int target = FindTarget(fighter, false);
                ColonyFighter opponent = target >= 0 ? fighters[target] : null;
                Move(fighter, opponent, seconds);
            }

            Array.Clear(damage, 0, damage.Length);
            foreach (ColonyFighter fighter in fighters)
            {
                if (fighter.health <= 0)
                    continue;
                fighter.Reload = Math.Max(0f, fighter.Reload - seconds);
                if (fighter.Reload > 0f)
                    continue;

                int target = FindTarget(fighter, true);
                if (target < 0)
                    continue;

                damage[target]++;
                fighter.shot++;
                fighter.shotX = fighters[target].x;
                fighter.shotZ = fighters[target].z;
                fighter.facingX = fighter.shotX - fighter.x;
                fighter.facingZ = fighter.shotZ - fighter.z;
                fighter.Reload = fighter.attacker ? 1.15f : 0.9f;
            }

            for (int i = 0; i < fighters.Count; i++)
            {
                if (damage[i] == 0)
                    continue;
                ColonyFighter fighter = fighters[i];
                fighter.health = Math.Max(0, fighter.health - damage[i]);
                if (fighter.health == 0 && !fighter.attacker)
                    casualties.Add(fighter.id);
            }

            UpdateCounts();
            if (state.battle.attackersAlive == 0)
                return BattleResult.Repelled;

            bool raiderOnObjective = fighters.Exists(fighter => NearObjective(fighter, true, 1.65f));
            bool guardOnObjective = fighters.Exists(fighter => NearObjective(fighter, false, 4f));
            captureTime = raiderOnObjective && !guardOnObjective ? captureTime + seconds : 0f;
            if (captureTime >= CaptureDuration)
                return BattleResult.Breach;
            if (time >= BattleDuration)
                return state.battle.defendersAlive > 0 ? BattleResult.Repelled : BattleResult.Breach;
            return BattleResult.Fighting;
        }

        internal IReadOnlyList<int> Casualties => casualties;

        internal void WithdrawDefender(ColonyPerson person)
        {
            ColonyFighter fighter = state.battle.fighters.Find(f => !f.attacker && f.id == person.id);
            if (fighter == null || fighter.health <= 0) return;
            person.x = fighter.x;
            person.z = fighter.z;
            state.battle.fighters.Remove(fighter);
            initialDefenders--;
            UpdateCounts();
        }

        internal void RemoveDefender(int id)
        {
            ColonyFighter fighter = state.battle.fighters.Find(unit => !unit.attacker && unit.id == id);
            if (fighter != null)
            {
                fighter.health = 0;
                UpdateCounts();
            }
        }

        private void AddFighter(int id, bool attacker, Vector2 position, int health, float lane, Vector2 facing)
        {
            state.battle.fighters.Add(new ColonyFighter
            {
                id = id,
                attacker = attacker,
                health = health,
                Position = position,
                facingX = facing.X,
                facingZ = facing.Y,
                Lane = lane,
                Reload = Math.Abs(id % 5) * 0.09f
            });
        }

        private void Move(ColonyFighter fighter, ColonyFighter enemy, float seconds)
        {
            Vector2 position = fighter.Position;
            Vector2 destination = FormationPoint(fighter);
            float slopeMult = logistics.GetSpeedMultiplier(position.X, position.Y);
            float step = seconds * (fighter.attacker ? 2.45f : 3.2f) * slopeMult;
            Vector2 best = position;
            float bestScore = PositionScore(fighter, position, destination, enemy);
            int first = Math.Abs(fighter.id % Directions.Length);
            for (int i = 0; i < Directions.Length; i++)
            {
                Vector2 candidate = Clamp(position + Directions[(first + i) % Directions.Length] * step);
                if (!CanStand(candidate) || !CanStand(Vector2.Lerp(position, candidate, 0.5f)))
                    continue;
                float score = PositionScore(fighter, candidate, destination, enemy);
                if (score < bestScore - 0.015f)
                {
                    best = candidate;
                    bestScore = score;
                }
            }

            fighter.Position = best;
            Vector2 facing = enemy != null ? enemy.Position - best : best - position;
            if (facing.LengthSquared() > 0.001f)
            {
                fighter.facingX = facing.X;
                fighter.facingZ = facing.Y;
            }
        }

        private Vector2 FormationPoint(ColonyFighter fighter)
        {
            Vector2 lane = Across(approach) * fighter.Lane;
            if (fighter.attacker)
                return Clamp(objective + lane * 0.38f);
            if (state.protectedSector == state.incomingSector)
                return Clamp(objective - approach * 2f + lane);
            if (state.protectedSector == 3)
                return Clamp(objective - approach * 4f + lane);
            return Clamp(objective - approach * 3f + SectorDirection(state.protectedSector) * 4f + lane);
        }

        private float PositionScore(ColonyFighter fighter, Vector2 point, Vector2 destination, ColonyFighter enemy)
        {
            float score = Vector2.Distance(point, destination) * (fighter.attacker ? 0.85f : 0.48f);
            if (enemy != null)
            {
                float range = fighter.attacker ? RaiderRange : GuardRange;
                float distance = Vector2.Distance(point, enemy.Position);
                bool clearShot = distance <= range && HasLine(point, enemy.Position);
                score += Math.Abs(distance - range * 0.78f) * 0.8f;
                if (clearShot)
                {
                    score -= 2f;
                    if (NearCover(point))
                        score -= 0.32f;
                }
            }

            foreach (ColonyFighter other in state.battle.fighters)
            {
                if (other == fighter || other.health <= 0)
                    continue;
                float overlap = Spacing - Vector2.Distance(point, other.Position);
                if (overlap > 0f)
                    score += overlap * 2.1f;
            }
            return score;
        }

        private int FindTarget(ColonyFighter fighter, bool forShot)
        {
            int target = -1;
            float range = fighter.attacker ? RaiderRange : GuardRange;
            float best = forShot ? range * range : float.MaxValue;
            List<ColonyFighter> fighters = state.battle.fighters;
            for (int i = 0; i < fighters.Count; i++)
            {
                ColonyFighter other = fighters[i];
                if (other.attacker == fighter.attacker || other.health <= 0)
                    continue;

                float distance = Vector2.DistanceSquared(fighter.Position, other.Position);
                if (distance >= best || (forShot && !HasLine(fighter.Position, other.Position)))
                    continue;

                target = i;
                best = distance;
            }
            return target;
        }

        private bool HasLine(Vector2 from, Vector2 to)
        {
            int samples = (int)Math.Ceiling(Vector2.Distance(from, to) * 3f);
            for (int i = 1; i < samples; i++)
            {
                if (!CanStand(Vector2.Lerp(from, to, i / (float)samples)))
                    return false;
            }
            return true;
        }

        private bool NearCover(Vector2 point) =>
            !CanStand(point + Vector2.UnitX * 0.8f) || !CanStand(point - Vector2.UnitX * 0.8f)
            || !CanStand(point + Vector2.UnitY * 0.8f) || !CanStand(point - Vector2.UnitY * 0.8f);

        private Vector2 FindObjective()
        {
            List<ColonyTrail> tiles = state.raidArea.tiles;
            if (tiles.Count == 0)
            {
                var landing = new Vector2(ColonyLogistics.LandingX, ColonyLogistics.LandingZ);
                return FindOpenPosition(landing + approach * 5f);
            }

            Vector2 sum = Vector2.Zero;
            foreach (ColonyTrail tile in tiles)
                sum += new Vector2(tile.x, tile.z);
            return FindOpenPosition(sum / tiles.Count);
        }

        private Vector2 FindOpenPosition(Vector2 point)
        {
            point = Clamp(point);
            if (CanStand(point))
                return point;
            for (int radius = 1; radius <= 5; radius++)
            {
                foreach (Vector2 direction in Directions)
                {
                    Vector2 candidate = Clamp(point + direction * radius);
                    if (CanStand(candidate))
                        return candidate;
                }
            }
            return new Vector2(ColonyLogistics.LandingX, ColonyLogistics.LandingZ);
        }

        private void UpdateCounts()
        {
            ColonyBattleState battle = state.battle;
            battle.defendersAlive = 0;
            battle.attackersAlive = 0;
            foreach (ColonyFighter fighter in battle.fighters)
            {
                if (fighter.health <= 0)
                    continue;
                if (fighter.attacker)
                    battle.attackersAlive++;
                else
                    battle.defendersAlive++;
            }
            battle.defenderLosses = initialDefenders - battle.defendersAlive;
            battle.attackerLosses = initialAttackers - battle.attackersAlive;
        }

        private bool NearObjective(ColonyFighter fighter, bool attacker, float radius) =>
            fighter.health > 0 && fighter.attacker == attacker && Vector2.DistanceSquared(fighter.Position, objective) <= radius * radius;

        private bool CanStand(Vector2 point) => logistics.IsCombatCellOpen((int)Math.Round(point.X), (int)Math.Round(point.Y));
        private static Vector2 Across(Vector2 direction) => new Vector2(-direction.Y, direction.X);
        private static float Lane(int index, int count) => (index - (count - 1) * 0.5f) * 1.55f;
        private Vector2 Clamp(Vector2 point) => logistics.IsInsidePlayable((int)Math.Round(point.X), (int)Math.Round(point.Y))
            ? point
            : Vector2.Clamp(point, Vector2.Zero, new Vector2(ColonySimulation.MapSize - 1));
        private static Vector2 SectorDirection(int sector) => sector == 0 ? Vector2.UnitY : sector == 1 ? Vector2.UnitX : -Vector2.UnitX;
    }
}
