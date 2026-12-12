// Stand-ins for the alias fixtures of #82, which do not exist yet: one function per alias situation a
// clobber walk meets, after the rule list of #82 (same site with known offsets, distinct sites, element types).
namespace Polypiler.Fixtures.Spike;

public static class AliasCases {

  private static int _total;
  private static int _count;

  // Same allocation, disjoint constant offsets: the store to [1] does not clobber the load of [0].
  public static int DisjointOffsets() {
    int[] data = new int[4];
    data[0] = 7;
    data[1] = 9;
    return data[0];
  }

  // Same allocation, same offset: must alias, the store is the clobber and forwards.
  public static int SameOffset() {
    int[] data = new int[4];
    data[2] = 5;
    int read = data[2];
    return read + 1;
  }

  // Two allocations of one element type: distinct sites, neither store clobbers the other's load.
  public static int DistinctSites() {
    int[] left = new int[3];
    int[] right = new int[3];
    left[0] = 1;
    right[0] = 2;
    return left[0] + right[0];
  }

  // Two parameters of one element type: may alias, the second store clobbers.
  public static int MayAliasParameters(int[] left, int[] right) {
    left[0] = 1;
    right[0] = 2;
    return left[0];
  }

  // Different element types never alias: the byte store does not clobber the int load.
  public static int DifferentTypes(int[] words, byte[] bytes) {
    words[0] = 3;
    bytes[0] = 4;
    return words[0];
  }

  // A global written between: globals and elements are different partitions.
  public static int GlobalBetween(int[] data) {
    data[0] = 8;
    _total = 1;
    _count = _total + 1;
    return data[0] + _count;
  }

  // A loop storing to one array and reading another of the same type: the loop phi merges the store.
  public static int LoopOverTwo(int[] source, int[] target) {
    int sum = 0;
    for (int i = 0; i < source.Length; ++i) {
      target[i] = i;
      sum += source[i];
    }
    return sum;
  }

  // A loop over one local allocation: stores to [i], the load of [0] after the loop sees the phi.
  public static int LoopThenRead() {
    int[] data = new int[8];
    data[0] = 42;
    for (int i = 1; i < 8; ++i)
      data[i] = i;
    return data[0];
  }

  // A branch storing on one side: the load after the join has two reaching definitions.
  public static int BranchStore(int[] data, bool flag) {
    data[0] = 1;
    if (flag)
      data[0] = 2;
    return data[0];
  }

  // A console line between a store and a load: an event, but no clobber of program memory.
  public static int EventBetween(int[] data) {
    data[0] = 6;
    System.Console.WriteLine("between");
    return data[0];
  }

  // A long run of stores to other offsets of one allocation before the load: the walk passes all of them.
  public static int LongRun() {
    int[] data = new int[16];
    data[0] = 1;
    data[1] = 2; data[2] = 3; data[3] = 4; data[4] = 5; data[5] = 6; data[6] = 7; data[7] = 8;
    data[8] = 9; data[9] = 10; data[10] = 11; data[11] = 12; data[12] = 13; data[13] = 14; data[14] = 15;
    return data[0];
  }
}
