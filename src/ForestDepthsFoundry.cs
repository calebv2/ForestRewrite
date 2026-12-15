#if FOREST_CLIENT
using System;
using Alta.Chunks;
using Alta.Networking;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // With the standalone location pack SyncLib registers this same art
        // independently. Resolve its stationary source without spawning a building.
        static Transform FoundryArtSource()
        {
            const string id = "ATT_TownBlacksmith";
            if (townVisualTemplates.TryGetValue(id, out var template) && template.Source)
                return template.Source;
            foreach (var prefab in Alta.Networking.PrefabManager.AllPrefabs)
            {
                if (prefab == null || (prefab.name != id && prefab.name != id + " (CustomizationIsland)")) continue;
                var coal = prefab.transform.Find("Blacksmith Building Chunk_prefab/forge_coal_LOD0");
                if (coal && coal.GetComponent<MeshFilter>()?.sharedMesh?.name == "batch_ATT_TownBlacksmith_1020")
                    return prefab.transform;
            }
            throw new InvalidOperationException("ATT blacksmith art unavailable");
        }

        // ATT places the furnace body in AdditionalStaticContent and the hatch,
        // bellows and effects on the network prefab. Share the originals' frame
        // without creating another network station, docks or item spawners.
        static void PlaceWellFurnace(Transform court, List<Mesh> meshes, WellGarden stock)
        {
            var recycler = Resources.Load<GameObject>("network prefabs/environment/blacksmithing/recycler");
            if (!recycler) throw new InvalidOperationException("Missing ATT recycler");
            var content = recycler.GetComponent<AdditionalStaticContent>();
            var entries = content ? Get<Array>(content,"staticContent") : null;
            if (entries == null) throw new InvalidOperationException("Missing ATT furnace static content");
            MeshFilter body = null;
            foreach (var entry in entries)
            {
                var model = Get<GameObject>(entry,"prefab");
                var part = model ? model.transform.Find("recycler_body_grp/recycler_body_LOD0") : null;
                if (!part) continue;
                body = part.GetComponent<MeshFilter>();
                break;
            }
            if (!body || !body.sharedMesh || body.sharedMesh.name != "recycler_body_LOD0_Atlased")
                throw new InvalidOperationException("Missing ATT recycler housing");
            var source = recycler.transform;
            const float scale = .91f;
            // Place the pivot midway along the apron, with the bucket clear of the seat.
            var rotation = Quaternion.Euler(0, 153, 0);
            var centre = new Vector3(-4.03f, -.024f, 9.14f);
            var origin = centre - rotation * new Vector3(.94f, 0, .25f) * scale;
            Vector3 At(float x, float y, float z) => origin + rotation * new Vector3(x, y, z) * scale;
            Matrix4x4 Pose(Transform part) => source.worldToLocalMatrix * part.localToWorldMatrix;
            void Part(MeshFilter part)
            {
                var m = Pose(part.transform);
                stock.Append(part, origin + rotation * (Vector3)m.GetColumn(3) * scale, rotation * m.rotation, m.lossyScale * scale);
            }

            stock.Append(body, origin, rotation, Vector3.one * scale);
            var bed = source.Find("Coal Bed/coal_bed_LOD1").GetComponent<MeshFilter>();
            Part(bed);
            var hatch = source.Find("Mesh/Fuel Hatch/recycler_fuelHatch/recycler_fuelHatch_LOD1");
            foreach (var f in hatch.GetComponentsInChildren<MeshFilter>(true))
                Part(f);
            var pump = source.Find("Bellows");
            foreach (var f in pump.GetComponentsInChildren<MeshFilter>(true))
                if (f.name.EndsWith("_LOD1", StringComparison.Ordinal)) Part(f);

            // Keep the authored rest pose of the leather. Bake once, without
            // keeping an armature, animator, interactive handle or update loop.
            var skin = pump.Find("bellows_body_LOD0").GetComponent<SkinnedMeshRenderer>();
            var leather = new Mesh { name = "ATT bellows leather" };
            meshes.Add(leather);
            skin.BakeMesh(leather);
            var frame = Pose(skin.transform);
            var render = stock.Show(leather, skin.sharedMaterial, origin + rotation * (Vector3)frame.GetColumn(3) * scale,
                rotation * frame.rotation, frame.lossyScale * scale);
            render.sharedMaterials = skin.sharedMaterials;

            // Drop the original coal bed into the crucible, preserving its native UVs.
            stock.Append(bed, At(2.06f, 1.083f, .012f), rotation, new Vector3(.298f, .403f, .296f) * scale);
            void Flame(string name, string path, float height, float speed, float rate)
            {
                var fire = source.Find(path);
                if (!fire || !fire.GetComponent<ParticleSystem>()) return;
                foreach (var c in fire.GetComponentsInChildren<Component>(true))
                    if (!(c is Transform || c is ParticleSystem || c is ParticleSystemRenderer))
                        throw new InvalidOperationException("Unexpected ATT fire component");
                var flame = UnityEngine.Object.Instantiate(fire, court, false);
                var m = Pose(fire);
                flame.localPosition = origin + rotation * (Vector3)m.GetColumn(3) * scale;
                flame.localRotation = rotation * m.rotation;
                flame.localScale = m.lossyScale * scale;
                flame.name = name;
                var system = flame.GetComponent<ParticleSystem>();
                var plume = system.main;
                plume.startSizeMultiplier *= height;
                plume.startSpeedMultiplier *= speed;
                var fireRate = system.emission;
                fireRate.rateOverTimeMultiplier *= rate;
                foreach (var fx in flame.GetComponentsInChildren<ParticleSystem>(true))
                {
                    fx.gameObject.layer = court.gameObject.layer;
                    if (fx == system) continue;
                    var sparks = fx.emission;
                    sparks.rateOverTimeMultiplier *= .38f;
                }
                flame.gameObject.SetActive(true);
                system.Play(true);
            }
            Flame("Forge embers","Point light/Particles Windows", .84f, .76f, .71f);
            Flame("Crucible","Fire Effect/Particles Windows", .41f, .44f, .54f);
            var glow = new GameObject("Firebox glow").AddComponent<Light>();
            glow.transform.SetParent(court, false);
            glow.transform.localPosition = At(.92f, 1.42f, 1.06f);
            glow.type = LightType.Point;
            glow.color = new Color(1, .395f, .098f);
            glow.intensity = 2.07f;
            glow.range = 3.84f;
            glow.shadows = LightShadows.None;

            // Stock on the iron apron between the bellows and firebox.
            const string iron = "props/ingots/Iron Ingot";
            var barScale = Vector3.one * 1.43f * scale;
            stock.Place(iron,"ingot_geo_LOD1", At(.96f, .886f, .177f), rotation, barScale);
            stock.Place(iron,"ingot_geo_LOD1", At(.96f, .886f, .335f), rotation, barScale);
            stock.Place(iron,"ingot_geo_LOD1", At(.96f, .975f, .256f), rotation * Quaternion.Euler(0, 7, 0), barScale);

            var bucket = At(-.69f, -.006f, .99f);
            const string tub = "cooking/wooden bucket";
            foreach (string piece in new[] { "wood","wood_bottom","metal_bottom","metal_top" })
                stock.Place(tub,"bucket_wooden_" + piece + "_LOD1", bucket, rotation, Vector3.one * 1.35f);
            for (int k = 0; k < 4; k++ )
            {
                var turn = Quaternion.Euler(0, 120 * k, 0);
                var pile = k == 3 ? new Vector3(0, .503f, 0) : new Vector3(.103f, .433f, 0);
                stock.Place("props/mining/coal","coal_01_Atlased_1", bucket + turn * pile,
                    turn * Quaternion.Euler(k * 7, 0, k * 11), Vector3.one * 1.18f);
            }
        }

        static void DressWellFoundry(Transform court, List<Mesh> meshes)
        {
            var smith = FoundryArtSource();
            var parts = new Dictionary<int, MeshFilter>();
            var stock = new WellGarden(court);
            const string prefix = "batch_ATT_TownBlacksmith_";
            foreach (var part in smith.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = part.sharedMesh;
                if (!mesh) continue;
                var key = mesh.name;
                if (!key.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(key.Substring(prefix.Length), out var id))
                    continue;
                // Multiple joined meshes have identical GameObject names. Retain the
                // exact batch and renderer from the matching part of the building.
                if (id == 974 || id == 975)
                {
                    if (part.transform.parent.name != "Chunk 20-31_prefab 5") continue;
                }
                else if (part.transform.parent.name != "Blacksmith Building Chunk_prefab") continue;
                parts[id] = part;
            }

            Transform Place(MeshFilter source, string name, Vector3 p, Quaternion pose, float scale)
            {
                var original = source.GetComponent<MeshRenderer>();
                if (!original || !original.sharedMaterial)
                    throw new InvalidOperationException("ATT smithy material unavailable for " + name);
                var item = new GameObject(name) { layer = court.gameObject.layer };
                item.transform.SetParent(court, false);
                item.transform.localPosition = p;
                item.transform.localRotation = pose;
                item.transform.localScale = Vector3.one * scale;
                item.AddComponent<MeshFilter>().sharedMesh = source.sharedMesh;
                var renderer = item.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = original.sharedMaterials;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                return item.transform;
            }

            void Shade(Transform item, Color tint)
            {
                var render = item.GetComponent<MeshRenderer>();
                var mat = render.sharedMaterial;
                if (!mat.HasProperty("_Color")) return;
                var values = new MaterialPropertyBlock();
                values.SetColor("_Color", mat.GetColor("_Color") * tint);
                render.SetPropertyBlock(values);
            }

            WellVisual(50, "ATT firebox", () => PlaceWellFurnace(court, meshes, stock));

            void LanternWick(Transform fx, Transform parent, Vector3 point)
            {
                if (!fx || !fx.GetComponent<ParticleSystem>()) return;
                foreach (var component in fx.GetComponentsInChildren<Component>(true))
                    if (!(component is Transform || component is ParticleSystem || component is ParticleSystemRenderer))
                        return;
                var flame = UnityEngine.Object.Instantiate(fx, parent, false);
                flame.localPosition = point;
                flame.localRotation = Quaternion.Euler(-90, 0, 0);
                // Contain the wick inside the cast iron cage. The full
                // ceiling-lantern plume engulfs this smaller lamp.
                foreach (var system in flame.GetComponentsInChildren<ParticleSystem>(true))
                    if (system.transform != flame) system.gameObject.SetActive(false);
                var wickFlame = flame.GetComponent<ParticleSystem>().main;
                wickFlame.startSizeMultiplier *= .64f;
                wickFlame.startSpeedMultiplier *= .48f;
                foreach (var node in flame.GetComponentsInChildren<Transform>(true))
                    node.gameObject.layer = court.gameObject.layer;
                flame.gameObject.SetActive(true);
                flame.GetComponent<ParticleSystem>().Play(false);
            }
            // The ATT stump has a recessed top. Mount on the cut face at 0.54 m,
            // below the outside edge of the bark at 0.596 m.
            var stump = smith.parent ? smith.parent.Find("ATT_TownDistrict/Chunk 21-33_prefab/anvil_stump") : null;
            var stumpModel = stump ? stump.GetComponent<MeshFilter>() : null;
            var block = new Vector3(3.82f, 0, 8.65f);
            if (stumpModel && stumpModel.sharedMesh && stumpModel.sharedMesh.name == "batch_ATT_TownDistrict_20741")
            {
                var foot = Place(stumpModel, "ATT anvil stump", block, Quaternion.Euler(0, 19, 0), 1);
                Shade(foot, new Color(.67f, .76f, .84f));
                block.y = .54f;
            }
            else
            {
                block.y = parts[975].sharedMesh.bounds.size.z * .88f - .012f;
                Place(parts[975], "ATT smith block", block, Quaternion.Euler(90, 19, 0), .88f);
            }
            var body = parts[995];
            const float anvilScale = .87f;
            var pose = Quaternion.Euler(0, 289, 0);
            var centre = block - Vector3.up * (body.sharedMesh.bounds.min.y * anvilScale + .003f);
            stock.Append(body, centre, pose, Vector3.one * anvilScale);
            var tail = parts[994];
            var offset = body.transform.InverseTransformPoint(tail.transform.position);
            stock.Append(tail, centre + pose * offset * anvilScale, pose, Vector3.one * anvilScale);

            // The authored shelf has three planks. Use the measured upper faces,
            // keeping the boxes below the iron and copper and clear of the posts.
            var rack = Quaternion.Euler(0, 18, 0);
            Vector3 Rack(float x, float y) => new Vector3(3.39f, -.005f, 10.21f) + rack * new Vector3(x, y, 0);
            stock.Append(parts[1093], Rack(0, 0), rack, Vector3.one);
            stock.Append(parts[974], Rack(-.51f, .338f), Quaternion.Euler(-90, 14, 0), Vector3.one * .41f);
            stock.Append(parts[974], Rack(-.13f, .338f), Quaternion.Euler(-90, 19, 0), Vector3.one * .41f);
            void Ingots(string metal, float x, float plank, float yaw)
            {
                var prefab = Resources.Load<GameObject>("network prefabs/props/ingots/" + metal + " Ingot");
                var bar = prefab ? prefab.transform.Find("ingot_geo_LOD1")?.GetComponent<MeshFilter>() : null;
                if (!bar || !bar.sharedMesh || bar.sharedMesh.name != "ingot_geo_LOD1") return;
                const float scale = 1.4f;
                var bounds = bar.sharedMesh.bounds;
                float first = plank - scale * bounds.min.y;
                var turn = rack * Quaternion.Euler(0, yaw, 0);
                var at = Rack(x, first);
                var gap = turn * Vector3.forward * .078f;
                stock.Append(bar, at - gap, turn, Vector3.one * scale);
                stock.Append(bar, at + gap, turn, Vector3.one * scale);
                var top = at + Vector3.up * (scale * bounds.size.y);
                stock.Append(bar, top, turn * Quaternion.Euler(0, 4, 0), Vector3.one * scale);
            }
            Ingots("Iron", -.51f, 1.231f, 0);
            Ingots("Copper", .14f, .777f, 83);
            var bin = new Vector3(5.04f, -.01f, 9.03f);
            stock.Append(parts[975], bin, Quaternion.Euler(-90, 9, 0), Vector3.one);
            stock.Append(parts[1019], bin + Vector3.up * .59f, Quaternion.Euler(0, 9, 0), Vector3.one * .18f);

            // Match the cast-iron lantern's suspension loop to the actual eye of
            // the camp lamp post. Both use the lighter native meshes here.
            var post = HollowPrefab().transform.Find("Lantern court/Hollow lamp post/Lamp Post/campsite_lamppost_LOD2");
            var wood = post ? post.GetComponent<MeshFilter>() : null;
            if (wood && wood.sharedMesh && wood.sharedMesh.name == "campsite_lamppost_LOD2")
            {
                var pole = Place(wood, "ATT smith post", new Vector3(4.63f, -.01f, 9.96f), Quaternion.Euler(0, 56, 0), 1);
                var hanger = pole.localPosition + pole.localRotation * new Vector3(0, 2.16f, -.75f);
                var lantern = hanger - new Vector3(.085f, .245f, 0);
                stock.Append(parts[1009], lantern, Quaternion.Euler(90, 0, 0), Vector3.one);
                var wick = Resources.Load<GameObject>("network prefabs/environment/environment lighting/Ceiling Lantern Lit");
                var point = lantern - Vector3.up * .154f;
                if (wick) LanternWick(wick.transform.Find("CeilingLight/ceilingLight_root_jnt/ceilingLight_arm_jnt/ceilingLight_Light_jnt/Fire/Particles"), court, point);
                var light = new GameObject("Lantern glow").AddComponent<Light>();
                light.transform.SetParent(court, false);
                light.transform.localPosition = point - Vector3.up * .18f;
                light.type = LightType.Point;
                light.color = new Color(1, .68f, .35f);
                light.intensity = 1.36f;
                light.range = 2.65f;
                light.renderMode = LightRenderMode.ForceVertex;
                light.shadows = LightShadows.None;
            }

            // Low ore and rock shelves, clear of the seats and the walk-in side.
            void Offcut(float x, float z, float size, float height, float yaw)
                => stock.Boulder(new Vector3(x, 0, z), size, height, size * .79f, yaw);
            Offcut(-5.18f, 7.65f, .77f, .49f, 114);
            Offcut(-5.44f, 7.88f, .47f, .28f, 56);
            Offcut(-4.85f, 7.48f, .39f, .19f, 28);
            Offcut(-5.74f, 9.28f, .91f, .84f, 218);
            Offcut(-5.73f, 8.94f, .58f, .41f, 59);
            Offcut(-6.08f, 9.16f, .52f, .31f, 134);
            Offcut(-5.81f, 8.61f, .36f, .16f, 98);
            Offcut(-3.05f, 10.58f, 1.38f, .87f, 19);
            Offcut(-2.58f, 10.41f, .72f, .48f, 173);
            Offcut(-2.36f, 10.26f, .44f, .28f, 47);
            Offcut(-4.14f, 10.36f, 1.71f, 1.32f, 55);
            Offcut(-5.06f, 9.98f, 1.54f, 1.04f, 16);
            stock.Finish(meshes);
        }
    }
}
#endif
