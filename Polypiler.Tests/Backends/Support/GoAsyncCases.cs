using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Async functions for the Go backend (#3725) beside the fixture <c>Pipeline.cs</c>: awaits in conditions, loops,
/// arguments and indexes, recursion, results of every kind, faults in nested scopes, and the arguments of a
/// <c>Task.WhenAll</c>, which trap, or change a variable, behind a call that faults or behind one that does not.
/// </summary>
internal static class GoAsyncCases {

  /// <summary>The source: C# the C# compiler builds as well, whose awaited results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Threading.Tasks;

    public static class Staged {
      private static int _count;

      private static async Task<int> Plus(int a, int b) { await Task.CompletedTask; return a + b; }
      private static async Task<int> Checked(int v) { await Task.CompletedTask; if (v < 0) throw new InvalidOperationException("negative " + v); return v; }
      private static async Task Guard(int v) { if (v > 9) throw new InvalidOperationException("large " + v); await Task.CompletedTask; }
      private static async Task Count(int by) { await Task.CompletedTask; _count += by; }
      private static async Task<string> Text(int v) { await Task.CompletedTask; return "<" + v + ">"; }
      private static async Task<bool> Even(int v) { await Task.CompletedTask; return v % 2 == 0; }
      private static async Task<byte[]> Bytes(int n) { await Task.CompletedTask; var b = new byte[n]; for (var i = 0; i < n; ++i) b[i] = (byte)(i * 77); return b; }
      private static async ValueTask<long> Wide(int v) { await Task.CompletedTask; return (long)v << 33; }

      public static async Task<int> Factorial(int n) => n < 2 ? 1 : n * await Factorial(n - 1);

      public static async Task<int> Looped(int n) {
        var i = 0;
        var odd = 0;
        while (await Plus(i, 1) <= n) { if (!await Even(i) || i == 4) odd += i; else await Task.CompletedTask; ++i; }
        do { --i; } while (i > 0 && await Even(i + 1));
        for (var k = 0; k < n; k = await Plus(k, 2)) odd = odd * 3 + await Plus(await Plus(k, i), odd);
        return odd;
      }

      public static async Task<string> Texts(int n) => await Text(n) + await Task.FromResult("|") + (await Text(n + 1)).Length;
      public static async Task<int> Indexed(int n) { var b = await Bytes(n); return b[await Plus(n, -1)] * 1000 + (await Bytes(n))[1] + b.Length; }
      public static async Task<long> Wides(int n) => await Wide(n) + await Wide(1);
      public static async Task<int> Counted(int n) { _count = 0; await Count(n); await Count(_count + 1); return _count; }
      public static async Task Nothing(int n) { await Count(n); await Task.CompletedTask; }

      public static async Task<int> Faulted(int n) => await Checked(n) + 1;

      public static async Task<string> Nested(int n) {
        var trace = "";
        try {
          try {
            await Guard(n);
            trace += "a" + await Checked(5 - n);
          } finally {
            trace += "f" + await Plus(n, 1);
          }
        } catch (InvalidOperationException e) when (e.Message.Length > 10) {
          trace += "long";
        } catch (InvalidOperationException e) {
          trace += e.Message;
        }

        return trace;
      }

      public static async Task<string> All(int a, int b) {
        try {
          var both = await Task.WhenAll(Checked(a), Checked(b), Plus(a, b));
          return both.Length + ":" + both[0] + "," + both[1] + "," + both[2];
        } catch (InvalidOperationException e) {
          return e.Message;
        }
      }

      public static async Task<string> AllGuards(int a, int b) {
        try {
          await Task.WhenAll(Guard(a), Guard(b));
          return "passed";
        } catch (InvalidOperationException e) {
          return e.Message;
        }
      }

      // .NET evaluates the arguments of the second call though the first has faulted, and throws what they throw.
      public static async Task<string> Trapping(int index, int v) {
        var a = new[] { 1, 2, 3 };
        try {
          var both = await Task.WhenAll(Checked(v), Plus(a[index], v));
          return "" + (both[0] * 100 + both[1]);
        } catch (IndexOutOfRangeException) {
          return "index";
        } catch (InvalidOperationException e) {
          return e.Message;
        }
      }

      public static async Task<string> TrappingGuards(int index, int v) {
        var a = new[] { 1, 20, 3 };
        try {
          await Task.WhenAll(Guard(v), Guard(a[index]));
          return "passed";
        } catch (IndexOutOfRangeException) {
          return "index";
        } catch (InvalidOperationException e) {
          return e.Message;
        }
      }

      // The second call takes the variable as the first argument left it, and it stays changed when the first call faults.
      public static async Task<string> Stepped(int v) {
        var n = v;
        try {
          var all = await Task.WhenAll(Checked(n), Plus(n, n++), Plus(n, 2));
          return all[0] + "," + all[1] + "," + all[2] + "," + n;
        } catch (InvalidOperationException e) {
          return e.Message + "," + n;
        }
      }

      // Awaited in the condition of a loop, and only where the left operand asks for it.
      public static async Task<string> Conditions(int limit) {
        var a = new[] { 4, 3, 2, -6, 1 };
        var i = 0;
        try {
          while (limit > 0 && (await Task.WhenAll(Checked(a[i]), Checked(a[i + 1])))[1] < limit) ++i;
          return "stopped " + i;
        } catch (IndexOutOfRangeException) {
          return "index " + i;
        } catch (InvalidOperationException e) {
          return e.Message + " " + i;
        }
      }

      public static async Task<int> Behind(int v) { var a = new[] { 7, v }; return a[1] * 10 + (await Task.WhenAll(Checked(v), Plus(a[0], a[1])))[1]; }
    }
    """;

  /// <summary>The calls: every public method with the values that take each of its ways.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. Of("Factorial", 0, 1, 6), .. Of("Looped", 0, 1, 7), .. Of("Texts", 9, -100), .. Of("Indexed", 2, 5), .. Of("Wides", 3), .. Of("Counted", 4), .. Of("Nothing", 1),
    .. Of("Faulted", 1, -1), .. Of("Nested", 0, 9, 10, 1000), .. Of("Stepped", 3, -3), .. Of("Behind", 4, -4), .. Of("Conditions", 0, 3, 9),
    .. Of("All", [1, 2], [-1, 2], [1, -2], [-1, -2]), .. Of("AllGuards", [1, 2], [10, 2], [1, 11], [10, 11]),
    .. Of("Trapping", [2, 5], [3, 5], [2, -5], [3, -5], [-1, -5]), .. Of("TrappingGuards", [0, 5], [1, 5], [1, 50], [3, 50], [3, 5])
  ];

  private static IEnumerable<PrototypeCall> Of(string method, params int[] arguments) => arguments.Select(argument => new PrototypeCall(method, [argument]));

  private static IEnumerable<PrototypeCall> Of(string method, params int[][] arguments) => arguments.Select(pair => new PrototypeCall(method, [.. pair.Cast<object>()]));

}
