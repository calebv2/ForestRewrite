#if FOREST_CLIENT
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // The stock Waterfall Top branches are VFX for a generated river. The
        // Hollow's Twin cascades span nine metres, so fit new shelves and arcs to
        // the well while keeping its ATT slate, moss, foliage and river shaders.
        static void DressWellSprings(Transform court, List<Mesh> meshes)
        {
            var rock = new HollowArt();
            var points = new List<Vector3>();
            var flow = new List<Vector4>();
            var indices = new List<int>();
            var slate = new Color(.36f, .42f, .45f);
            var crag = new Color(.29f, .32f, .34f);
            var moss = new Color(.28f, .42f, .21f);

            // The Hebios pond supplies static ferns and pads with anchored stems.
            const string pond = "environment/hebios camps/hebios sections/hebios camp valley center section pond";
            var garden = new WellGarden(court);

            // A few curved, two-sided leaves use the Hollow's Flower_Diffuse_256
            // swatch and baked sky light beside the darker native fern fronds.
            void Rushes(Vector3 p, float size)
            {
                int first = rock.Mark;
                for (int j = 0; j < 5; j++)
                {
                    float a = p.x + j * 2.40f;
                    var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                    float tall = .24f + .24f * Mathf.Cos(a * 4 + p.z);
                    rock.Leaf(p - Vector3.up * .03f, (dir * (.46f - .44f * tall) + Vector3.up * tall) * size,
                        Vector3.Cross(Vector3.up, dir) * (.061f * size), Vector3.up * (.22f * size),
                        Color.Lerp(new Color(.2f, .53f, .35f), new Color(.71f, .85f, .28f), .14f + tall), j < 2);
                }
                rock.NearOnly(first);
            }

            for (int s = -1; s <= 1; s += 2)
            {
                var centre = new Vector3(3.84f * s, 0, 9.62f);
                var turn = Quaternion.Euler(0, s * 19, 0);
                Vector3 P(float x, float y, float z) => centre + turn * new Vector3(x, y, z);
                float top = s < 0 ? 3.46f : 2.81f;
                float middle = s < 0 ? 1.17f : .85f;

                // Fractured, overlapping strata with damp undercuts. Keep the
                // channel floors level and bury each layer in the one below it.
                void Shelf(float x, float z, float foot, float h, float w, float d, bool green)
                {
                    int first = rock.Mark;
                    int sides = h < .4f ? 6 : 8;
                    var cap = P(x, h, z);
                    float rotation = .21f * Mathf.Sin(x * 5 + z);
                    float chamfer = Mathf.Min(.17f, (h - foot) * .42f);
                    // Reuse each perimeter sample for both adjacent faces.
                    void Edge(int j, out Vector3 rim, out Vector3 shoulder, out Vector3 basePoint)
                    {
                        j %= sides;
                        float angle = j * (2 * Mathf.PI / sides) + rotation;
                        float jig = Mathf.Sin(j * 43 + h * 9 + z);
                        float down = chamfer * (1 + jig * .44f);
                        var radial = turn * new Vector3(w * Mathf.Cos(angle), 0, d * Mathf.Sin(angle));
                        rim = cap + radial * (.75f + .075f * jig);
                        shoulder = cap + radial * (1 + .075f * jig) - Vector3.up * down;
                        basePoint = cap + radial * (.91f + .075f * jig) - Vector3.up * (h - foot);
                    }
                    Edge(0, out var lip, out var bevel, out var bottom);
                    var baseCorner = bottom;
                    for (int j = 0; j < sides; j++)
                    {
                        Edge(j + 1, out var nextLip, out var nextBevel, out var nextBottom);
                        rock.Skin = green ? HollowSkin.Moss : HollowSkin.Slate;
                        rock.Tri(cap, nextLip, lip, green ? moss : slate);
                        rock.Quad(lip, nextLip, nextBevel, bevel, green ? Color.Lerp(moss, slate, .44f) : slate);
                        rock.Skin = j % 3 == 1 ? HollowSkin.Rock : HollowSkin.Slate;
                        var tint = Color.Lerp(crag, slate, .48f + .32f * Mathf.Cos(h + j * 1.85f));
                        rock.Quad(bevel, nextBevel, nextBottom, bottom, tint);
                        rock.Paint(rock.Mark - 1, crag);
                        rock.Paint(rock.Mark - 2, crag);
                        // A seated player can see up underneath the broken lips.
                        if (foot > 0 && j > 0 && j < sides - 1)
                            rock.Tri(baseCorner, bottom, nextBottom, crag);
                        lip = nextLip; bevel = nextBevel; bottom = nextBottom;
                    }
                    rock.Smooth(first, 48);
                }
                Shelf(0, .45f, -.09f, top * .54f, 1.28f, .68f, false);
                Shelf(.09f * s, .45f, top * .47f, top - .29f, .99f, .62f, false);
                Shelf(0, .43f, top - .46f, top - .06f, 1.09f, .54f, true);
                Shelf(0, .79f, top - .34f, top + .3f, .76f, .34f, true);
                Shelf(0, -.42f, -.07f, middle - .06f, 1.16f, .67f, true);
                for (int bank = -1; bank <= 1; bank += 2)
                {
                    float x = bank * .97f;
                    float ridge = bank == s ? top + .21f * s : top * (.74f - .061f * s);
                    Shelf(x, .14f, -.09f, ridge * .6f, .62f, .66f, false);
                    Shelf(x, .18f, ridge * .51f, ridge, .53f, .55f, true);
                    Shelf(x * 1.16f, -.45f, -.09f, middle + .36f, .53f, .57f, true);
                    Shelf(x * .94f, -.91f, -.09f, middle * .67f, .42f, .47f, false);
                    Shelf(x * .81f, -.44f, middle - .21f, middle + (bank == s ? .21f : .09f), .34f, .46f, false);
                    garden.Frond(P(x * 1.09f, ridge, .16f), .75f - bank * .095f, bank * 73 + s * 30);
                    var ledge = P(x * 1.16f, middle + .36f, -.6f);
                    garden.Place(pond, "fern_01_small_LOD0", ledge - Vector3.up * .025f,
                        Quaternion.Euler(0, bank * 38 + s * 62, 0), Vector3.one * (.8f + s * bank * .19f));
                    Rushes(ledge + turn * new Vector3(.1f * bank, 0, -.08f), .86f);
                    Rushes(P(x * .97f, ridge, -.04f), bank != s ? .94f : .72f);
                    if (bank == s) garden.Frond(P(x * 1.64f, 0, -.94f), 1.24f, -23 * s);

                    // A creeper roots in the shelf and folds over its bevel. Use
                    // two-sided leaves so the underside reads from the benches.
                    int vine = rock.Mark;
                    rock.Skin = HollowSkin.Moss;
                    var root = P(x, ridge - .016f, -.15f);
                    var bend = P(x + .1f * bank, ridge - .095f, -.46f);
                    float length = bank == s ? .81f : .54f;
                    var tip = P(x + .18f * bank, ridge - length, -.45f);
                    rock.Rod(root, bend, .029f, .022f, moss, 4);
                    rock.Rod(bend, tip, .023f, .009f, moss, 4);
                    for (int q = 0; q < 5; q++)
                    {
                        float t = .235f * q;
                        var node = Vector3.Lerp(bend, tip, t);
                        float dx = (q % 2 == 0 ? 1 : -1) * bank;
                        rock.Leaf(node, turn * new Vector3(dx * .16f, -.14f, -.064f),
                            turn * new Vector3(.049f, .053f * dx, 0), turn * Vector3.back * .055f,
                            Color.Lerp(new Color(.19f, .47f, .21f), new Color(.61f, .78f, .35f), t));
                    }
                    rock.NearOnly(vine);
                }
                Rushes(P(-.25f * s, top + .3f, .71f), .81f);
                garden.Place(pond, "lilyPad_01_LOD1", P(.19f * s, .072f, -1.925f),
                    Quaternion.Euler(0, -77 * s, 0), Vector3.one * .41f);

                // Roll the edges back into the stone. TEXCOORD0 carries width,
                // travel time, free fall and foam, as in the Hollow's CascadeSurface.
                int steps = 10;
                int start = points.Count;
                void Row(float z, float y, float width, float time, float fall, float foam, float offset = 0)
                {
                    int row = points.Count;
                    float centreX = offset + width * .079f * Mathf.Sin(time * 3 + s);
                    // Leave a quiet patch around the anchored lily pads.
                    float ripple = z < -1.73f ? .002f : .012f;
                    for (int i = 0; i <= steps; i++)
                    {
                        float u = i / (float)steps, v = 2 * u - 1;
                        float curl = v * v * v * v;
                        float noise = Mathf.Sin(17 * u + s) + .6f * Mathf.Sin(35 * u + time);
                        points.Add(P(v * width + centreX,
                            y + ripple * noise - curl * (.05f + .07f * foam),
                            z + .024f * noise + .12f * curl));
                        flow.Add(new Vector4(u, time + s * .39f, fall, foam * (1 - curl)));
                        if (row == start || i == 0) continue;
                        int b = row + i - 1, a = b - steps - 1;
                        indices.Add(a); indices.Add(a + 1); indices.Add(b);
                        indices.Add(a + 1); indices.Add(b + 1); indices.Add(b);
                    }
                }
                void Drop(float lip, float bed, float h, float reach, float width, float time, float offset = 0)
                {
                    for (int j = 0; j <= 8; j++)
                    {
                        float t = j / 8f;
                        Row(lip - reach * t, Mathf.Lerp(h, bed + .034f, t * t),
                            width * (1 - .21f * Mathf.Sin(t * Mathf.PI) + .025f * t), time + t, t, 0, offset);
                    }
                    Row(lip - reach - .09f, bed + .103f, width, time + 1.08f, 1, 1, offset * .94f);
                    Row(lip - reach - .19f, bed + .024f, width * 1.06f, time + 1.17f, .6f, .32f, offset * .8f);
                }
                float upperOffset = s > 0 ? .145f : 0;
                Row(.73f, top - .05f, .32f, -.5f, 0, 0, upperOffset);
                Drop(-.08f, middle, top, .51f, s < 0 ? .49f : .35f, 0, upperOffset);
                Drop(-1.02f, .07f, middle, .43f, .59f, 1.42f);
                Row(-1.765f, .068f, .76f, 2.72f, 0, 0);
                Row(-1.94f, .068f, .8f, 2.94f, 0, 0);
                Row(-2.14f, .068f, .62f, 3.07f, 0, 0);
                Row(-2.28f, -.015f, .43f, 3.26f, 0, 0);

                // A stone tooth splits the lower spring's outflow. A smaller
                // arc rejoins the main sheet in the basin on the middle shelf.
                if (s > 0)
                {
                    Shelf(-.26f, .14f, top - .31f, top + .12f, .16f, .29f, false);
                    start = points.Count;
                    steps = 5;
                    Row(.6f, top - .08f, .13f, -.56f, 0, 0, -.42f);
                    Drop(-.04f, middle, top, .49f, .123f, -.16f, -.42f);
                    Row(-.89f, middle - .095f, .19f, 1.19f, 1, 0, -.31f);
                }

                for (int j = 0; j <= 12; j++)
                {
                    float a = -.55f + j * .35f;
                    float x = .87f * Mathf.Cos(a), z = -1.57f - .69f * Mathf.Sin(a);
                    float h = .12f + .065f * (1 + Mathf.Cos(j * 2 + s)) * Mathf.Abs(Mathf.Cos(a));
                    Shelf(x, z, -.06f, h, .28f + .061f * Mathf.Sin(j * 3.46f), .26f, j % 4 == 0);
                    if (j == 2 || j == 10) Rushes(P(x, h, z), .67f);
                }
                rock.Spill(P(0, middle + .55f, -.95f), new Color(.25f, .92f, .95f), 3.7f, 1.1f);
                rock.Spill(P(0, top, -.3f), new Color(.45f, .85f, .94f), 2.4f, .72f);
            }
            // Finish populates the ATT texture cache and owns its meshes via HollowBatch.
            rock.Finish(court, "Fern banks");
            garden.Finish(meshes);
            var water = new GameObject("Sunken Grove springs") { layer = court.gameObject.layer };
            water.transform.SetParent(court, false);
            var mesh = new Mesh { name = water.name };
            meshes.Add(mesh);
            mesh.SetVertices(points); mesh.SetUVs(0, flow); mesh.SetTriangles(indices, 0, true);
            var bounds = mesh.bounds; bounds.Expand(.15f); mesh.bounds = bounds;
            mesh.UploadMeshData(true);
            water.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = water.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = HollowSurfaces.Cascade();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
    }
}
#endif
