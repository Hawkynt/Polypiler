// ref, out and in parameters of static methods (#1997 step 2, ADR 0013): a parameter passed by
// reference names the caller's local, array element, field of an object or static field, and two
// references to one place see each other's writes. Written for this repository.
namespace Polypiler.Fixtures.Prototype.References;

public sealed class Cell {

  public int Value;

}

public static class StorageReferences {

  private static int _total;

  private static void Inc(ref int x) => x++;

  private static void AddBoth(ref int a, ref int b) {
    a += 10;
    b += 100;
  }

  private static bool Halve(int value, out int half) {
    half = value / 2;
    return value % 2 == 0;
  }

  private static int Peek(in int value) => value * 3;

  private static void IncTwice(ref int x) {
    Inc(ref x);
    Inc(ref x);
  }

  // 2: a local passed by ref and incremented once.
  public static int Local(int start) {
    var local = start;
    Inc(ref local);
    return local;
  }

  // The element at the index, incremented through the reference; the others unchanged.
  public static int Element(int index) {
    var values = new int[] { 5, 6, 7 };
    Inc(ref values[index]);
    return values[0] * 10000 + values[1] * 100 + values[2];
  }

  // A field of an object, incremented through the reference.
  public static int Field(int start) {
    var cell = new Cell { Value = start };
    Inc(ref cell.Value);
    return cell.Value;
  }

  // A static field, incremented through the reference, twice through a reference passed on.
  public static int Static(int start) {
    _total = start;
    Inc(ref _total);
    IncTwice(ref _total);
    return _total;
  }

  // Two references to one place: each sees the other's write, start + 110.
  public static int Aliased(int start) {
    var local = start;
    AddBoth(ref local, ref local);
    return local;
  }

  // out: the half and whether it was exact, out var, out of an element and a discard.
  public static int Out(int value) {
    var even = Halve(value, out var half);
    var halves = new int[2];
    Halve(value + 1, out halves[1]);
    Halve(value, out _);
    return half * 10000 + halves[1] * 10 + (even ? 1 : 0);
  }

  // in: a variable and a value.
  public static int In(int value) {
    var local = value;
    return Peek(in local) + Peek(value + 1);
  }

  // A reference that traps where it is bound: the index outside the array, before the call.
  public static int Outside(int index) {
    var values = new int[2];
    Inc(ref values[index]);
    return values[0] + values[1];
  }

}
