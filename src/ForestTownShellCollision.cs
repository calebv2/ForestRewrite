#if FOREST_CLIENT
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float TownShellGroundRange = 56f;
        const float TownShellVerticalRange = 24f;

        static void SetTownShellAvailability(TownVisual view, bool fullLoaded, Vector3? playerFeet)
        {
            if (view.Shell == null) return;
            bool useFallbackCollision = false;
            if (!fullLoaded && playerFeet.HasValue)
            {
                // Spectator cameras and client-only layouts must not activate player collision.
                Vector3 delta = playerFeet.Value - view.Position;
                useFallbackCollision = Mathf.Abs(delta.y) <= TownShellVerticalRange &&
                    delta.x*delta.x + delta.z*delta.z <= TownShellGroundRange*TownShellGroundRange;
            }
            if (useFallbackCollision && view.Collision == null)
                view.Collision = CreateTownShellCollision(view.Shell.transform, view.Template, view.Prefab);
            if (view.Collision != null && view.Collision.activeSelf != useFallbackCollision)
                view.Collision.SetActive(useFallbackCollision);
            if (view.DistantArt.activeSelf == useFallbackCollision)
                view.DistantArt.SetActive(!useFallbackCollision);
            if (view.Shell.activeSelf == fullLoaded) view.Shell.SetActive(!fullLoaded);
        }

        static GameObject CreateTownShellCollision(Transform parent, TownVisualTemplate template, string name)
        {
            var solid = new GameObject("Town approach collision") { layer = template.Source.gameObject.layer };
            solid.SetActive(false);
            solid.transform.SetParent(parent,false);
            var copies = new Dictionary<Transform,Transform> {{template.Source,solid.transform}};
            // Show the art for the collision players encounter while the network building streams in.
            // A local stand-in has no registered prefab ID, so it cannot trigger the network handoff.
            CopyTownMeshes(template.ApproachMeshes,copies);
            solid.AddComponent<ForestTownModelPresence>().Configure(null,false);
            int count = 0;
            foreach (var authored in template.SolidColliders)
            {
                var obj = CopyTownPose(authored.transform,copies).gameObject;
                Collider copy;
                switch (authored)
                {
                    case BoxCollider box:
                        var boxCopy=obj.AddComponent<BoxCollider>();
                        boxCopy.center=box.center;
                        boxCopy.size=box.size;
                        copy=boxCopy;
                        break;
                    case MeshCollider mesh:
                        var meshCopy=obj.AddComponent<MeshCollider>();
                        meshCopy.cookingOptions=mesh.cookingOptions;
                        meshCopy.sharedMesh=mesh.sharedMesh;
                        copy=meshCopy;
                        break;
                    case CapsuleCollider capsule:
                        var capsuleCopy=obj.AddComponent<CapsuleCollider>();
                        capsuleCopy.center=capsule.center;
                        capsuleCopy.radius=capsule.radius;
                        capsuleCopy.height=capsule.height;
                        capsuleCopy.direction=capsule.direction;
                        copy=capsuleCopy;
                        break;
                    case SphereCollider sphere:
                        var sphereCopy=obj.AddComponent<SphereCollider>();
                        sphereCopy.center=sphere.center;
                        sphereCopy.radius=sphere.radius;
                        copy=sphereCopy;
                        break;
                    default:
                        continue;
                }
                copy.sharedMaterial=authored.sharedMaterial;
                copy.contactOffset=authored.contactOffset;
                count++;
            }
            MelonLogger.Msg($"FOREST_TOWN_APPROACH_COLLISION_READY name={name} solidColliders={count}");
            return solid;
        }
    }
}
#endif
