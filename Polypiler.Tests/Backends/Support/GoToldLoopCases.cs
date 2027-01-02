using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>Checked loops whose body changes the list they go over (#4956), in C# the C# compiler builds as well, whose results are the expected ones.</summary>
internal static class GoToldLoopCases {

  /// <summary>Every method takes the element behind which the change is made, which may be in no pass.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;
    public class Held { public List<int> A = new List<int> { 1, 2, 3 }; public List<int> B = new List<int>(); public int Run(int n) { var s = 0; try { foreach (var x in A) { s = s * 10 + x; if (x == n) B.Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + A.Count; } }
    public static class Told {
      private static List<int> _all = new List<int>();
      private static int Of(List<int> l) { var s = l.Count; foreach (var x in l) s = unchecked(s * 7 + x); return s; }
      private static int Change(List<int> l, int n, int kind, int at) {
        var s = 0;
        try {
          foreach (var x in l) {
            s = s * 10 + x;
            if (x != n) continue;
            switch (kind) {
              case 0: l.Add(x); break;
              case 1: l.Insert(at, 5); break;
              case 2: l.RemoveAt(at); break;
              case 3: l.Clear(); break;
              case 4: l[at] = 9; break;
              case 5: l[at] += x; break;
              case 6: l[at]++; break;
              case 7: l.Add(7); l.Add(8); break;
              case 8: l.RemoveAt(0); break;
              default: l.RemoveAt(l.Count - 1); break;
            }
          }
        } catch (InvalidOperationException) { s = -1 - s; } catch (ArgumentOutOfRangeException) { s = -1000 - s; }
        return unchecked(s * 1000 + Of(l));
      }
      public static int Kinds(int n) { var s = 0; for (var kind = 0; kind < 10; ++kind) for (var at = 0; at < 4; ++at) { var l = new List<int> { 1, 3, 2 }; s = unchecked(s * 31 + Change(l, n, kind, at)); } return s; }
      public static int Free(int n) { var l = new List<int> { 1, 2, 3 }; var s = 0; foreach (var x in l) { s += x; if (x == n) l.Add(9); } return s; }
      private static int Two(List<int> l, List<int> r, int n) { var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == n) r.Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int Names(int n) { var l = new List<int> { 1, 2, 3 }; var r = new List<int> { 4 }; return Two(l, r, n) * 7 + Two(l, l, n) + r.Count; }
      public static int Fields(int n) { var h = new Held(); var s = h.Run(n); h.B = h.A; return s * 3 + h.Run(n); }
      public static int Global(int n) { _all = new List<int> { 1, 2, 3 }; var l = _all; var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == n) _all.Insert(0, x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int Renewed(int n) { var l = new List<int> { 1, 2, 3 }; var k = l; var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == 1) l = new List<int> { 4 }; if (x == n) l.Add(x); if (x == n - 2) k.Add(8); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count * 10 + k.Count; }
      private static void Put(ref List<int> l) { l = new List<int> { 6, 7 }; }
      private static int Given(List<int> l, int n) { var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == 2) Put(ref l); if (x == n) l.Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int ByReference(int n) { var l = new List<int> { 1, 2, 3 }; return Given(l, n) * 10 + l.Count; }
      public static int Nested(int n) { var l = new List<int> { 1, 2, 3 }; var q = new List<int> { 3, 1 }; if (n > 4) q = l; var s = 0; try { foreach (var x in l) { foreach (var y in q) { s = unchecked(s * 3 + x * y); if (x + y == n) q.Add(y); } if (x == n) l.Add(5); } } catch (InvalidOperationException) { s = -s; } return unchecked(s * 100 + l.Count * 10 + q.Count); }
      private static int Filled(int[] a, int n) { var l = new List<int> { 1, 2, 3 }; var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == n) foreach (var y in a) l.Add(y); if (x == n + 1) for (var i = 0; i < a.Length; i++) l.Add(a[i]); } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int Nothing(int n) => Filled(new int[0], n) * 31 + Filled(new int[] { 4, 5 }, n);
      public static int Outside(int n) { var l = new List<int> { 1, 2, 3 }; var s = 0; try { foreach (var x in l) { s = s * 10 + x; try { l[n + x] = 4; s += 5; } catch (ArgumentOutOfRangeException) { s += 7; } } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int Leaves(int n) { var l = new List<int> { 1, 2, 3 }; var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == n) l.Add(x); if (x == 2) break; if (x == n + 2) { l.Add(3); return s + l.Count; } } } catch (InvalidOperationException) { s = -s; } return s * 10 + l.Count; }
      public static int Captured(int n) { var l = new List<int> { 1, 2, 3 }; var fs = new List<Func<int>>(); var s = 0; try { foreach (var x in l) { fs.Add(() => x * 2); if (x == n) l.Insert(0, x); } } catch (InvalidOperationException) { s = 1; } foreach (var f in fs) s = s * 10 + f(); return s * 10 + l.Count; }
      public static string Texts(int n) { var l = new List<string> { "a", "bb", "ccc" }; var s = ""; try { foreach (var x in l) { s += x; if (x.Length == n) l.Add(x + "y"); } } catch (InvalidOperationException) { s += "!"; } return s + l[l.Count - 1]; }
    }
    """;

  /// <summary>The change in no pass, in the first, in one between, in the last.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Kinds", "Free", "Names", "Fields", "Global", "Renewed", "ByReference", "Nested", "Nothing", "Outside", "Leaves", "Captured", "Texts" }.SelectMany(method => new[] { 0, 1, 2, 3, 4, 5 }.Select(number => new PrototypeCall(method, [number])))
  ];

}
