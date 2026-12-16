using System.Collections.Generic;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares
{
    // One shared mesh per style, one small unfiltered palette texture per colour. No sub-item bodies.
    internal static class FlareArtwork
    {
        private static readonly Material[] Paint = new Material[FlarePalette.Count];
        private enum Style { Single, Box, Rack }
        private static Mesh _single, _rack;
        private static readonly Mesh[] Boxes = new Mesh[FlareStock.Capacity + 1];

        internal static void Build(GameObject go, Vector3 size, FlareColor color, bool box)
        {
            if (!Paint[(int)color])
            {
                var rgb = FlarePalette.PrimaryRgb(color);
                var palette = new Texture2D(8, 1, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                palette.SetPixels(new[] {
                    new Color(.30f,.17f,.08f), new Color(.55f,.34f,.18f), new Color(.82f,.64f,.35f),
                    new Color(.14f,.12f,.09f), new Color(.93f,.86f,.68f), new Color(rgb.R, rgb.G, rgb.B),
                    new Color(.64f,.43f,.23f), new Color(.25f,.31f,.29f)
                });
                palette.Apply(false, true);
                var shader = Shader.Find("Standard") ?? Shader.Find("Legacy Shaders/Diffuse") ?? Shader.Find("Unlit/Texture");
                if (!shader) throw new System.InvalidOperationException("No item shader available");
                Paint[(int)color] = new Material(shader) { mainTexture = palette };
            }
            if (box && !Boxes[0])
            {
                for (int n = 0; n < Boxes.Length; ++n) Boxes[n] = Make(size, Style.Box, n);
            }
            if (!box && !_single) _single = Make(size, Style.Single, 1);
            go.AddComponent<MeshFilter>().sharedMesh = box ? Boxes[FlareStock.Capacity] : _single;
            go.AddComponent<MeshRenderer>().sharedMaterial = Paint[(int)color];
        }

        internal static void SetCount(MeshFilter mesh, int count) =>
            mesh.sharedMesh = Boxes[Mathf.Clamp(count, 0, FlareStock.Capacity)];

        internal static void BuildRack(GameObject go)
        {
            // Decorative only. Do not intercept the pointer or register another physics/save item.
            if (!_rack) _rack = Make(Vector3.one, Style.Rack, 0);
            go.AddComponent<MeshFilter>().sharedMesh = _rack;
            go.AddComponent<MeshRenderer>().sharedMaterial = Paint[0];
        }

        private static Mesh Make(Vector3 size, Style style, int remaining)
        {
            var verts = new List<Vector3>();
            var uv = new List<Vector2>();
            var tris = new List<int>();
            void Face(Vector3 center, Vector3 a, Vector3 b, int paint)
            {
                int i = verts.Count;
                verts.Add(Vector3.Scale(center - a - b, size));
                verts.Add(Vector3.Scale(center + a - b, size));
                verts.Add(Vector3.Scale(center + a + b, size));
                verts.Add(Vector3.Scale(center - a + b, size));
                for (int j = 0; j < 4; j++) uv.Add(new Vector2((paint + .5f) / 8f, .5f));
                tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
                tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
            }
            void Block(float x, float y, float z, float w, float h, float d, int paint)
            {
                var c = new Vector3(x,y,z);
                var a = Vector3.right * (w * .5f);
                var b = Vector3.up * (h * .5f);
                var f = Vector3.forward * (d * .5f);
                Face(c + a,b,f,paint); Face(c - a,f,b,paint);
                Face(c + b,f,a,paint); Face(c - b,a,f,paint);
                Face(c + f,a,b,paint); Face(c - f,b,a,paint);
            }
            if (style == Style.Rack)
            {
                // In metres about the original fishing-hook display. The tabletop ends at
                // +.27 m and leaves the existing stall and its stock usable underneath.
                Block(0,.255f,0,.58f,.03f,.42f,1);
                for (int side = -1; side <= 1; side += 2)
                {
                    Block(0,.246f,.207f*side,.59f,.034f,.013f,6);
                    for (int end = -1; end <= 1; end += 2)
                        Block(.269f*side,.066f,.186f*end,.029f,.35f,.026f,0);
                }
            }
            else if (style == Style.Box)
            {
                Block(0,-.08f,0,.98f,.84f,.98f,1);
                Block(0,.35f,0,.96f,.04f,.96f,3);
                for (int side = -1; side <= 1; side += 2)
                {
                    Block(0,.41f,.46f*side,1,.14f,.08f,6);
                    Block(.47f*side,.41f,0,.06f,.14f,.84f,6);
                    Block(0,-.08f,.495f*side,.56f,.40f,.01f,4);
                    Block(0,-.08f,.502f*side,.46f,.19f,.01f,5);
                    Block(.36f*side,-.07f,0,.055f,.85f,.995f,0);
                }
                for (int i = 0; i < remaining; ++i)
                {
                    float x = ((i % 4) - 1.5f) * .212f, z = (i / 4 - .5f) * .40f;
                    Block(x,.405f,z,.15f,.085f,.30f,4);
                    Block(x,.47f,z,.145f,.055f,.27f,5);
                }
            }
            else
            {
                Block(0,0,0,.82f,.97f,.82f,4);
                Block(0,.36f,0,.94f,.265f,.94f,5);
                Block(0,-.38f,0,.94f,.235f,.94f,0);
                Block(0,.12f,0,.85f,.065f,.85f,5);
                Block(0,-.21f,0,.90f,.05f,.90f,2);
            }
            var mesh = new Mesh { name = style == Style.Box ? "Signal box " + remaining : "Signal " + style };
            mesh.SetVertices(verts); mesh.SetUVs(0, uv); mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
