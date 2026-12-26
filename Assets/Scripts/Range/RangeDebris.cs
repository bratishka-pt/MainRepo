using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
    internal sealed class RangeDebris : IDisposable
    {
        public const int Limit = 128;
        private sealed class Chunk
        {
            public Rigidbody body;
            public float age, quiet;
        }

        private readonly Chunk[] pool = new Chunk[Limit];
        private readonly CombineInstance[] rubble = new CombineInstance[512];
        private CombineInstance[] visible = Array.Empty<CombineInstance>();
        private float nextMerge;
        private bool changed;
        private readonly Mesh settled = new() { name = "Settled rubble" };
        private readonly Mesh cube;
        private readonly Transform root;
        private readonly Material stone;
        private readonly ParticleSystem dust;
        private int cursor, count;
        public int Active { get; private set; }

        public RangeDebris(Transform root, Material stone, Material dustMaterial)
        {
            this.root = root;
            this.stone = stone;
            for (int i = 0; i < pool.Length; i++)
            {
                var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                obj.name = "Debris";
                obj.layer = 2; // Ignore Raycast. Projectiles can pass through loose rubble.
                obj.transform.SetParent(root, false);
                obj.GetComponent<MeshRenderer>().sharedMaterial = stone;
                var body = obj.AddComponent<Rigidbody>();
                body.maxDepenetrationVelocity = 3;
                body.sleepThreshold = .025f;
                body.angularDamping = .28f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                obj.SetActive(false);
                pool[i] = new Chunk { body = body };
            }
            cube = pool[0].body.GetComponent<MeshFilter>().sharedMesh;
            var pile = new GameObject("Rubble");
            pile.transform.SetParent(root, false);
            pile.AddComponent<MeshFilter>().sharedMesh = settled;
            pile.AddComponent<MeshRenderer>().sharedMaterial = stone;
            var particles = new GameObject("Masonry dust");
            particles.transform.SetParent(root, false);
            dust = particles.AddComponent<ParticleSystem>();
            dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = dust.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 180;
            main.gravityModifier = .08f;
            var emission = dust.emission;
            emission.enabled = false;
            var shape = dust.shape;
            shape.enabled = false;
            var color = dust.colorOverLifetime;
            color.enabled = true;
            var ramp = new Gradient();
            ramp.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(.72f, 0), new GradientAlphaKey(.32f, .35f), new GradientAlphaKey(0, 1) });
            color.color = ramp;
            var size = dust.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Linear(0, .28f, 1, 1));
            var renderer = dust.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = dustMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        public void Scatter(Transform house, RangeModel model, List<int> removed, int direct,
            Vector3 point, Vector3 direction, float radius)
        {
            // Sample across the whole fracture, not just the first wall in the file.
            int budget = Mathf.Min(removed.Count, Mathf.Min(Mathf.CeilToInt(10 + radius * 19), Limit));
            int thrown = direct == removed.Count ? budget : Mathf.Min(direct, Mathf.Max(1, budget * 2 / 3));
            for (int j = 0; j < budget; j++)
            {
                bool blast = j < thrown;
                int index = blast ? j * direct / thrown :
                    direct + (j - thrown) * (removed.Count - direct) / (budget - thrown);
                var part = model.parts[removed[index]];
                Vector3 center = house.TransformPoint(part.box.center);
                Vector3 size = part.box.size * .90f;
                if (part.axis >= 0 && removed.Count > 200 && j % 3 == 0)
                {
                    size[part.axis] *= 2;
                    size.y *= 3;
                }
                for (int k = 0; k < 3; k++) size[k] = Mathf.Clamp(size[k], .035f, 1.15f);
                Chunk chunk = pool[cursor++ % Limit];
                var body = chunk.body;
                if (!body.gameObject.activeSelf) Active++;
                body.transform.localScale = size;
                body.transform.SetPositionAndRotation(center, house.rotation);
                body.gameObject.SetActive(true);
                body.position = center;
                body.rotation = house.rotation;
                body.mass = Mathf.Clamp(size.x * size.y * size.z * 1700f, .35f, 85f);
                float force = blast ? Mathf.Min(12, 2 + radius * 2) : .65f;
                body.linearVelocity = (direction * .38f + (center - point).normalized * .55f
                    + Random.insideUnitSphere * .65f + Vector3.up * .32f) * force;
                body.angularVelocity = Random.insideUnitSphere * (blast ? 11 : 3);
                chunk.age = chunk.quiet = 0;
            }
        }

        public void Puff(Vector3 point, float radius)
        {
            float scale = Mathf.Clamp(radius, .35f, 3.8f);
            for (int i = 0; i < 6 + scale * 9; i++)
            {
                var p = new ParticleSystem.EmitParams
                {
                    position = point + Random.insideUnitSphere * scale * .55f,
                    velocity = (Random.insideUnitSphere + Vector3.up * .55f) * (1 + scale * .65f),
                    startSize = scale * Random.Range(1.1f, 2.8f),
                    startLifetime = Random.Range(.35f, .85f) + scale * .32f,
                    startColor = new Color(.78f, .71f, .61f)
                };
                dust.Emit(p, 1);
            }
        }

        public void Step(float dt)
        {
            if (Active == 0 && !changed) return;
            foreach (var chunk in pool)
            {
                var body = chunk.body;
                if (!body.gameObject.activeSelf) continue;
                chunk.age += dt;
                chunk.quiet = body.IsSleeping() || (body.linearVelocity.sqrMagnitude < .01f &&
                    body.angularVelocity.sqrMagnitude < .03f) ? chunk.quiet + dt : 0;
                float height = body.position.y - root.position.y;
                if (chunk.quiet < 1.2f && chunk.age < 9 && height > -3) continue;
                if (height > -.1f && chunk.quiet > 0 && height < .65f)
                {
                    rubble[count++ % rubble.Length] = new CombineInstance
                    {
                        mesh = cube, transform = root.worldToLocalMatrix * body.transform.localToWorldMatrix
                    };
                    changed = true;
                }
                body.gameObject.SetActive(false);
                Active--;
            }
            if (changed && (Active == 0 || Time.time >= nextMerge))
            {
                changed = false;
                nextMerge = Time.time + .12f;
                int length = Mathf.Min(count, rubble.Length);
                if (visible.Length != length) visible = new CombineInstance[length];
                Array.Copy(rubble, visible, length);
                settled.Clear();
                settled.CombineMeshes(visible, true, true);
            }
        }

        public void Clear()
        {
            foreach (var c in pool) c.body.gameObject.SetActive(false);
            settled.Clear();
            Array.Clear(rubble, 0, rubble.Length);
            cursor = count = Active = 0;
            changed = false;
            nextMerge = 0;
            dust.Clear();
        }

        public void Dispose() => Object.Destroy(settled);
    }
}
