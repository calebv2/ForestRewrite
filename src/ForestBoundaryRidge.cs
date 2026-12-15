using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void PrepareForestBoundaryRidge(State state, int seed)
        {
            if (state.Ridge != null || seed != 355373694) return;
            var terrain = state.Terrain;
            if ((terrain.Offset - new Vector3(-2048, 0, -2048)).sqrMagnitude > .01f) return;
            var ridge = new ForestBoundaryRidge(terrain);
            try
            {
                using (var stream = typeof(ForestRewriteMod).Assembly.GetManifestResourceStream("ForestRewrite.BoundaryRidge"))
                    ridge.Apply(stream);
                state.Ridge = ridge;
                MelonLogger.Msg("FOREST_BOUNDARY_RIDGE_READY");
            }
            catch (Exception error)
            {
                ridge.Restore();
                MelonLogger.Error("FOREST_BOUNDARY_RIDGE_FAILED " + error);
            }
        }
    }

    internal sealed class ForestBoundaryRidge
    {
        readonly TerrainInfo terrain;
        readonly List<BaseRiverRoute.Grade> grades = new List<BaseRiverRoute.Grade>();
#if FOREST_CLIENT
        struct Paint { internal int Index; internal Color32 Before, After; }
        Paint[] paint;
#endif
        internal ForestBoundaryRidge(TerrainInfo terrainInfo) { terrain = terrainInfo; }

        internal void Apply(Stream input)
        {
            var data = terrain.TerrainData;
            if (data.heightmapResolution != 4097 || (data.size - new Vector3(4096, 1000, 4096)).sqrMagnitude > .01f)
                throw new InvalidDataException("Forest boundary terrain grid mismatch.");
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            using (var reader = new BinaryReader(gzip))
            {
                if (reader.ReadInt32() != 0x46524731) throw new InvalidDataException("Unknown forest boundary format.");
                int tiles = reader.ReadInt32();
                for (int i = 0; i < tiles; i++)
                {
                    int x = reader.ReadUInt16(), z = reader.ReadUInt16();
                    int width = reader.ReadUInt16(), height = reader.ReadUInt16(), runs = reader.ReadUInt16();
                    var before = data.GetHeights(x, z, width, height);
                    var after = (float[,])before.Clone();
                    for (int run = 0; run < runs; run++)
                    {
                        int first = reader.ReadUInt16(), end = first + reader.ReadUInt16();
                        for (int j = first; j < end; j++) after[j / width, j % width] = reader.ReadUInt16() / 32767f;
                    }
                    grades.Add(new BaseRiverRoute.Grade(x, z, before, after, 0, 0));
                    data.SetHeightsDelayLOD(x, z, after);
                }
                data.SyncHeightmap();
#if FOREST_CLIENT
                var splat = terrain.Splat;
                if (!splat || splat.width != 2048 || splat.height != 2048)
                    throw new InvalidDataException("Forest boundary material grid mismatch.");
                var pixels = splat.GetPixels32();
                var entries = new Paint[reader.ReadInt32()];
                for (int i = 0; i < entries.Length; i++)
                {
                    int x = reader.ReadUInt16(), z = reader.ReadUInt16(), index = z * splat.width + x;
                    var before = pixels[index];
                    var target = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), before.a);
                    entries[i] = new Paint { Index = index, Before = before, After = target };
                    pixels[index] = target;
                }
                paint = entries;
                splat.SetPixels32(pixels);
                splat.Apply(false, false);
#endif
            }
        }

        internal void Restore()
        {
            if (terrain && terrain.TerrainData && grades.Count > 0)
            {
                foreach (var grade in grades) grade.RestoreHeights(terrain.TerrainData, true);
                terrain.TerrainData.SyncHeightmap();
            }
            grades.Clear();
#if FOREST_CLIENT
            if (paint == null || !terrain || !terrain.Splat) return;
            var splat = terrain.Splat;
            var pixels = splat.GetPixels32();
            foreach (var entry in paint)
                if (pixels[entry.Index].Equals(entry.After)) pixels[entry.Index] = entry.Before;
            splat.SetPixels32(pixels);
            splat.Apply(false, false);
            paint = null;
#endif
        }
    }
}
