// Structural control flow for the reference interpreter (#119): a diamond, a select, a switch on the
// smallest and largest u8, a recursion that switches on a two-bit state, a swap loop and a counted loop.
// Structural.ll is the same functions written by hand as LLVM IR in SSA form, with phis; what lli prints
// running it is Structural.expected.json, against which the interpreter's run of this file is compared.
// Written for this repository.
namespace Polypiler.Fixtures.IR.Interp;

public static class Structural {

  public static uint Pick(bool c, uint a, uint b) {
    uint r;
    if (c)
      r = a;
    else
      r = b;
    return r;
  }

  public static uint Select(bool c, uint a, uint b) => c ? a : b;

  public static int Switch(byte b) {
    switch (b) {
      case 0:
        return 1;
      case 7:
        return 2;
      case 255:
        return 3;
      default:
        return 4;
    }
  }

  public static uint Count(uint n) {
    if (n == 0)
      return 0;
    switch (n & 3) {
      case 0:
        return 3 + Count(n - 1);
      case 1:
        return 1 + Count(n - 1);
      case 2:
        return 2 + Count(n - 1);
      default:
        return 5 + Count(n - 1);
    }
  }

  public static int Swap(int rounds) {
    int x = 1, y = 2;
    for (int i = 0; i < rounds; i++) {
      int t = x;
      x = y;
      y = t;
    }
    return x;
  }

  public static uint Outer(bool c) => Pick(c, 10, 20) + Select(!c, 1, 2);

  public static long Loop(long n) {
    long s = 0;
    long i = 0;
    while (i < n) {
      s += i * i;
      i++;
    }
    return s;
  }

}
