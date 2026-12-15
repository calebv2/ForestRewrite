#if FOREST_CLIENT
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Use only the visual parts of ATT's Spriggull clutch. Keep the
        // lighter straw bowl, adding back its structural boughs for close views.
        static void DressWellCradle(Transform court, List<Mesh> meshes)
        {
            const string nest = "creatures/monster drops/spriggull nest";
            const string egg = "creatures/monster drops/spriggull egg";
            const string ore = "environment/ore boulders/gold boulder";
            var garden = new WellGarden(court);
            var hollow = HollowPrefab().GetComponentsInChildren<MeshRenderer>(true);
            var jade = hollow.FirstOrDefault(m => m.name == "crystal_01 green");
            var rose = hollow.FirstOrDefault(m => m.name == "crystal_01 pink");

            Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
            Quaternion Yaw(float degrees) => Quaternion.Euler(0, degrees, 0);
            void Bowl(Vector3 at, float yaw, Vector3 size)
            {
                var pose = Yaw(yaw);
                garden.Place(nest, "spriggull_nest_LOD1_nest_base", at, pose, size);
                garden.Place(nest, "spriggull_nest_LOD1_hayCircle_inside", at, pose, size);
                garden.Place(nest, "spriggull_nest_LOD1_hayCircle_outside", at, pose, size);
                garden.Place(nest, "spriggull_nest_LOD1_hayPieces_outside", at, pose, size);
                garden.Place(nest, "spriggull_nest_LOD0_twigs_fat", at, pose, size);
            }
            void Shell(Vector3 basePoint, float height, float yaw, float lean, float spin)
            {
                // The stock origin sits in the broad part of the shell.
                float scale = height / .275f;
                garden.Place(egg, "spriggull_egg_LOD0", basePoint + Vector3.up * (.106f * scale),
                    Yaw(yaw) * Quaternion.Euler(0, 0, lean) * Yaw(spin), Vector3.one * scale);
            }
            void Vein(float x, float z, float width, float height, float yaw)
            {
                var p = V(x, -.02f, z);
                var size = V(width, height, width);
                garden.Place(ore, "Gold_Boulder_Rock_LOD1_Atlased", p, Yaw(yaw), size);
                garden.Place(ore, "Gold_ore_chunks_LOD1_Atlased", p, Yaw(yaw), size);
            }
            void Frond(float x, float z, float scale, float yaw)
                => garden.Frond(V(x, 0, z), scale * 1.86f, yaw);
            void Stone(float x, float z, float width, float rise, float depth, float yaw)
                => garden.Boulder(V(x, 0, z), width, rise, depth, yaw);
            void Gem(MeshRenderer source, float x, float z, float height, float yaw, float lean, float width)
            {
                if (!source) return;
                var pose = Yaw(yaw) * Quaternion.Euler(0, 0, lean);
                var mesh = source.GetComponent<MeshFilter>().sharedMesh;
                float scale = height / mesh.bounds.size.z;
                // Bury the entire lower point, including the side facing uphill.
                var at = V(x, -.08f - .103f * scale, z);
                garden.Show(mesh, source.sharedMaterial, at, pose * Quaternion.Euler(-90, 0, 0), V(width, width, 1) * scale);
            }

            // The high green fan shelters three eggs. The smaller one tilts
            // towards the aisle, exposing some straw between the shells.
            var clutch = V(-3.82f, -.119f, 8.91f);
            Bowl(clutch, 29, V(3.03f, 2.14f, 2.88f));
            Shell(clutch + V(-.43f, .33f, .17f), 1.21f, 18, 14, 147);
            Shell(clutch + V(.45f, .33f, .21f), 1.01f, 163, 21, 18);
            Shell(clutch + V(.07f, .33f, -.48f), .87f, 117, -40, 47);
            Gem(jade, -3.78f, 10.44f, 3.93f, 4, -17, .51f);
            Gem(jade, -4.62f, 10.01f, 2.67f, 154, -24, .69f);
            Stone(-3.19f, 10.31f, 1.17f, .88f, .93f, 39);
            Vein(-5.29f, 9.56f, 1.07f, 1.87f, 120);
            Stone(-2.76f, 10.48f, 1.43f, 1.38f, .97f, 21);
            Stone(-1.89f, 10.86f, .92f, .45f, .71f, 77);
            Stone(-1.47f, 10.72f, .52f, .21f, .55f, 151);
            Stone(-1.08f, 10.84f, .32f, .13f, .31f, 93);
            Frond(-1.71f, 10.57f, .45f, 72);
            Frond(-2.19f, 10.29f, .42f, 133);
            Gem(jade, -2.41f, 10.73f, 1.88f, 3, -36, .72f);
            Stone(-5.41f, 8.59f, .85f, .79f, .83f, 23);
            Stone(-5.18f, 8.08f, .56f, .28f, .5f, 13);
            Stone(-4.75f, 7.86f, .37f, .18f, .39f, 103);
            Stone(-4.39f, 7.78f, .24f, .13f, .29f, 56);
            Frond(-5.11f, 8.04f, .57f, 67);
            Frond(-5.38f, 8.89f, .67f, 165);
            Frond(-2.91f, 10.02f, .48f, 3);
            Frond(-4.32f, 7.98f, .39f, 325);
            Frond(-3.06f, 7.95f, .37f, 145);
            Stone(-3.31f, 7.82f, .42f, .19f, .33f, 29);
            Stone(-3.57f, 7.71f, .21f, .13f, .24f, 77);

            // A solitary egg in a lower, tighter bowl beside the exposed seam.
            var singleNest = V(3.67f, -.097f, 9.23f);
            Bowl(singleNest, -73, V(2.17f, 1.69f, 2.34f));
            Shell(singleNest + V(-.08f, .245f, .01f), 1.31f, 143, 22, 149);
            Vein(5.11f, 9.21f, 1.48f, 2.29f, 93);
            Vein(4.6f, 8.1f, 1.03f, 1.07f, 21);
            Stone(2.78f, 10.55f, 1.24f, 1.07f, .99f, 166);
            Stone(2.19f, 10.59f, .74f, .38f, .48f, 14);
            Stone(1.79f, 10.37f, .38f, .20f, .32f, 142);
            Stone(4.05f, 8.01f, .51f, .16f, .39f, 143);
            Stone(3.71f, 8.04f, .31f, .14f, .27f, 12);
            Gem(rose, 3.88f, 10.51f, 3.25f, 167, -24, .59f);
            Gem(rose, 5.32f, 8.58f, 2.16f, 179, 24, .67f);
            Gem(jade, 4.07f, 8.03f, .65f, 139, -21, .84f);
            Frond(5.06f, 8.51f, .81f, 14);
            Frond(5.27f, 7.83f, .62f, 99);
            Frond(3.58f, 10.33f, .47f, 239);
            Frond(2.73f, 9.78f, .43f, 35);
            Frond(4.17f, 7.75f, .43f, 5);
            Frond(2.24f, 10.59f, .53f, 74);
            Frond(2.53f, 10.08f, .53f, 235);
            Gem(rose, 2.48f, 10.48f, 1.84f, 161, -26, .71f);

            // Coins spill towards the bench, on the level patch by the fire.
            // GoldCoin is modelled face-on along its local Z axis.
            void Coins(float x, float z, int count, float yaw)
            {
                for (int i = 0; i < count; i++)
                    garden.Place("props/goldcoin", "goldCoin_LOD2", V(x + i * .009f, .018f + i * .045f, z - i * .005f),
                        Yaw(yaw + i * 43) * Quaternion.Euler(-90, 0, 0), Vector3.one * 1.35f);
            }
            Coins(2.79f, 8.43f, 1, 12);
            Coins(2.94f, 8.25f, 2, 132);
            Coins(2.66f, 8.24f, 1, 17);
            Coins(2.82f, 8.03f, 4, 80);
            Coins(2.44f, 8.08f, 1, 77);
            Coins(2.58f, 7.78f, 1, 113);

            // One shared wash across the two clutches keeps the shell markings
            // visible on their shaded side. The campfire remains the key light.
            var light = new GameObject("Cradle reflected light") { layer = court.gameObject.layer }.AddComponent<Light>();
            light.transform.SetParent(court, false);
            light.transform.localPosition = V(-.23f, 2.26f, 10.1f);
            light.type = LightType.Point;
            light.color = new Color(.54f, .76f, 1f);
            light.intensity = 1.12f;
            light.range = 7.5f;
            light.shadows = LightShadows.None;

            garden.Finish(meshes);
        }
    }
}
#endif
