using System;
using UnityEngine;

namespace ColonyPrototype
{
    [DisallowMultipleComponent]
    public sealed class Glassweaver : MonoBehaviour
    {
        internal enum Activity { Resting, Crawling, Weaving, Fleeing }

        [Serializable]
        private struct Leg
        {
            public Transform hip, knee, wrist;
            public float offset;
            [NonSerialized] public Vector3 upper, lower, rest;
        }

        [SerializeField] private Leg[] legs;
        [SerializeField] private Transform[] fans;
        [SerializeField, Min(0.05f)] private float crawlSpeed = 0.47f;
        [SerializeField, Min(0.05f)] private float escapeSpeed = 1.12f;
        [SerializeField, Min(0.5f)] private float wanderRadius = 3.8f;

        private System.Random random;
        private Activity activity;
        private Vector3 home, destination;
        private float timeLeft, phase, age, gait;
        private bool managed;

        internal Activity CurrentActivity => activity;

        private void Awake()
        {
            home = transform.position;
            random = new System.Random();
            timeLeft = 0.6f;
            for (int i = 0; i < legs.Length; i++)
            {
                ref Leg leg = ref legs[i];
                leg.upper = leg.knee.localPosition;
                leg.lower = leg.wrist.localPosition;
                leg.rest = leg.upper + leg.lower;
            }
        }

        internal void Place(int seed)
        {
            managed = true;
            random = new System.Random(seed);
            home = transform.position;
            timeLeft = Range(0.12f, 1.1f);
            phase = Range(0f, 1f);
        }

        private void Update()
        {
            if (!managed)
                Advance(Time.deltaTime, null, null, null);
        }

        internal void Advance(float dt, Func<Vector3, bool> canWalk,
            Func<Vector3, Vector2?> dustCenter, Func<Vector3, float> sampleGround)
        {
            if (dt <= 0f)
                return;

            age += dt;
            timeLeft -= dt;
            Vector3 position = transform.position;
            Vector2? dust = dustCenter?.Invoke(position);
            if (dust.HasValue)
            {
                Vector3 center = new Vector3(dust.Value.x, position.y, dust.Value.y);
                if (activity != Activity.Fleeing || timeLeft <= 0f ||
                    (destination - center).sqrMagnitude <= (position - center).sqrMagnitude)
                    SeekShelter(position, center, canWalk);
                activity = Activity.Fleeing;
            }
            else if (activity == Activity.Fleeing || (timeLeft <= 0f && activity != Activity.Crawling))
            {
                if (activity == Activity.Resting || activity == Activity.Weaving)
                    ChooseWalk(position, canWalk, dustCenter);
                else
                    Rest(Activity.Resting, 0.35f, 0.8f);
            }

            float distance = 0f;
            if (activity == Activity.Crawling || activity == Activity.Fleeing)
            {
                float speed = activity == Activity.Fleeing ? escapeSpeed : crawlSpeed;
                Vector3 goal = new Vector3(destination.x, position.y, destination.z);
                Vector3 offset = goal - position;
                Vector3 next = Vector3.MoveTowards(position, goal, speed * dt);
                if (offset.sqrMagnitude > 0.0004f && (canWalk == null || canWalk(next)) &&
                    (dust.HasValue || dustCenter?.Invoke(next) == null))
                {
                    float turnSpeed = activity == Activity.Fleeing ? 760f : 400f;
                    Vector3 direction = offset.normalized;
                    transform.rotation = Quaternion.RotateTowards(transform.rotation,
                        Quaternion.LookRotation(direction), turnSpeed * dt);
                    distance = Vector3.Distance(position, next);
                    position = next;
                }
                else if (activity == Activity.Crawling)
                {
                    if (random.NextDouble() < 0.55)
                        Rest(Activity.Weaving, 0.8f, 2.3f);
                    else
                        Rest(Activity.Resting, 0.3f, 1.3f);
                }
                else
                {
                    timeLeft = 0f;
                }
            }

            if (sampleGround != null)
            {
                // Both the body and its feet follow local grade, including terrain edits.
                const float probe = 0.19f;
                float y = sampleGround(position);
                float dx = sampleGround(position + Vector3.right * probe) - sampleGround(position - Vector3.right * probe);
                float dz = sampleGround(position + Vector3.forward * probe) - sampleGround(position - Vector3.forward * probe);
                Vector3 normal = new Vector3(-dx, probe * 2f, -dz).normalized;
                Vector3 forward = Vector3.ProjectOnPlane(transform.forward, normal).normalized;
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(forward, normal), 12f * dt);
                position.y = y + 0.005f;
            }

            transform.position = position;
            float relativeDistance = distance / Mathf.Max(0.05f, transform.lossyScale.x);
            phase = Mathf.Repeat(phase + relativeDistance / 0.115f, 1f);
            gait = Mathf.MoveTowards(gait, distance > 0.0001f ? 1f : 0f, dt * 7f);
            Pose();
        }

        private void ChooseWalk(Vector3 from, Func<Vector3, bool> canWalk, Func<Vector3, Vector2?> dustCenter)
        {
            for (int i = 0; i < 10; i++)
            {
                float angle = Range(0f, Mathf.PI * 2f);
                Vector3 candidate = from + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * Range(0.6f, 2.2f);
                Vector2 radius = new Vector2(candidate.x - home.x, candidate.z - home.z);
                if (radius.sqrMagnitude > wanderRadius * wanderRadius)
                    candidate = Vector3.Lerp(from, new Vector3(home.x, from.y, home.z), 0.62f);
                if ((candidate - from).sqrMagnitude < 0.10f || !ClearPath(from, candidate, canWalk) ||
                    dustCenter?.Invoke(candidate) != null)
                    continue;
                destination = candidate;
                activity = Activity.Crawling;
                return;
            }

            Rest(Activity.Resting, 0.35f, 0.75f);
        }

        private void SeekShelter(Vector3 from, Vector3 center, Func<Vector3, bool> canWalk)
        {
            Vector3 away = from - center;
            away = away.sqrMagnitude < 0.0001f ? Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized : away.normalized;
            for (int i = 0; i < 9; i++)
            {
                float angle = i == 0 ? 0f : ((i + 1) / 2) * (i % 2 == 0 ? -21f : 21f);
                Vector3 escape = from + Quaternion.Euler(0f, angle, 0f) * away * 1.35f;
                if (!ClearPath(from, escape, canWalk))
                    continue;
                destination = escape;
                timeLeft = 0.5f;
                return;
            }

            destination = from;
            timeLeft = 0.25f;
        }

        private static bool ClearPath(Vector3 from, Vector3 to, Func<Vector3, bool> canWalk)
        {
            if (canWalk == null)
                return true;
            int samples = Mathf.CeilToInt(Vector3.Distance(from, to) / 0.26f);
            for (int i = 1; i <= samples; i++)
                if (!canWalk(Vector3.Lerp(from, to, i / (float)samples)))
                    return false;
            return true;
        }

        private void Pose()
        {
            float weaving = activity == Activity.Weaving ? 1f : 0f;
            for (int i = 0; i < legs.Length; i++)
            {
                Leg leg = legs[i];
                float t = Mathf.Repeat(phase + leg.offset, 1f);
                float lift = t < 0.60f ? 0f : Mathf.Sin(Mathf.PI * (t - 0.60f) / 0.40f);
                float step = t < 0.60f ? Mathf.Lerp(1f, -1f, t / 0.60f)
                    : -Mathf.Cos(Mathf.PI * (t - 0.60f) / 0.40f);
                float tap = i % 4 == 0 ? Mathf.Max(0f, Mathf.Sin(age * 19f + i)) * weaving : 0f;
                Vector3 target = leg.rest + new Vector3(0f, 0.022f * lift * gait + 0.012f * tap,
                    0.031f * step * gait + 0.011f * tap);
                SolveLeg(leg, target, 8f * lift * gait + 7f * tap);
            }

            for (int i = 0; i < fans.Length; i++)
            {
                float side = Mathf.Sign(fans[i].localPosition.x);
                float sway = Mathf.Sin(age * (3.4f + 6f * weaving) + i * 0.63f);
                float fold = activity == Activity.Fleeing ? 25f : 9f * gait;
                fans[i].localRotation = Quaternion.Euler(2f * sway, 3f * side * sway,
                    -side * (fold + sway * (3f + 6f * weaving)));
            }
        }

        private static void SolveLeg(Leg leg, Vector3 target, float toeAngle)
        {
            float first = leg.upper.magnitude;
            float second = leg.lower.magnitude;
            Vector3 line = target.normalized;
            float length = Mathf.Clamp(target.magnitude, Mathf.Abs(first - second) + 0.0001f, first + second - 0.0001f);
            Vector3 bend = Vector3.ProjectOnPlane(leg.upper, line).normalized;
            float along = (first * first - second * second + length * length) / (2f * length);
            float across = Mathf.Sqrt(Mathf.Max(0f, first * first - along * along));
            Vector3 newKnee = line * along + bend * across;
            Quaternion upper = Quaternion.FromToRotation(leg.upper, newKnee);
            Quaternion lower = Quaternion.FromToRotation(leg.lower, line * length - newKnee);
            leg.hip.localRotation = upper;
            leg.knee.localRotation = Quaternion.Inverse(upper) * lower;
            leg.wrist.localRotation = Quaternion.Inverse(lower) * Quaternion.Euler(-toeAngle, 0f, 0f);
        }

        private void Rest(Activity next, float minimum, float maximum)
        {
            activity = next;
            timeLeft = Range(minimum, maximum);
        }

        private float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
    }
}


