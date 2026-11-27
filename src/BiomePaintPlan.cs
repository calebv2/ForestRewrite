using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
namespace ForestRewrite
{
    public sealed class BiomePaintCell { public int x; public int z; public string biome; }
    public sealed class BiomePaintPlan
    {
        public int version=1;
        public int cellSize=64;
        public BiomePaintCell[] cells=new BiomePaintCell[0];
        public ForestLakePlacement lake;
        public static readonly string[] Names={"Standard Woods Biome Folder","Birch Woods Biome","Walnut Woods Biome","Redwood Biome","Ash Woods Biome","Thick Woods Biome","Open Woods Biome","Deadwood Biome","Bramble Woods Biome","Great Mushroom Biome"};
        public static long Key(int x,int z){return ((long)x<<32)^(uint)z;}
        public static long KeyAt(float x,float z){return Key((int)Math.Floor(x/64.0),(int)Math.Floor(z/64.0));}
        public Dictionary<long,BiomePaintCell> Validate()
        {
            if(version!=1||cellSize!=64||cells==null||cells.Length>16384)throw new InvalidDataException("Unsupported biome paint format or cell count.");
            if(!lake.IsValid())throw new InvalidDataException("Invalid lake marker coordinates or size.");
            var result=new Dictionary<long,BiomePaintCell>();
            foreach(var c in cells){
                if(c==null||Math.Abs((long)c.x)>1024||Math.Abs((long)c.z)>1024||Array.IndexOf(Names,c.biome)<0)throw new InvalidDataException("Invalid painted biome cell.");
                long key=Key(c.x,c.z);if(result.ContainsKey(key))throw new InvalidDataException("Duplicate painted biome cell.");result.Add(key,c);
            }
            return result;
        }
        public static BiomePaintPlan Parse(string json){var p=JsonConvert.DeserializeObject<BiomePaintPlan>(json);if(p==null)throw new InvalidDataException("Empty biome paint file.");p.Validate();return p;}
    }
}
