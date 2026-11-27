namespace ForestRewrite {
 internal static class PerformancePolicy {
  internal static bool KeepDecoration(int x,int z,uint piece) {
   uint hash=unchecked((uint)x*73856093u ^ (uint)z*19349663u ^ piece*83492791u);
   hash^=hash>>16;hash=unchecked(hash*2246822519u);hash^=hash>>13;
   return (hash&3)!=0;
  }
 }
}
