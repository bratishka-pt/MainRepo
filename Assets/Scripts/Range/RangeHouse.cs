using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ColonyPrototype.Range
{
    internal sealed class RangeHouse : IDisposable
    {
        private sealed class Surface
        {
            public readonly MeshFilter view;
            public readonly MeshCollider collider;
            public Mesh near, far;
            public bool owned;

            public Surface(GameObject obj, Material material, Mesh near, Mesh far, MaterialPropertyBlock properties)
            {
                view = obj.AddComponent<MeshFilter>();
                var renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.SetPropertyBlock(properties);
                collider = obj.AddComponent<MeshCollider>();
                this.near = near;
                this.far = far;
                collider.sharedMesh = far;
                view.sharedMesh = near;
            }

            public void Release()
            {
                if (!owned) return;
                Object.Destroy(near);
                Object.Destroy(far);
            }
        }

        public readonly Bounds footprint;
        public readonly Transform root;
        public readonly Vector4 weather;
        private readonly MaterialPropertyBlock properties = new();
        public int Lost { get; private set; }
        private readonly RangeModel model;
        private readonly Material material;
        private readonly Surface intact;
        private Surface[] surfaces;
        private bool[] gone, dirty;
        private byte[] wear;
        private bool distant;

        public RangeHouse(Transform parent, RangeModel model, Material material, Vector3 position, Quaternion rotation)
        {
            this.model = model;
            this.material = material;
            root = new GameObject("HM10").transform;
            root.SetParent(parent, false);
            root.SetPositionAndRotation(position, rotation);
            footprint = Footprint(model, position, rotation);
            // Same variation for all LODs, replacement sections and fallen pieces.
            int seed = Mathf.RoundToInt(position.x * 2) * 73856093 ^ Mathf.RoundToInt(position.z * 2) * 19349663;
            var random = new System.Random(seed ^ 0x5EED);
            weather = seed == 0 ? new Vector4(1, 0, 0, 1) :
                new Vector4(.84f + .3f * (float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble(), random.Next(2) == 0 ? 1 : -1);
            properties.SetVector("_Weather", weather);
            intact = new Surface(root.gameObject, material, model.near, model.far, properties);
        }

        public static Bounds Footprint(RangeModel model, Vector3 pos, Quaternion rot)
        {
            Vector3 size = rot * model.bounds.size;
            return new Bounds(pos + rot * model.bounds.center,
                new Vector3(Mathf.Abs(size.x), size.y, Mathf.Abs(size.z)) + new Vector3(.3f, 0, .3f));
        }

        public void UpdateLOD(Vector3 camera)
        {
            bool far = footprint.SqrDistance(camera) > (distant ? 32 * 32 : 36 * 36);
            if (far == distant) return;
            distant = far;
            if (surfaces == null)
                intact.view.sharedMesh = distant ? model.far : model.near;
            else
                foreach (var s in surfaces) s.view.sharedMesh = distant ? s.far : s.near;
        }

        private void Split()
        {
            intact.view.GetComponent<MeshRenderer>().enabled = false;
            intact.collider.enabled = false;
            surfaces = new Surface[model.sections.Length];
            for (int i = 0; i < surfaces.Length; i++)
            {
                var obj = new GameObject("Section");
                obj.transform.SetParent(root, false);
                var section = model.sections[i];
                surfaces[i] = new Surface(obj, material, section.near, section.far, properties);
                if (distant) surfaces[i].view.sharedMesh = section.far;
            }
        }

        private void Refresh()
        {
            if (surfaces == null) Split();
            for (int i = 0; i < dirty.Length; i++)
            {
                if (!dirty[i]) continue;
                dirty[i] = false;
                var s = surfaces[i];
                s.collider.sharedMesh = null;
                s.near = model.builder.Build(model, model.sections[i], gone, false, s.owned ? s.near : null);
                s.far = model.builder.Build(model, model.sections[i], gone, true, s.owned ? s.far : null);
                s.owned = true;
                s.view.sharedMesh = distant ? s.far : s.near;
                if (s.far.vertexCount != 0) s.collider.sharedMesh = s.far;
            }
        }

        // At the nominal radius pressure equals the strength of a facade brick.
        // A sufficiently strong near miss weakens a part for subsequent shots.
        private bool Fracture(int index, float pressure)
        {
            float ratio = pressure / model.parts[index].Resistance;
            if (ratio < .5f) return false;
            float prior = wear == null ? 0 : wear[index] / 255f;
            if (ratio + prior >= 1f) return true;
            wear ??= new byte[model.parts.Length];
            wear[index] = (byte)Mathf.RoundToInt((prior + ratio * .35f) * 255);
            return false;
        }

        public int Hit(Vector3 impact, Vector3 direction, float radius, float power, RangeDebris pool, RangeSupport support)
        {
            float falloff = (power - 1f) / (radius * radius);
            float maxDistanceSq = power / falloff;
            if (footprint.SqrDistance(impact) > maxDistanceSq) return 0;
            Vector3 point = root.InverseTransformPoint(impact);
            gone ??= new bool[model.parts.Length];
            dirty ??= new bool[model.sections.Length];
            var removed = support.removed;
            removed.Clear();
            for (int s = 0; s < model.sections.Length; s++)
            {
                ref var section = ref model.sections[s];
                if (section.bounds.SqrDistance(point) > maxDistanceSq) continue;
                for (int j = section.first; j < section.end; j++)
                {
                    if (gone[j]) continue;
                    ref var p = ref model.parts[j];
                    float pressure = power - falloff * p.box.SqrDistance(point);
                    if (pressure <= 0 || !Fracture(j, pressure)) continue;
                    removed.Add(j);
                    gone[j] = dirty[s] = true;
                }
            }
            if (removed.Count == 0) return 0;
            int direct = removed.Count;
            support.Collapse(model, gone, dirty);
            Lost += removed.Count;
            Refresh();
            pool.Scatter(this, model, removed, direct, impact, direction, radius);
            return removed.Count;
        }

        public void Dispose()
        {
            root.gameObject.SetActive(false);
            if (surfaces != null)
                foreach (var s in surfaces) s.Release();
            Object.Destroy(root.gameObject);
        }
    }

    // Propagate support up from ground contacts, allowing short horizontal
    // spans over windows. Windows, pipes and doors never carry masonry.
    internal sealed class RangeSupport
    {
        private byte[] strength = Array.Empty<byte>();
        private readonly Queue<int> queue = new(4096);
        public readonly List<int> removed = new(8192);

        public void Collapse(RangeModel model, bool[] gone, bool[] dirty)
        {
            var parts = model.parts;
            if (strength.Length < parts.Length) strength = new byte[parts.Length];
            Array.Clear(strength, 0, parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                if (gone[i] || parts[i].box.min.y > .012f) continue;
                strength[i] = 5;
                queue.Enqueue(i);
            }
            while (queue.Count != 0)
            {
                int i = queue.Dequeue();
                ref var a = ref parts[i];
                for (int k = a.firstLink; k < a.firstLink + a.links; k++)
                {
                    int j = model.contacts[k];
                    if (gone[j] || strength[j] == 5) continue;
                    ref var b = ref parts[j];
                    if (!a.Structural && b.Structural) continue;
                    int next = strength[i] - 1;
                    if (!b.Structural) next = 5;
                    else if (b.box.min.y >= a.box.max.y - .015f) next = 5;
                    else if (b.box.center.y < a.box.center.y - .08f) continue;
                    else if (b.axis < 0 && a.axis < 0) next--;
                    if (next <= strength[j]) continue;
                    strength[j] = (byte)next;
                    queue.Enqueue(j);
                }
            }
            for (int s = 0; s < model.sections.Length; s++)
            {
                ref var section = ref model.sections[s];
                for (int j = section.first; j < section.end; j++)
                {
                    if (gone[j] || strength[j] != 0) continue;
                    removed.Add(j);
                    gone[j] = dirty[s] = true;
                }
            }
        }
    }
}
