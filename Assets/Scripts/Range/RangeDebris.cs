using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;

namespace ColonyPrototype.Range
{
    internal sealed class RangeDebris : IDisposable
    {
        public const int Limit = 128;

        private struct Flight
        {
            public RubbleBatch batch;
            public int group, count;
            public Rigidbody body;
            public Vector3 position, velocity, spin, extents;
            public Quaternion rotation, restRotation;
            public float age, quiet, contactTime, support;
            public bool landed;
        }

        private readonly Stack<Rigidbody> available = new(Limit);
        private readonly List<Flight> flying = new(512);
        private readonly List<Flight> perched = new();
        private readonly Dictionary<Transform, RubbleBatch> piles = new();
        private readonly Dictionary<Vector3Int, float> heights = new();
        private readonly List<int> members = new(48);
        private byte[] pending = Array.Empty<byte>();
        private readonly float ground;
        private readonly Material material;
        private readonly ParticleSystem dust;

        public int Active => Limit - available.Count;
        public int Moving => flying.Count;
        public int Settled { get; private set; }
        public int Parts { get; private set; }
        public int Bricks { get; private set; }
        public int Plates { get; private set; }
        public int DroppedAgain { get; private set; }

        public RangeDebris(Transform root, Material material, Material dustMaterial)
        {
            ground = root.position.y;
            this.material = material;
            // Colliders only. All visible pieces use the same persistent GPU batch
            // from the instant they detach until the player resets the range.
            for (int i = 0; i < Limit; i++)
            {
                var obj = new GameObject("Fragment physics") { layer = 2 };
                obj.transform.SetParent(root, false);
                obj.AddComponent<BoxCollider>();
                var body = obj.AddComponent<Rigidbody>();
                body.maxDepenetrationVelocity = 2.5f;
                body.sleepThreshold = .045f;
                body.angularDamping = .75f;
                body.linearDamping = .16f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                obj.SetActive(false);
                available.Push(body);
            }
            var particles = new GameObject("Masonry dust");
            particles.transform.SetParent(root, false);
            dust = particles.AddComponent<ParticleSystem>();
            dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = dust.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 450;
            main.gravityModifier = .025f;
            var emission = dust.emission;
            emission.enabled = false;
            var shape = dust.shape;
            shape.enabled = false;
            var color = dust.colorOverLifetime;
            color.enabled = true;
            var ramp = new Gradient();
            ramp.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(.47f, 0), new GradientAlphaKey(.24f, .35f), new GradientAlphaKey(0, 1) });
            color.color = ramp;
            var size = dust.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Linear(0, .28f, 1, 1));
            var renderer = dust.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = dustMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        public void Scatter(RangeHouse source, RangeModel model, List<int> removed, int direct,
            Vector3 point, Vector3 direction, float radius)
        {
            Transform house = source.root;
            CheckSupports(house.position);
            if (!piles.TryGetValue(house, out var batch))
            {
                batch = new RubbleBatch(material, house.position, source.weather);
                piles.Add(house, batch);
            }
            int start = batch.Parts, bricks = batch.Bricks, plates = batch.Plates;
            if (pending.Length < model.parts.Length) pending = new byte[model.parts.Length];
            for (int i = 0; i < removed.Count; i++)
                pending[removed[i]] = (byte)(i < direct ? 1 : 2);

            // Give panels and heavy pieces priority in the PhysX pool. Never
            // recycle an active body to handle a new explosion.
            for (int pass = 0; pass < 3; pass++)
            {
                foreach (int index in removed)
                {
                    if (pending[index] == 0) continue;
                    ref var part = ref model.parts[index];
                    if ((part.material is 1 or 2 or 3 ? 0 : part.axis >= 0 ? 1 : 2) != pass) continue;

                    bool blast = pending[index] == 1;
                    int target = removed.Count < 60 ? 1 :
                        removed.Count < 700 ? Random.Range(1, 8) : Random.Range(4, blast ? 24 : 44);
                    if (blast && (house.TransformPoint(part.box.center) - point).sqrMagnitude < .64f)
                        target = Random.Range(1, 4);
                    Bounds bounds = Gather(model, index, target);
                    int group = batch.AddGroup(bounds.center);
                    foreach (int id in members) batch.AddPart(model, id, group, bounds.center);
                    Vector3 center = house.TransformPoint(bounds.center);
                    Vector3 outward = (center - point).normalized;
                    float speed = blast ? Mathf.Min(8, 2.4f + radius * 1.6f) : .85f;
                    Vector3 velocity = (outward * .6f + direction * .22f + Random.insideUnitSphere * .68f
                        + Vector3.up * .32f) * speed;

                    var f = new Flight
                    {
                        batch = batch, group = group, count = members.Count,
                        position = center, rotation = house.rotation, extents = bounds.extents,
                        velocity = velocity, spin = Random.insideUnitSphere * (blast ? 8 : 3)
                    };
                    if (available.Count > 0 && (pass != 2 || bounds.size.sqrMagnitude > .025f))
                        EnableBody(ref f);
                    batch.SetPose(group, center, house.rotation);
                    flying.Add(f);
                }
            }
            Parts += batch.Parts - start;
            Bricks += batch.Bricks - bricks;
            Plates += batch.Plates - plates;
            Debug.Assert(batch.Parts - start == removed.Count, "Every detached part must enter the rubble batch.");
        }

        // Grow connected fragments only within a single wall and damage class.
        // Holes and independent panels remain separate even during a large blast.
        private Bounds Gather(RangeModel model, int seed, int target)
        {
            int axis = model.parts[seed].axis;
            byte kind = pending[seed];
            Bounds bounds = model.parts[seed].box;
            members.Clear();
            members.Add(seed);
            pending[seed] = 0;
            if (axis < 0) return bounds;
            for (int i = 0; i < members.Count && members.Count < target; i++)
            {
                ref var p = ref model.parts[members[i]];
                for (int k = p.firstLink; k < p.firstLink + p.links && members.Count < target; k++)
                {
                    int j = model.contacts[k];
                    if (pending[j] != kind || model.parts[j].axis != axis) continue;
                    Bounds extended = bounds;
                    extended.Encapsulate(model.parts[j].box);
                    if (extended.size[2-axis] > .16f || extended.size.y > .85f || extended.size[axis] > 1.15f)
                        continue;
                    pending[j] = 0;
                    members.Add(j);
                    bounds = extended;
                }
            }
            return bounds;
        }

        private void EnableBody(ref Flight f)
        {
            var body = f.body = available.Pop();
            Vector3 size = Vector3.Max(f.extents * 1.88f, Vector3.one * .028f);
            body.transform.localScale = size;
            body.transform.SetPositionAndRotation(f.position, f.rotation);
            body.gameObject.SetActive(true);
            body.position = f.position;
            body.rotation = f.rotation;
            body.mass = Mathf.Clamp(size.x * size.y * size.z * 1700, .35f, 180);
            body.linearVelocity = f.velocity;
            body.angularVelocity = f.spin;
        }

        private void Release(ref Flight f)
        {
            if (f.body == null) return;
            f.body.gameObject.SetActive(false);
            available.Push(f.body);
            f.body = null;
        }

        public void Puff(Vector3 point, float radius)
        {
            float scale = Mathf.Clamp(radius, .25f, 3.5f);
            Emit(point, scale, Mathf.CeilToInt(5 + scale * 10), .62f);
        }

        private void Emit(Vector3 point, float scale, int count, float opacity)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 spread = Random.insideUnitSphere;
                spread.y = Mathf.Abs(spread.y) * .55f;
                var p = new ParticleSystem.EmitParams
                {
                    position = point + spread * scale * .52f,
                    velocity = (spread + Vector3.up * .31f) * (.55f + scale * .52f),
                    startSize = scale * Random.Range(1.3f, 2.45f),
                    startLifetime = Random.Range(.55f, 1.12f) + scale * .39f,
                    startColor = new Color(.78f, .7f, .59f, opacity),
                    rotation = Random.value * 360
                };
                dust.Emit(p, 1);
            }
        }

        private static float HalfHeight(in Flight f)
        {
            Vector3 up = Quaternion.Inverse(f.rotation) * Vector3.up;
            return Mathf.Abs(up.x) * f.extents.x + Mathf.Abs(up.y) * f.extents.y + Mathf.Abs(up.z) * f.extents.z;
        }

        // Excess fragments use swept ballistic motion against the house and
        // floor. A sparse height field keeps successive deposits from sinking
        // into one another without adding thousands of static colliders.
        private static Vector3Int Cell(Vector3 p, float support) =>
            new(Mathf.FloorToInt(p.x * 3), Mathf.RoundToInt(support * 4), Mathf.FloorToInt(p.z * 3));

        private float Floor(Vector3 p, float support) =>
            heights.TryGetValue(Cell(p, support), out float h) ? Mathf.Max(support, h) : support;

        private float Surface(Vector3 p)
        {
            Vector3 start = p + Vector3.up * .01f;
            return Physics.Raycast(start, Vector3.down, out var hit, Mathf.Max(.02f, start.y - ground + .02f),
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? Mathf.Max(ground, hit.point.y) : ground;
        }

        // A subsequent hit may remove the roof or floor that held a pile. Reuse
        // the original geometry and pose index rather than duplicating the pile.
        private void CheckSupports(Vector3 house)
        {
            for (int i = perched.Count - 1; i >= 0; i--)
            {
                var f = perched[i];
                if ((f.position-house).sqrMagnitude > 16*16 || Surface(f.position) >= f.support - .06f) continue;
                heights.Remove(Cell(f.position, f.support));
                f.age = f.quiet = f.contactTime = 0;
                f.landed = false;
                f.velocity = Vector3.zero;
                f.spin = Random.insideUnitSphere * 2;
                flying.Add(f);
                DroppedAgain += f.count;
                Settled -= f.count;
                perched[i] = perched[perched.Count - 1];
                perched.RemoveAt(perched.Count - 1);
            }
        }

        private void Land(ref Flight f, float support)
        {
            // Tip the fragment onto its wide face instead of freezing its
            // arbitrary mid-flight orientation on first contact.
            Vector3 e = f.extents;
            Vector3 axis = e.y <= e.x && e.y <= e.z ? Vector3.up : e.x < e.z ? Vector3.right : Vector3.forward;
            Vector3 n = f.rotation * axis;
            if (n.y < 0) n = -n;
            f.restRotation = Quaternion.FromToRotation(n, Vector3.up) * f.rotation;
            f.contactTime = .001f;
            f.support = support;
            f.position.y = Floor(f.position, support) + HalfHeight(f);
        }

        private bool Ballistic(ref Flight f, float dt)
        {
            if (f.contactTime > 0)
            {
                f.contactTime += dt;
                f.rotation = Quaternion.Slerp(f.rotation, f.restRotation, Mathf.Min(1, dt * 13));
                f.position.y = Floor(f.position, f.support) + HalfHeight(f);
                return f.contactTime > .32f;
            }
            f.velocity += Physics.gravity * dt;
            f.rotation = Quaternion.Euler(f.spin * (dt * Mathf.Rad2Deg)) * f.rotation;
            Vector3 delta = f.velocity * dt;
            float length = delta.magnitude;
            float bottom = HalfHeight(f);
            if (length > .0001f && Physics.Raycast(f.position, delta / length, out var hit, length,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                f.position = hit.point + hit.normal * (hit.normal.y > .65f ? bottom : .025f);
                if (hit.normal.y > .65f && f.velocity.y <= 0)
                {
                    Land(ref f, hit.point.y);
                    return false;
                }
                f.velocity = Vector3.Reflect(f.velocity, hit.normal) * .32f;
            }
            else f.position += delta;
            if (f.velocity.y <= 0 && f.position.y <= Floor(f.position, ground) + bottom)
                Land(ref f, ground);
            return false;
        }

        private bool Settle(ref Flight f)
        {
            Release(ref f);
            float half = HalfHeight(f);
            f.support = Surface(f.position);
            float floor = Floor(f.position, f.support);
            if (f.position.y - half > floor + .12f)
            {
                f.contactTime = 0;
                f.velocity = Vector3.zero;
                return false;
            }
            f.position.y = floor + half;
            float volume = 8 * f.extents.x * f.extents.y * f.extents.z;
            heights[Cell(f.position, f.support)] = floor + Mathf.Min(half * 1.4f, volume * 9);
            if (f.support > ground + .03f) perched.Add(f);
            Settled += f.count;
            return true;
        }

        public void Step(float dt)
        {
            for (int i = flying.Count - 1; i >= 0; i--)
            {
                Flight f = flying[i];
                f.age += dt;
                bool done;
                if (f.body != null)
                {
                    f.position = f.body.transform.position;
                    f.rotation = f.body.transform.rotation;
                    f.velocity = f.body.linearVelocity;
                    f.spin = f.body.angularVelocity;
                    bool quiet = f.body.IsSleeping() || (f.velocity.sqrMagnitude < .018f && f.spin.sqrMagnitude < .06f);
                    f.quiet = quiet ? f.quiet + dt : 0;
                    done = f.quiet > .65f;
                    if (!done && (f.position.y < ground - .1f || f.age > 6))
                    {
                        Release(ref f);
                        f.velocity = Vector3.ClampMagnitude(f.velocity, 3);
                    }
                }
                else done = Ballistic(ref f, dt);

                float bottom = f.position.y - HalfHeight(f);
                if (!f.landed && (done || f.contactTime > 0 || bottom < ground + .055f && f.age > .16f))
                {
                    f.landed = true;
                    if (f.count > 1 || f.extents.sqrMagnitude > .06f)
                        Emit(f.position, Mathf.Clamp(f.extents.magnitude * 1.9f, .34f, 1.35f), 2, .28f);
                }

                if (done) done = Settle(ref f);
                f.batch.SetPose(f.group, f.position, f.rotation);
                if (done)
                {
                    int last = flying.Count - 1;
                    flying[i] = flying[last];
                    flying.RemoveAt(last);
                }
                else flying[i] = f;
            }
            foreach (var pile in piles.Values) pile.Draw();
        }

        public void Clear()
        {
            foreach (var flight in flying)
            {
                var f = flight;
                Release(ref f);
            }
            flying.Clear();
            perched.Clear();
            heights.Clear();
            foreach (var pile in piles.Values) pile.Dispose();
            piles.Clear();
            Parts = Bricks = Plates = Settled = DroppedAgain = 0;
            dust.Clear();
        }

        public void Dispose() => Clear();
    }
}
