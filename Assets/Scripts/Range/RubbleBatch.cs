using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ColonyPrototype.Range
{
    // One persistent draw per damaged house. The geometry is append-only. While
    // fragments move only their group transforms change, then all uploads stop.
    internal sealed class RubbleBatch : IDisposable
    {
        // Layout shared with RangeGeometry.hlsl. A record is either one solid
        // box or one corner of an original Blender triangle.
        [StructLayout(LayoutKind.Sequential)]
        private struct Shape
        {
            public Vector3 offset;
            public int group;
            public Vector3 sizeOrNormal;
            public int material;
            public Vector4 color;
            public Vector2 uv;
            public Vector2 padding;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Pose
        {
            public Vector3 position;
            public float padding;
            public Quaternion rotation;
            public Vector3 originalPivot;
            public float reserved;
        }

        private sealed class Stream<T> : IDisposable where T : struct
        {
            public readonly List<T> items = new();
            private GraphicsBuffer buffer;
            private int uploaded;

            public void Upload(MaterialPropertyBlock properties, string name, bool replace = false)
            {
                if (buffer == null || buffer.count < items.Count)
                {
                    buffer?.Dispose();
                    buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        Mathf.NextPowerOfTwo(Mathf.Max(16, items.Count)), Marshal.SizeOf<T>());
                    properties.SetBuffer(name, buffer);
                    uploaded = 0;
                }
                if (replace) uploaded = 0;
                if (items.Count == uploaded) return;
                buffer.SetData(items, uploaded, uploaded, items.Count - uploaded);
                uploaded = items.Count;
            }

            public void Dispose() => buffer?.Dispose();
        }

        private readonly Stream<Shape> boxes = new();
        private readonly Stream<Shape> details = new();
        private readonly Stream<Pose> poses = new();
        private readonly MaterialPropertyBlock properties = new();
        private RenderParams render;
        private bool dirty;
        private Bounds bounds;
        public int Parts { get; private set; }
        public int Bricks { get; private set; }
        public int Plates { get; private set; }

        public RubbleBatch(Material mat, Vector3 origin, Vector4 weather)
        {
            bounds = new Bounds(origin, Vector3.one * 6);
            properties.SetVector("_Weather", weather);
            render = new RenderParams(mat)
            {
                matProps = properties,
                shadowCastingMode = ShadowCastingMode.On,
                receiveShadows = true
            };
        }

        public int AddGroup(Vector3 pivot)
        {
            poses.items.Add(new Pose { originalPivot = pivot });
            return poses.items.Count - 1;
        }

        public void SetPose(int group, Vector3 position, Quaternion rotation)
        {
            Pose pose = poses.items[group];
            pose.position = position;
            pose.rotation = rotation;
            poses.items[group] = pose;
            bounds.Encapsulate(position);
            dirty = true;
        }

        public void AddPart(RangeModel model, int index, int group, Vector3 pivot)
        {
            ref var part = ref model.parts[index];
            var shape = new Shape { group = group, color = (Color)part.tint, material = part.material };
            if (part.vertexCount == 0)
            {
                shape.offset = part.box.center - pivot;
                shape.sizeOrNormal = part.box.size;
                boxes.items.Add(shape);
            }
            else
            {
                if (part.material == 0) shape.material = 7;
                for (int j = part.firstVertex; j < part.firstVertex + part.vertexCount; j += 3)
                {
                    shape.sizeOrNormal = Vector3.Cross(model.points[j+1] - model.points[j],
                        model.points[j+2] - model.points[j]).normalized;
                    for (int k = j; k < j + 3; k++)
                    {
                        shape.offset = model.points[k] - pivot;
                        shape.uv = model.uv[k];
                        details.items.Add(shape);
                    }
                }
            }
            Parts++;
            if (part.brickId != 0) Bricks++;
            if (part.material is 1 or 2 or 3) Plates++;
        }

        public void Draw()
        {
            if (dirty)
            {
                boxes.Upload(properties, "_Boxes");
                details.Upload(properties, "_Details");
                poses.Upload(properties, "_Poses", true);
                properties.SetInt("_BoxVertices", boxes.items.Count * 36);
                var expanded = bounds;
                expanded.Expand(8);
                render.worldBounds = expanded;
                dirty = false;
            }
            Graphics.RenderPrimitives(render, MeshTopology.Triangles, boxes.items.Count * 36 + details.items.Count);
        }

        public void Dispose()
        {
            boxes.Dispose();
            details.Dispose();
            poses.Dispose();
        }
    }
}
