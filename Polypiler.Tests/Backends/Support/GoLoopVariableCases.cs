using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Closures that capture the counters of JavaScript's <c>for (let …)</c>, each pass of which has its own, for the
/// Go backend (#3729). The Go layer has no node, so the values of node v22.24.0 are recorded.
/// </summary>
internal static class GoLoopVariableCases {

  /// <summary>The source: an ES module.</summary>
  public const string Source = """
    function all(fs) { let t = 0; for (const f of fs) t = (t * 7 + f()) | 0; return t; }
    export function one(n) { const fs = []; for (let i = 0; i < (n | 0); i++) fs.push(() => i * 2); return all(fs); }
    export function beside(n) { const fs = []; for (let i = 0, j = 10; i < (n | 0); i++) fs.push(() => i * 100 + j); return all(fs); }
    export function both(n) { const fs = []; for (let i = 0, j = 10; i < (n | 0); i++, j--) fs.push(() => i * 100 + j); return all(fs); }
    export function second(n) { const fs = []; for (let i = 0, j = 10; i < (n | 0); i++, j -= 2) fs.push(() => j); return all(fs); }
    export function skipped(n) { const fs = []; for (let i = 0, j = 1; i < (n | 0); i++, j *= 3) { if ((i & 1) === 1) continue; fs.push(() => i + j); } return all(fs); }
    export function nested(n) { const fs = []; for (let i = 0; i < (n | 0); i++) for (let j = i; j < 3; j++) fs.push(() => i * 10 + j); return all(fs); }
    export function chosen(n) { const fs = []; const m = n | 0; for (let i = 0, j = 5; m > 2 ? i < m : i < 2; i++, j++) { if (i > 6) break; fs.push(() => i - j * 2); } return all(fs); }
    export function shared(n) { const fs = []; for (var i = 0; i < (n | 0); i++) fs.push(() => i + 1); return all(fs); }
    """;

  /// <summary>The names of the functions, each called with 0, 1, 3 and 8.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. new[] { "one", "beside", "both", "second", "skipped", "nested", "chosen", "shared" }.SelectMany(name => new[] { 0, 1, 3, 8 }.Select(n => new PrototypeCall(name, [n])))];

  /// <summary>What node v22.24.0 gives for each call.</summary>
  public static IReadOnlyList<double> Expected { get; } = [
    0, 0, 18, 320264,
    0, 10, 1470, 25621200,
    0, 10, 1461, 25461068,
    0, 10, 552, 9287736,
    0, 1, 18, 2212,
    0, 9, 3732, 3732,
    -81, -81, -579, -1395445,
    0, 2, 228, 8647200
  ];

}
