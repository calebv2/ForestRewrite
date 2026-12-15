#if FOREST_CLIENT
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Every camp floor gets the same plain camp: the stock fire and benches, the lamps,
        // the chests, and this lean-to. The themed set pieces that used to stand here
        // (crystal arches, mushroom groves, vaults, furnaces ...) are switched off.
        static readonly bool DepthsThemedCamps = false;
        static Bounds StockPartBounds(GameObject source)
        {
            bool any=false;var bounds=new Bounds();
            foreach(var filter in source.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh=filter.sharedMesh;
                if(!mesh)continue;
                var local=source.transform.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                var c=mesh.bounds.center;var e=mesh.bounds.extents;
                for(int i=0;i<8;i++)
                {
                    var p=local.MultiplyPoint3x4(c+new Vector3((i&1)==0?-e.x:e.x,(i&2)==0?-e.y:e.y,(i&4)==0?-e.z:e.z));
                    if(any)bounds.Encapsulate(p);else{bounds=new Bounds(p,Vector3.zero);any=true;}
                }
            }
            return bounds;
        }


        static WatchtowerParts stockTimber;
        static WatchtowerParts StockTimber() => stockTimber ?? (stockTimber = LoadWatchtowerParts());

        // A lean-to behind the fire, built only from the game's own watch tower timber:
        // branch posts, pole sticks and plank floors. Court frame: +Z points away from the taproot.
        static void BuildWellShelter(Transform court)
        {
            var kit = StockTimber();
            var shelter = new GameObject("Camp shelter").transform;
            shelter.SetParent(court, false);
            var planks = StockPartBounds(kit.Floor);
            int pieces = 0;
            GameObject Piece(GameObject source, string name)
            {
                var go = Object.Instantiate(source, shelter, false);
                go.name = name;
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) { c.enabled = false; Object.Destroy(c); }
                foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = court.gameObject.layer;
                go.SetActive(true);
                pieces++;
                return go;
            }
            // A pole stick lies along its local X and is about 2.35 m long.
            void Stick(Vector3 a, Vector3 b, string name, float thickness = 1)
            {
                var d = b - a;
                var go = Piece(kit.Beam, name);
                go.transform.localPosition = (a + b) * .5f;
                go.transform.localRotation = Quaternion.FromToRotation(Vector3.right, d.normalized);
                go.transform.localScale = new Vector3(d.magnitude / 2.35f, thickness, thickness);
            }
            // A branch post is about 6.1 m long, standing on its foot.
            void Post(float x, float z, float top)
            {
                var go = Piece(kit.Post, "Shelter post");
                go.transform.localPosition = new Vector3(x, -.35f, z);
                go.transform.localRotation = Quaternion.Euler(0, Mathf.Repeat(x * 71 + z * 37, 360), 0);
                go.transform.localScale = new Vector3(.7f, (top + .35f) / 6.1f, .7f);
            }
            // Plank squares laid from a to b, their top face on that line.
            void Planks(Vector3 a, Vector3 b, float width, string name)
            {
                var along = (b - a).normalized;
                var rotation = Quaternion.FromToRotation(Vector3.right, along);
                float length = (b - a).magnitude;
                int n = Mathf.Max(1, Mathf.RoundToInt(length / planks.size.x));
                for (int i = 0; i < n; i++)
                {
                    var scale = new Vector3(length / n / planks.size.x, 1, width / planks.size.z);
                    var go = Piece(kit.Floor, name);
                    go.transform.localRotation = rotation;
                    go.transform.localScale = scale;
                    go.transform.localPosition = Vector3.Lerp(a, b, (i + .5f) / n) -
                        rotation * Vector3.Scale(new Vector3(planks.center.x, planks.max.y, planks.center.z), scale);
                }
            }

            const float front = 9.5f, back = 11.5f, half = 2.3f, high = 2.55f, low = 1.75f;
            foreach (int side in new[] { -1, 1 })
            {
                Post(side * half, front, high);
                Post(side * half, back, low);
                // Rafter and a side rail.
                Stick(new Vector3(side * half, high - .06f, front - .35f), new Vector3(side * half, low - .06f, back + .3f), "Shelter rafter", 1.1f);
                Stick(new Vector3(side * half, .95f, front), new Vector3(side * half, .95f, back), "Shelter rail");
            }
            Stick(new Vector3(-half - .3f, high - .1f, front), new Vector3(half + .3f, high - .1f, front), "Shelter beam", 1.15f);
            Stick(new Vector3(-half - .3f, low - .1f, back), new Vector3(half + .3f, low - .1f, back), "Shelter beam", 1.15f);
            Stick(new Vector3(-half, .95f, back), new Vector3(half, .95f, back), "Shelter rail");
            // The roof: planks pitched from the front beam down to the back.
            float pitch = Mathf.Atan2(high - low, back - front);
            var down = new Vector3(0, -Mathf.Sin(pitch), Mathf.Cos(pitch));
            var eave = new Vector3(0, high + .1f, front - .4f);
            float run = (back - front + .8f) / Mathf.Cos(pitch);
            foreach (int side in new[] { -1, 1 })
                Planks(eave + Vector3.right * (side * 1.3f), eave + Vector3.right * (side * 1.3f) + down * run, 2.6f, "Shelter roof");
            // A low sleeping platform under it.
            Planks(new Vector3(-half + .15f, .24f, (front + back) * .5f), new Vector3(half - .15f, .24f, (front + back) * .5f), back - front - .3f, "Shelter platform");
            foreach (float z in new[] { front + .25f, back - .25f })
                Stick(new Vector3(-half + .1f, .1f, z), new Vector3(half - .1f, .1f, z), "Shelter bearer", 1.1f);
            MelonLogger.Msg($"FOREST_DEPTHS_CAMP_SHELTER pieces={pieces}");
        }
    }
}
#endif
