#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly string[] DepthsCampNames =
        {
            "Rootfall Refuge", "Crystal Sanctuary", "Spore Hollow", "The Sunken Grove",
            "The Forgotten Foundry", "The Buried Kingdom", "Wyrm's Cradle",
            "The Crystal Abyss", "The Silent Crypt", "Heart of the Forest"
        };

        static string DepthsCampName(int number) => number > 0 && number % 10 == 0 && number <= DepthsCampNames.Length * 10
            ? DepthsCampNames[number / 10 - 1] : "Heartroot Well";

        // Each well has one hearth court. Work in metres in a frame facing out from the
        // taproot. The opposite wall is reserved for the working camp services. Everything
        // here is local art, without network entities, hit boxes or changes to the floor.
        // Batch timber, bark and the spring by material. All of these
        // meshes belong to the same well and are released when its generator unloads.
        sealed class CampMesh
        {
            readonly List<Vector3> v = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>();
            readonly List<int> t = new List<int>();

            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int start = v.Count;
                v.Add(a); v.Add(b); v.Add(c); v.Add(d);
                float u = Vector3.Distance(a, b) * .55f, w = Vector3.Distance(a, d) * .55f;
                uv.Add(Vector2.zero); uv.Add(new Vector2(u, 0)); uv.Add(new Vector2(u, w)); uv.Add(new Vector2(0, w));
                t.Add(start); t.Add(start + 1); t.Add(start + 2);
                if (a != d) { t.Add(start); t.Add(start + 2); t.Add(start + 3); }
            }

            public void Block(Vector3 centre, Vector3 size, Quaternion rotation)
            {
                var x = rotation * Vector3.right * (size.x * .5f);
                var y = rotation * Vector3.up * (size.y * .5f);
                var z = rotation * Vector3.forward * (size.z * .5f);
                void Side(Vector3 p, Vector3 u, Vector3 w) => Face(p - u - w, p + u - w, p + u + w, p - u + w);
                Side(centre + x, y, z); Side(centre - x, z, y);
                Side(centre + y, z, x); Side(centre - y, x, z);
                Side(centre + z, x, y); Side(centre - z, y, x);
            }

            public void Beam(Vector3 a, Vector3 b, float width, float height)
            {
                var d = b - a;
                var normal = Mathf.Abs(d.normalized.y) > .98f ? Vector3.forward : Vector3.up;
                Block((a + b) * .5f, new Vector3(width, height, d.magnitude), Quaternion.LookRotation(d, normal));
            }

            public void Shaft(Vector3 a, Vector3 b, float bottom, float top, int sides = 8)
            {
                var rot = Quaternion.FromToRotation(Vector3.up, (b - a).normalized);
                Vector3 Offset(int i)
                {
                    float angle = i * (2 * Mathf.PI / sides);
                    return rot * new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                }
                for (int i = 0; i < sides; i++)
                {
                    var j = Offset(i); var k = Offset(i + 1);
                    Face(a + j * bottom, b + j * top, b + k * top, a + k * bottom);
                    Face(b, b + k * top, b + j * top, b);
                    Face(a, a + j * bottom, a + k * bottom, a);
                }
            }

            public void Emit(Transform parent, Material material, List<Mesh> meshes)
            {
                if (v.Count == 0 || !material) return;
                var mesh = new Mesh { name = "Well court " + material.name };
                meshes.Add(mesh);
                mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0);
                mesh.SetColors(v.Select(_ => material == wellRock ? DepthsRockTint : Color.white).ToList());
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                if (material == wellRock) BlendDepthsRock(mesh);
                var go = new GameObject(mesh.name);
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = material;
                r.shadowCastingMode = material.shader.name=="ForestRewrite/Crystal pond" ? ShadowCastingMode.Off : ShadowCastingMode.On;
                r.receiveShadows = true;
            }
        }

        static void PlaceWellBench(Transform parent, Vector3 foot, float yaw)
        {
            var wood = HollowFurniture.Wood;
            if (!wood) throw new InvalidOperationException("ATT woodenBench atlas unavailable");
            var mesh = HollowFurniture.Get("wooden-bench");
            var seat = new GameObject("woodenBench_LOD0") { layer = parent.gameObject.layer };
            seat.transform.SetParent(parent, false);
            var rotation = Quaternion.Euler(0, yaw, 0);
            seat.transform.localRotation = rotation;
            var bounds = mesh.bounds;
            seat.transform.localPosition = foot - rotation * new Vector3(bounds.center.x,bounds.min.y,bounds.center.z);
            seat.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = seat.AddComponent<MeshRenderer>();
            r.sharedMaterial = wood;
            r.shadowCastingMode = ShadowCastingMode.On;
            r.receiveShadows = true;
        }

        static void PlaceWellBenches(Transform court)
        {
            for (int side = -1; side <= 1; side += 2)
                PlaceWellBench(court, new Vector3(side * 1.44f, 0, HearthRadius), side * 90);
        }

        // Only these two visual branches belong in the client scenery. The parent
        // has a NetworkEntity and its scripted light belongs to the stock fire.
        static void PlaceWellFire(Transform court, Vector3 position)
        {
            var prefab = Resources.Load<GameObject>("network prefabs/environment/environment lighting/Campfire Infinite");
            var logs = prefab ? prefab.transform.Find("woodenCampfire") : null;
            var fx = prefab ? prefab.transform.Find("Fire/Particles") : null;
            if (!logs || !fx || !fx.GetComponent<ParticleSystem>() ||
                !logs.GetComponentInChildren<MeshRenderer>(true))
                throw new InvalidOperationException("ATT Campfire Infinite visuals unavailable");
            foreach (var part in new[] { logs, fx })
                foreach (var c in part.GetComponentsInChildren<Component>(true))
                    if (!(c is Transform || c is MeshFilter || c is MeshRenderer ||
                        c is ParticleSystem || c is ParticleSystemRenderer))
                        throw new InvalidOperationException("Unexpected component on "+part.name);

            var fire = new GameObject("ATT Campfire").transform;
            fire.SetParent(court, false);
            fire.localPosition = position;
            var stack = UnityEngine.Object.Instantiate(logs, fire, false);
            var flame = UnityEngine.Object.Instantiate(fx, fire, false);
            // Keep the authored particle rotation, offsets and materials.
            foreach (var node in fire.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = court.gameObject.layer;
            stack.gameObject.SetActive(true);
            flame.gameObject.SetActive(true);
            // Two full plumes obscure the fire at seated eye height. Thin the
            // smoke on this copy only, keeping ATT's sprites and colour curves.
            foreach (var system in flame.GetComponentsInChildren<ParticleSystem>(true))
            {
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                var mat = renderer ? renderer.sharedMaterial : null;
                if (!mat || (mat.name != "FireSmoke" && mat.name != "FireSmoke_dark")) continue;
                var emission = system.emission;
                emission.rateOverTimeMultiplier *= .18f;
                var main = system.main;
                main.startSizeMultiplier *= .60f;
            }
            flame.GetComponent<ParticleSystem>().Play(true);
        }

        static void DressDepthsCamp(Transform group, WellPlan plan, int floorNumber, List<Mesh> meshes)
        {
            if (!IsDepthsCamp(floorNumber) || floorNumber < 10 || floorNumber > 100) return;
            string name = DepthsCampName(floorNumber);
            var court = new GameObject(name).transform;
            court.SetParent(group, false);
            court.position = new Vector3(plan.C.x, plan.Floor, plan.C.y);
            var outwards = plan.Outward(plan.TrenchAngle + HearthAngle);
            court.rotation = Quaternion.LookRotation(new Vector3(outwards.x, 0, outwards.y), Vector3.up);
            var batches = new Dictionary<Material, CampMesh>();
            CampMesh Batch(Material mat)
            {
                if (!mat) mat = wellRock;
                if (!batches.TryGetValue(mat, out var batch)) batches[mat] = batch = new CampMesh();
                return batch;
            }
            Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
            Vector3 Ring(float angle, float radius, float y) => V(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);
            var up = Vector3.up;
            var id = Quaternion.identity;
            var hollow = HollowPrefab().transform;
            var models = hollow.GetComponentsInChildren<MeshRenderer>(true);
            var planks = models.FirstOrDefault(r => r.name.StartsWith("campsite_lamppost", StringComparison.OrdinalIgnoreCase));
            var timber = DepthsThemedCamps && floorNumber==10 ? Batch(planks ? planks.sharedMaterial : wellRootBark) : null;
            var bark = DepthsThemedCamps && (floorNumber==10 || floorNumber==100) ? Batch(wellRootBark) : null;
            var sap = HollowArt.Glow(new Color(.53f,.80f,.45f));

            // Only borrow mesh and material references. In particular, never instantiate
            // the mine's spawnable crystals, collectible mushrooms or storage prefabs.
            void Model(MeshRenderer source, Vector3 foot, float height, Quaternion pose)
            {
                if (!source) return;
                var filter = source.GetComponent<MeshFilter>();
                if (!filter || !filter.sharedMesh) return;
                var mesh = filter.sharedMesh;
                var bounds = mesh.bounds;
                var go = new GameObject(source.name);
                go.transform.SetParent(court, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = source.sharedMaterials;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                // The mine's crystal mesh lies on its back. Fit the rotated foot
                // before adding lean and yaw, so hanging and standing gems line up.
                bool crystal = source.name.StartsWith("crystal_01 ", StringComparison.Ordinal);
                float scale = height / Mathf.Max(.01f, crystal ? bounds.size.z : bounds.size.y);
                var align = crystal ? Quaternion.Euler(-90, 0, 0) : id;
                float width = crystal ? (floorNumber==80 ? .47f : .71f) : 1;
                var size = new Vector3(width,width,1)*scale;
                var offset = align * Vector3.Scale(bounds.center,size) - up * (height * .5f);
                // The lower 21% is the lower point of the double-ended gem.
                // Hide that point and a little of the shaft even on a leaned shard.
                if (crystal) offset += up * (height * .295f + .04f);
                go.transform.localScale = size;
                if (crystal) WellFacetGlow(renderer);
                go.transform.localRotation = pose * align;
                go.transform.localPosition = foot - pose * offset;
            }

            void Gem(string color, Vector3 p, float h, float yaw, float lean)
            {
                var source = models.FirstOrDefault(r => r.name == "crystal_01 " + color);
                Model(source, p, h, Quaternion.Euler(0, yaw, 0) * Quaternion.Euler(0, 0, lean));
            }
            void LightAt(Vector3 p, Color color, float range)
            {
                var go = new GameObject("Hearth glow");
                go.transform.SetParent(court, false); go.transform.localPosition = p;
                var lamp = go.AddComponent<Light>(); lamp.type = LightType.Point;
                lamp.intensity = 1.65f; lamp.range = range; lamp.color = color;
                lamp.shadows = LightShadows.None;
            }

            var hearth = V(0, 0, HearthRadius);
            WellVisual(floorNumber, "ATT wooden benches", () => PlaceWellBenches(court));
            WellVisual(floorNumber, "ATT campfire", () =>
            {
                PlaceWellFire(court, hearth);
                // One local light, with the stock warm colour and a shorter VR range.
                LightAt(hearth + up * .53f, new Color(1, .534f, .11f), 6.8f);
            });

            var garden = new WellGarden(court);
            var detail = new HollowArt();
            // Native roots are modelled in local Y. Seat the thick end inside
            // the lintel or branch and leave the fine tips pointing downwards.
            void Tendril(Vector3 top,int i,float height)
            {
                var root=Alta.Static.StaticEnvironmentPiece.Load(159u+(uint)(i%6))?.Prefab?
                    .GetComponentsInChildren<MeshFilter>(true)
                    .FirstOrDefault(f=>f.sharedMesh && f.sharedMesh.name.StartsWith("caveRoot_",StringComparison.Ordinal));
                if(!root) return;
                var mesh=root.sharedMesh;
                var b=mesh.bounds;
                float scale=height/b.size.y;
                // The hanging meshes have off-centre pivots. Seat the centroid
                // of their thick end in the supporting beam or bough.
                var anchor=Vector3.zero;
                int count=0;
                foreach(var v in mesh.vertices)
                    if(v.y>b.max.y-b.size.y*.075f){anchor+=v;count++;}
                anchor=count>0 ? anchor/count : b.center+up*b.extents.y;
                var q=Quaternion.Euler(0,i*137,0);
                garden.Append(root,top+up*.044f-q*anchor*scale,q,Vector3.one*scale);
            }
            void Pool(float x, float z, float radius)
            {
                HollowSurfaces.Create();
                var water = HollowCrystalLighting.Pond(null);
                if (!water) return;
                HollowSurfaces.Water(water);
                var centre = V(x, .095f, z);
                Batch(water).Shaft(centre - up * .18f, centre, radius, radius, 20);
                for (int i = 0; i < 16; i++)
                {
                    float a = i * Mathf.PI / 8;
                    var p = centre + Ring(a, radius, -.095f);
                    garden.Boulder(p,.57f,.216f+.086f*Mathf.Sin(i*2.21f),.47f,i*47);
                    if (i%5==2) garden.Frond(centre+Ring(a, radius+.12f,-.112f),.75f,i*47);
                }
            }

            // The lowest spiral rises on the right side of the court, so all tall
            // features stay inside radius 11.8 m, away from its rail and brackets.
            if (DepthsThemedCamps) switch (floorNumber)
            {
                case 10:
                    detail.Skin=HollowSkin.Rope;
                    foreach(int t in new[]{-1,1})
                    {
                        garden.Bed(2.94f*t,10.65f,.81f,t+4,true);
                        garden.Frond(V(t*2.66f,0,9.07f),1.21f,t*17);
                        detail.Rod(V(1.87f*t,2.95f,9.31f),V(1.87f*t,2.63f,9.31f),.026f,.026f,new Color(.51f,.35f,.21f),5);
                        detail.Lantern(V(1.87f*t,2.31f,9.31f),1.26f);
                        detail.Rod(V(2.55f*t,1.67f,9.48f),V(2.55f*t,1.85f,9.48f),.164f,.164f,new Color(.68f,.48f,.29f),8);
                    }
                    // A deep, pitched log shelter with pegged braces, stored timber and
                    // a final stretch of live roots descending from the rear lintel.
                    foreach (int sign in new[] { -1, 1 })
                    {
                        float x = sign * 2.55f;
                        foreach (float z in new[] { 9.48f, 11.12f })
                        {
                            bark.Shaft(V(x, -.08f, z), V(x, 2.7f, z), .16f, .12f);
                            timber.Beam(V(x, 2.56f, z), V(0, 3.87f, z), .19f, .18f);
                            timber.Beam(V(x, 1.94f, z), V(x * .63f, 3.02f, z), .12f, .125f);
                        }
                        for (int k = 0; k < 10; k++)
                        {
                            float z = 9.14f + .247f * k;
                            timber.Beam(V(x * 1.12f, 2.53f, z), V(0, 3.97f, z), .26f, .12f);
                        }
                        for (int k = 0; k < 6; k++)
                        {
                            float d = x * 1.32f + (k % 3 - 1) * .28f;
                            float y = .103f + k / 3 * .23f;
                            bark.Shaft(V(d, y, 9.1f + k * .03f), V(d, y, 10.56f), .14f, .12f);
                        }
                    }
                    for (int k = 0; k < 9; k++)
                    {
                        float x = -2.19f + .55f * k;
                        Tendril(V(x,3.95f-Mathf.Abs(x)*.49f,10.92f),k,.64f+.29f*(k%4));
                    }
                    timber.Beam(V(0,3.97f,8.96f),V(0,3.97f,11.54f),.24f,.235f);
                    break;

                case 20:
                    // A shallow spring fed from an arch of blue glassy crystals.
                    Pool(-3.95f, 8.87f, 1.03f);
                    garden.Bed(3.94f,9.28f,1.03f,4,true);
                    garden.Place("environment/hebios camps/hebios sections/hebios camp valley center section pond",
                        "lilyPad_01_LOD1",V(-4.36f,.111f,8.68f),Quaternion.Euler(0,18,0),Vector3.one*.68f);
                    garden.Bed(-4.06f,10.24f,.92f,2,true);
                    for (int i = 0; i < 9; i++)
                    {
                        float a = i * Mathf.PI / 8;
                        var p = V(-3.95f + Mathf.Cos(a) * 1.23f, -.08f, 8.87f + Mathf.Sin(a) * 1.23f);
                        Gem(i % 4 == 0 ? "green" : "blue", p, .76f + Mathf.Sin(a) * 2.18f + .28f * (i % 3), i * 64, 9 + 3 * (i % 4));
                    }
                    for (int k = 0; k < 4; k++) Gem("blue", V(3.41f + .48f * k, -.06f, 9.72f - .39f * k), 3.32f - .79f * k, 104 * k, 13);
                    LightAt(V(-3.85f, 1.47f, 8.86f), new Color(.2f, .66f, 1), 7);
                    break;

                case 30:
                    // The Hollow's three petrified mushroom models, with a cloud
                    // of tiny violet spores suspended below their gills.
                    garden.Bed(-3.68f,9.82f,1.25f,9,true);
                    // Small caps break up the edge of the grove without adding
                    // more lights, fruiting scripts or mushroom pickup spawns.
                    var caps=models.FirstOrDefault(m=>m.name=="giant_petrified_mushroom_01_LOD1");
                    if(caps)
                    {
                        var f=caps.GetComponent<MeshFilter>();
                        for(int j=0;j<7;j++)
                        {
                            float size=(.23f+.091f*(j%4))/f.sharedMesh.bounds.size.y;
                            var p=V((j%2==0?-1:1)*(2.84f+.18f*(j%4)),-.04f,7.04f+j*.15f);
                            garden.Append(f,p,Quaternion.Euler(0,j*107,0),Vector3.one*size);
                        }
                    }
                    garden.Bed(3.23f,9.9f,1.26f,4,true);
                    for(int k=0;k<5;k++) garden.Frond(V((k%2==0?1:-1)*(3.4f+.64f*Mathf.Sin(k)),0,7.58f+k*.35f),.79f+.14f*k,k*86);
                    for (int i = 0; i < 10; i++)
                    {
                        int shape = 1 + (i % 3);
                        var source = models.FirstOrDefault(m => m.name == "giant_petrified_mushroom_0" + shape + "_LOD0");
                        float h = i == 0 ? 4.4f : i == 1 ? 3.3f : .65f + .37f * (i % 4);
                        Model(source, V((i % 2 == 0 ? 1 : -1) * (3.15f + .91f * Mathf.Sin(2.7f * i)), -.07f, 10.24f - .3f * i),
                            h, Quaternion.Euler(0, i * 139, 0));
                    }
                    for (int i = 0; i < 48; i++)
                    {
                        var p = V((i % 2 == 0 ? 3.18f : -3.18f) + Mathf.Cos(i * 3.65f), .32f + (i * 11 % 29) * .075f, 8.85f + Mathf.Sin(i * 2.1f));
                        detail.Spore(p,.021f,i*.36f,new Color(.82f,.45f,1));
                    }
                    LightAt(V(2.76f, 2, 9.35f), new Color(.72f, .26f, 1), 6);
                    break;

                case 40:
                    DressWellSprings(court, meshes);
                    break;

                case 50:
                    DressWellFoundry(court, meshes);
                    break;

                case 60:
                    // The ATT trial columns flank a fitted vault of cut stone.
                    foreach (int sign in new[]{-1,1})
                    {
                        var foot=V(sign*3.29f,0,9.64f);
                        garden.Place("generation/mini dungeon trial","mrk_pillar_01_LOD0",
                            foot+up*1.10f,Quaternion.Euler(0,sign*12,0),Vector3.one*.70f);
                        garden.Bed(foot.x,foot.z,1.19f,sign+3,true);
                    }
                    detail.Skin=HollowSkin.Brick;
                    for(int j=0;j<15;j++)
                    {
                        float a=j*Mathf.PI/14;
                        detail.BevelBox(V(3.29f*Mathf.Cos(a),4.45f+3.01f*Mathf.Sin(a),9.64f),
                            V(j==7?1.12f:.82f,.795f,.91f),
                            Color.Lerp(new Color(.42f,.40f,.36f),new Color(.67f,.58f,.41f),.48f+.42f*Mathf.Sin(j*2.42f)),.072f,Quaternion.Euler(0,0,a*Mathf.Rad2Deg));
                    }
                    for (int k=0;k<7;k++)
                    {
                        float a=.29f+.417f*k;
                        if(k==3) continue;
                        Tendril(V(3.28f*Mathf.Cos(a),4.35f+3.01f*Mathf.Sin(a),9.37f),k,.83f+.49f*(k%4));
                    }
                    for(int side=-1;side<=1;side+=2)
                    {
                        var p=V(3.29f*side,0,9.64f);
                        detail.Skin=HollowSkin.Brick;
                        for(int k=0;k<3;k++)
                        {
                            var centre=p+V(side*(1.24f+.20f*k),.17f+k*.32f,.32f-.33f*k);
                            detail.BevelBox(centre,V(1.01f-.12f*k,.39f,1.06f),new Color(.43f,.40f,.34f),.055f,Quaternion.Euler(0,side*(11*k+11),0));
                        }
                        garden.Frond(p+V(side*.79f,0,-.65f),1.18f,side*73);
                    }
                    // Lamps hang from the original column collars at either side.
                    foreach(int side in new[]{-1,1})
                    {
                        var post=V(side*3.29f,0,9.64f);
                        detail.Skin=HollowSkin.Iron;
                        detail.Beam(post+V(0,3.93f,-.21f),post+V(0,3.93f,-.98f),.075f,.088f,new Color(.31f,.25f,.19f));
                        detail.Rod(post+V(0,3.96f,-.89f),post+V(0,3.51f,-.89f),.025f,.025f,new Color(.47f,.35f,.21f),5);
                        detail.Lantern(post+V(0,3.21f,-.89f),1.22f);
                    }
                    garden.Place("props/puzzle/mrk puzzle prefabs/mrk lantern_01","mrk_lantern_01_LOD0",
                        V(0,6.45f,9.64f),id,Vector3.one*.83f);
                    garden.Place("props/puzzle/mrk puzzle prefabs/mrk lantern_01","mrk_lantern_orb_01_LOD0",
                        V(0,6.18f,9.77f),id,Vector3.one*.83f);
                    LightAt(V(.07f,4.54f,8.65f),new Color(1,.68f,.25f),7.2f);
                    break;

                case 70:
                    DressWellCradle(court, meshes);
                    break;

                case 80:
                    garden.Bed(4.16f,9.27f,1.46f,3,false);
                    garden.Bed(-4.18f,9.18f,1.35f,8,false);
                    // Far overhead, opposing spires grow from ceiling and floor.
                    // Keep their line on this side of the lookout bridge.
                    for (int k = 0; k < 13; k++)
                    {
                        float a = .65f + (k - 6) * .094f;
                        float r = 8.8f + Mathf.Sin(k * 2.44f) * 1.24f;
                        var anchor = V(r * Mathf.Sin(a), plan.Ceiling - plan.Floor + .50f, r * Mathf.Cos(a));
                        var projected = court.TransformPoint(anchor);
                        if (plan.OnLanding(new Vector2(projected.x, projected.z), -2.25f)) continue;
                        Gem(k % 3 == 0 ? "pink" : "blue", anchor,
                            5.8f + (k * 7 % 9), k * 99, 180 - 4 * (k % 3));
                    }
                    foreach (int sign in new[] { -1, 1 })
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            float height = (i==0 ? 6.8f : i==1 ? 4.83f : i==2 ? 3.15f : i==3 ? 2.08f : 1.21f);
                            var at=V(sign*(i==1 ? 3.51f : 4.04f+.20f*i),-.1f,9.79f-.58f*i);
                            Gem((sign<0?i%2:1-i%2)==0 ? "pink" : "blue",at,height,i*56,sign*(i%2==0?8:-11));
                        }
                    }
                    foreach(int sign in new[]{-1,1})
                        for(int k=0;k<4;k++)
                        {
                            float a=3.58f+.19f*k;
                            Gem(k==2?"blue":"pink",V(sign*a,-.08f,7.54f-.16f*k),1.06f-.11f*k,31+18*k,sign*(9*k-8));
                        }
                    LightAt(V(0, 3.32f, 9.15f), new Color(.33f, .35f, 1), 9);
                    break;

                case 90:
                    // Reuse the native gravestone base alone, without a grave marker,
                    // text, inventory, identity or gameplay. The side niches hold blue gems.
                    foreach(int sign in new[]{-1,1})
                    {
                        var foot=V(sign*3.43f,0,9.12f);
                        garden.Bed(sign*3.74f,10.25f,.87f,sign+5,true);
                        for(int k=0;k<3;k++)
                        {
                            float scale=k==0?1.11f:k==1?.89f:.69f;
                            var p=foot+V(sign*(k==0?0:k==1?1.42f:.78f),.64f*scale,k==0?0:k==1?-.60f:-1.76f);
                            garden.Place("new/player grave","Gravestone_LOD2",p,Quaternion.Euler(0,sign*(169-k*15),0),Vector3.one*scale);
                        }
                        for(int i=0;i<4;i++)
                        {
                            var p=V(sign*(2.76f+.67f*i),-.11f,10.55f-.29f*i);
                            Gem("blue",p,i==1?3.08f:1.73f+.29f*(i%2),i*37,sign*(i-1)*4);
                        }
                        garden.Frond(V(sign*4.03f,-.016f,8.35f),.81f,sign*52);
                        garden.Frond(V(sign*3.75f,-.026f,7.28f),.54f,sign*69);
                        for(int i=0;i<12;i++)
                            detail.Spore(foot+V(Mathf.Sin(i*1.37f),.46f+.13f*i,Mathf.Cos(i*2.76f)),.021f,i*.79f,new Color(.33f,.81f,1));
                    }
                    LightAt(V(0,2.4f,8.52f),new Color(.17f,.58f,1),8);
                    break;

                case 100:
                    // The oldest well closes around a second crown of living branches.
                    // All boughs start above the high lookout and stay on the side
                    // opposite the player landing. Emerald sap runs down the root.
                    for (int i = 0; i < 12; i++)
                    {
                        float angle = -1.89f + i * .24f;
                        var trunk = Ring(angle, 1.75f, 17.2f + (i % 4) * .61f);
                        var fork = Ring(angle + .13f, 4.94f, 22.04f + (i % 3) * .81f);
                        var crown = Ring(angle - .09f, 7.21f + (i % 4) * 1.1f, plan.Ceiling - plan.Floor + .8f);
                        bark.Shaft(trunk, fork, 1.03f, .66f);
                        bark.Shaft(fork, crown, .67f, .26f);
                        bark.Shaft(fork, Ring(angle + .31f, 6.5f + i % 3, crown.y), .52f, .14f);
                        detail.Rod(trunk + Ring(angle, .94f, 0), fork + Ring(angle, .64f, 0), .055f, .033f, sap, 5);
                        if (i % 2 == 0) Gem("green", fork, 3.31f + i * .17f, 17 * i, 171);
                    }
                    for (int i = 0; i < 6; i++)
                    {
                        float angle = i * Mathf.PI * 2 / 6;
                        var last = Ring(angle, 3.9f, .33f);
                        for (int step = 1; step <= 13; step++)
                        {
                            float y = .33f + step * .77f;
                            var p = Ring(angle + .31f * Mathf.Sin(step * .49f), plan.RootRadius(plan.Floor + y) + .06f, y);
                            detail.Rod(last, p, .044f, .045f, sap, 5);
                            last = p;
                        }
                    }
                    // Braided, living roots cradle the final hearth. Their bases
                    // and the little ferns share the same native boulder sockets.
                    foreach(int sign in new[]{-1,1})
                    {
                        for(int strand=0;strand<3;strand++)
                        {
                            var start=V(sign*(3.22f+strand*.49f),-.37f,10.48f-.19f*strand);
                            for(int k=1;k<=7;k++)
                            {
                                float t=k/7f;
                                var end=V(sign*((3.18f+.43f*strand)*Mathf.Cos(t*1.63f)+.18f*Mathf.Sin(t*11+strand)),
                                    (4.46f+.34f*strand)*Mathf.Sin(t*1.59f),10.49f-.19f*strand+.24f*Mathf.Sin(k*1.5f+strand));
                                bark.Shaft(start,end,.36f-.022f*(k-1),.36f-.022f*k,7);
                                if(k>=4 && strand==1) Tendril(end,k+(sign+1)*4,.94f+.23f*(k%3));
                                start=Vector3.Lerp(start,end,.89f);
                            }
                        }
                        garden.Bed(sign*3.7f,9.60f,1.52f,sign+8,true);
                        for(int k=0;k<3;k++)
                        {
                            var basePoint=V(sign*(3.23f+k*.56f),0,9.82f-.36f*k);
                            Gem("green",basePoint,k==0?2.62f:k==1?1.83f:1.17f,k*119,sign*11);
                            garden.Frond(basePoint+V(.26f*sign,0,-.75f),1.35f,k*71);
                        }
                    }
                    Gem("green",V(0,4.87f,10.13f),2.2f,81,180);
                    // Clothe the crown joint and pick out the climbing roots.
                    for(int k=0;k<9;k++)
                    {
                        float x=.29f*(k-4);
                        var p=V(x,4.84f-.064f*x*x,9.95f);
                        garden.Frond(p,.75f+.12f*(k%3),k*53);
                    }
                    for(int i=0;i<24;i++)
                        detail.Spore(V(Mathf.Cos(i*3.77f)*2.93f,1.3f+.126f*i,10.18f+Mathf.Sin(i*1.71f)),.029f,i*.51f,new Color(.65f,1,.39f));
                    LightAt(V(0, 3.28f, 8.69f), new Color(.53f, 1, .41f), 11);
                    break;
            }
            // No shelter: the camp floor holds only the fire, benches, water and the table with its lock box.

            garden.Finish(meshes);
            if (detail.Mark > 0) detail.Finish(court,"Well detail");
            foreach (var pair in batches) pair.Value.Emit(court, pair.Key, meshes);
            MelonLogger.Msg($"FOREST_DEPTHS_CAMP_ART floor={floorNumber} site={name} batches={batches.Count}");
        }
    }
}
#endif
