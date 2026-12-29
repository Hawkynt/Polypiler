using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of arrays whose rows are given on every path (#4343): in both branches of an <c>if</c>, by a loop
/// that runs down, behind a count that is a field, as rows that are such arrays themselves. The module
/// computes what the C# compiler's build of the same source does; where one path misses a row, the import
/// refuses the creation by name.
/// </summary>
[TestFixture]
public sealed class CSharpRowPathTests {

  private const string Sum = " var s = a.Length * 1000; foreach (var row in a) { s = s * 3 + row.Length; foreach (var v in row) s = s * 31 + v; } return s;";
  private const string DeepSum = " var s = a.Length * 1000; foreach (var rows in a) foreach (var row in rows) { s = s * 3 + row.Length; foreach (var v in row) s = s * 31 + v; } return s;";

  private static string Snippet(string members, string types = "") => $"using System; using System.Collections.Generic;\n{types} public static class Snippet {{ {members} }}";

  private static void AgreesWithDotNet(string members, string types, params object[] arguments) {
    var source = Snippet(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }
  }

  private static void IsRefused(string members, string types = "") {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members, types));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Has.Some.Matches<(string Code, string Message)>(found => found.Code == CSharpFrontend.Unsupported && found.Message.Contains("an array of arrays without its rows, which .NET fills with null")));
  }

  /// <summary>Test design 1 and 2: the loops and the stores that give all rows.</summary>
  [TestCase("var a = new int[n][]; for (var i = 0; n > i; i++) a[i] = [i];")]
  [TestCase("var a = new int[n + 1][]; for (var i = 0; i <= n; ++i) a[i] = [i];")]
  [TestCase("var a = new int[1 + n][]; for (var i = 0; n >= i; ++i) a[i] = [i];")]
  [TestCase("var a = new int[4][]; for (var i = 0; i <= 3; ++i) a[i] = [i, n];")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i >= 0; --i) a[i] = [i, n];")]
  [TestCase("var a = new int[n][]; for (var i = a.Length - 1; 0 <= i; i--) a[i] = [i, n];")]
  [TestCase("var a = new int[3][]; for (var i = 2; i > -1; --i) a[i] = [i, n];")]
  [TestCase("var a = new int[3][]; for (var i = 2; -1 < i; --i) a[i] = [i, n];")]
  [TestCase("int i; var a = new int[n][]; for (i = 0; i < n; ++i) a[i] = [i]; ")]
  [TestCase("var a = new int[n][]; for (int i = 0, k = 7; i < n; ++i, k += 3) a[i] = [k];")]
  [TestCase("var a = new int[n][]; var k = 0; for (var i = 0; i < n; k += i, ++i) a[i] = [k];")]
  [TestCase("var a = new int[4][]; for (var i = 0; i < 3; ++i) a[i] = [i]; a[3] = [a[2][0], n];")]
  [TestCase("var a = new int[4][]; a[3] = [n]; for (var i = 0; i < 3; ++i) a[i] = [a[3][0]];")]
  [TestCase("var a = new int[4][]; a[2] = [n]; a[0] = a[2]; a[3] = [a[0][0]]; a[1] = [1];")]
  [TestCase("var a = new int[3][]; for (var i = 1; i < 3; ++i) a[i] = [i]; a[0] = [n, a[1][0]];")]
  [TestCase("var a = new int[4][]; a[0] = a[1] = a[2] = a[3] = [n]; a[2][0]++;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { var r = a[i] = new int[3]; r[1] = i; a[i][2] = n; }")]
  [TestCase("var a = new int[n][]; var b = new int[n][]; int[] last = [5]; for (var i = 0; i < n; ++i) last = a[i] = b[i] = [i, last.Length]; if (n > 1) b[1][0] = 77;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i % 2 == 0) a[i] = [i]; else a[i] = [n, i]; a[i][0]++; }")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) if (i > 2) { a[i] = [i]; } else { a[i] = i > 0 ? a[i - 1] : [4]; continue; }")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 1) { a[i] = [8]; continue; } a[i] = [i, 3]; }")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 3) throw new InvalidOperationException(\"x\"); else if (i == 4) return 1; a[i] = [i, 3]; }")]
  [TestCase("var a = new int[2][]; if (n > 1) { a[0] = [n]; a[1] = [1]; } else { a[1] = [n, 2]; a[0] = [a[1][1]]; }")]
  [TestCase("var a = new int[2][]; if (n > 1) return n; a[0] = [n]; a[1] = [n, n];")]
  [TestCase("var a = new int[2][]; a[0] = [n]; if (n > 1) for (var i = 0; i < 2; ++i) a[i] = [i]; else a[1] = [3];")]
  [TestCase("var a = new int[n][]; { for (var i = 0; i < n; ++i) { { a[i] = [i]; } } }")]
  [TestCase("ReadOnlySpan<int> x = [1, 2, 3]; var a = new int[x.Length][]; for (var i = 0; i < x.Length; ++i) a[i] = [x[i], n];")]
  [TestCase("var a = new int[n][]; int G(int i) => a[i][0] + 1; for (var i = 0; i < n; ++i) a[i] = [i]; if (n > 1) a[0][0] = G(1);")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = new int[2]; foreach (var j in a[i]) { if (j > 9) break; a[i][1] += i; } }")]
  [TestCase("var a = new int[3][]; for (var i = a.Length - 1; i >= 0; --i) a[i] = [i, n];")]
  [TestCase("var a = new int[2][]; { a[0] = [n]; a[1] = [1]; ++n; }")]
  [TestCase("var a = new int[4][]; if (n > 1) { a[0] = [n]; a[2] = [1]; a[3] = [2]; } else { a[2] = [3]; a[1] = [4]; a[3] = [n]; } a[0] = [a[2][0]]; a[1] = [a[3][0]];")]
  [TestCase("var x = \"abc\" + n; var a = new int[x.Length * 2][]; for (var i = 0; i < x.Length * 2; ++i) a[i] = [i];")]
  [TestCase("Span<int> x = stackalloc int[4]; var a = new int[x.Length][]; for (var i = 0; i < x.Length; ++i) a[i] = [x[i]];")]
  public void RowsGivenOnEveryPath(string rows)
    => AgreesWithDotNet($"public static int F(int n) {{ {rows}{Sum} }}", "", 0, 1, 2, 5, -1);

  /// <summary>Test design 2: a <c>return</c> leaves the only name of an array behind whose missing rows nothing has read.</summary>
  [TestCase("var a = new int[n][]; return a.Length;")]
  [TestCase("var a = new int[3][]; a[0] = [1]; a[1] = [n]; return a[1][0];")]
  [TestCase("var a = new int[2][]; a[1] = [n]; a[0] = [1]; return a[1][0];")]
  [TestCase("var a = new int[3][]; for (var i = 0; i < 2; ++i) a[i] = [n]; return a[1][0];")]
  public void AnArrayLeftBeforeItsLastRow(string body)
    => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", "", 0, 1, 3, -1);

  /// <summary>Test design 3: a variable declared before, given its array in the same block or below it.</summary>
  [TestCase("int[][] a; a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = [i];")]
  [TestCase("int[][] a; if (n > 1) { a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = [i]; } else a = [[n]];")]
  [TestCase("int[][] a = [[1]]; for (var k = 0; k < n; ++k) { a = new int[k + 1][]; for (var i = 0; i < k + 1; ++i) { a[i] = [i, k]; if (i > 5) return 3; } }")]
  public void AVariableGivenItsArrayLater(string rows)
    => AgreesWithDotNet($"public static int F(int n) {{ {rows}{Sum} }}", "", 0, 1, 2, 5);

  /// <summary>Test design 3: rows that are such arrays themselves, two and three levels down.</summary>
  [TestCase("var a = new int[n][][]; for (var i = 0; i < n; ++i) { a[i] = new int[2][]; for (var j = 0; j < 2; ++j) a[i][j] = [i, j]; }")]
  [TestCase("var a = new int[2][][]; a[0] = new int[n][]; for (var j = 0; j < n; ++j) a[0][j] = [j]; a[1] = new int[1][]; a[1][0] = a[0].Length > 0 ? a[0][0] : [n];")]
  [TestCase("var a = new int[n][][]; for (var i = 0; i < n; ++i) { a[i] = new int[i + 1][]; for (var j = 0; j <= i; ++j) a[i][j] = [i, i > 0 ? a[i - 1][0][0] : j]; }")]
  [TestCase("var a = new int[n][][]; for (var i = 0; i < n; ++i) { a[i] = new int[2][]; a[i][0] = [i]; a[i][1] = [a[i][0][0] + a.Length]; }")]
  public void RowsOfRows(string rows)
    => AgreesWithDotNet($"public static int F(int n) {{ {rows}{DeepSum} }}", "", 0, 1, 2, 4);

  /// <summary>Test design 3: a row three levels down.</summary>
  [Test]
  public void RowsOfRowsOfRows()
    => AgreesWithDotNet("public static int F(int n) { var a = new int[n][][][]; for (var i = 0; i < n; ++i) { a[i] = new int[2][][]; for (var j = 0; j < 2; ++j) { a[i][j] = new int[n][]; for (var k = 0; k < n; ++k) a[i][j][k] = [i, j, k]; } } return n == 0 ? 0 : a[n - 1][1][0][1] * 100 + a[0][0][n - 1][2]; }", "", 0, 1, 3);

  /// <summary>Test design 4: counts that are members, which nothing writes behind the constructor.</summary>
  [TestCase("private readonly int _n; public State(int n) { this._n = n; }", "this._n", "_n")]
  [TestCase("private int _n; public State(int n) { this._n = n + 1; }", "this._n", "this._n")]
  [TestCase("private int _n { get; } public State(int n) { _n = n; }", "_n", "this._n")]
  [TestCase("public int N { get; init; } private static readonly int K = 2; public State(int n) { this.N = n; }", "this.N + K", "(this.N) + State.K")]
  [TestCase("private int N { get; set; } public State(int n) { this.N = n; }", "this.N * 2", "this.N * 2")]
  public void ACountInAMember(string members, string count, string bound)
    => AgreesWithDotNet("public static int F(int n) => new State(n).Get();",
      $"public sealed class State {{ {members} private int Other(int i) => i * 2; public int Get() {{ var a = new int[{count}][]; for (var i = 0; i < {bound}; ++i) a[i] = [i, this.Other(i)];{Sum} }} }}", 0, 1, 4);

  /// <summary>Test design 4: a count in an object or a <c>readonly</c> struct something else gives.</summary>
  [TestCase("public sealed class Options { public int Channels { get; init; } }", "new Options { Channels = n }")]
  [TestCase("public readonly struct Options { public int Channels { get; init; } }", "new Options { Channels = n }")]
  [TestCase("public readonly record struct Options(int Channels);", "new Options(n)")]
  [TestCase("public sealed record Options(int Channels);", "new Options(n)")]
  public void ACountInAnotherObject(string types, string made)
    => AgreesWithDotNet($"public static int F(int n) => G({made});" + $"private static int G(Options o) {{ var a = new int[o.Channels][]; for (var i = 0; i < o.Channels; ++i) a[i] = [i];{Sum} }}",
      types, 0, 1, 4);

  /// <summary>Test design 5: a count in an object whose member, or in a struct whose value, something may write.</summary>
  [TestCase("public sealed class Options { public int Channels { get; set; } }")]
  [TestCase("public struct Options { public int Channels; }")]
  public void ACountInAChangingObject_IsRefused(string types)
    => IsRefused("public static int F(Options o) { var a = new int[o.Channels][]; for (var i = 0; i < o.Channels; ++i) { a[i] = [i]; o.Channels = 1; } return 1; }", types);

  /// <summary>Test design 3: a field or an auto-property given in the constructor.</summary>
  [TestCase("private readonly int[][] _b; private readonly int _n; public State(int n) { this._n = n + 2; this._b = new int[this._n][]; for (var i = 0; i < this._n; ++i) this._b[i] = [n, i]; }")]
  [TestCase("private readonly int[][] _b, _c; public State(int n) { this._b = new int[n + 2][]; this._c = new int[n + 2][]; for (var i = 0; i < n + 2; ++i) { var b = this._b[i] = [n, i]; var c = this._c[i] = b; c[0] += 3; } }")]
  [TestCase("private int[][] _b { get; } public int Width { get; private set; } public State(int n) { this._b = new int[2][]; for (var i = 0; i < 2; ++i) { this.Width = i + n; this._b[i] = [n, this.Width]; } }")]
  [TestCase("private int[][] _b { get; } = new int[2][]; public State(int n) { for (var i = 0; i < 2; ++i) this._b[i] = [n, i]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; private int _k; public State(int n) { this._k = n; for (var i = 0; i < 2; ++i) this._b[i] = this.Made(i); } private int[] Made(int i) { if (i > 7) return [0, 0]; return [this._k, this.Twice]; } private int Twice => this._k * 2;")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { var o = new Pair { X = n }; for (var i = 0; i < 2; ++i) this._b[i] = [o.X, this.Down(n)]; } private int Down(int k) => k > 0 ? this.Down(k - 1) + 2 : 0; private sealed class Pair { public int X { get; set; } }")]
  [TestCase("private int[][] _b { get; } = new int[2][]; private int[][][] _d { get; } = new int[2][][]; public State(int n) { for (var i = 0; i < 2; ++i) { this._d[i] = new int[2][]; this._d[i][0] = [n]; this._d[i][1] = this._b[i] = [i, n]; } }")]
  [TestCase("private readonly int[][] _b; public State(int n) { if (n > 1) { this._b = new int[2][]; this._b[0] = [n, 1]; this._b[1] = [2, n]; } else this._b = [[1, 1], [2, 2]]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; private readonly int[][][] _d = new int[2][][]; public State(int n) { for (var i = 0; i < 2; ++i) { this._d[i] = new int[3][]; for (var j = 2; j >= 0; --j) this._d[i][j] = [n, i * j]; this._b[i] = this._d[i][1]; } }")]
  public void AMemberGivenInTheConstructor(string members)
    => AgreesWithDotNet("public static int F(int n) { var s = new State(n); s.Add(1); return s.Get(0) * 100 + s.Get(1); }",
      $"public sealed class State {{ {members} public void Add(int i) => this._b[i][0] += 5; public int Get(int i) => this._b[i][0] * 10 + this._b[i][1]; }}", 0, 1, 2);

  /// <summary>Test design 2 and 5: each demand of the specification broken once in a method.</summary>
  [TestCase("var a = new int[n][]; for (var i = 0; n >= i; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n + 1][]; for (var i = 0; i <= n - 1; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n + 2][]; for (var i = 0; i <= n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i >= 1; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i > 0; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n - 2; i >= 0; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n; i >= 0; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 1; i >= 0; --i) a[i] = [1]; return a[2].Length;")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i >= 0; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i >= 0; --i) a[i] = a[i + 1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n - 1; i >= 0; --i) a[i] = i > 0 ? a[i - 1] : [1]; return 1;")]
  [TestCase("var a = new int[4][]; for (var i = 1; i < 4; ++i) a[i] = a[i - 1]; a[0] = [1]; return 1;")]
  [TestCase("var a = new int[4][]; for (var i = 2; i < 4; ++i) a[i] = [1]; a[0] = [1]; return a[1][0];")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) if (i != 2) a[i] = [1]; else a[0] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (a[i] == null) a[i] = [1]; else a[i] = [2]; } return 1;")]
  [TestCase("var a = new int[2][]; if (n > 1) { a[0] = [n]; a[1] = [1]; } else a[1] = [n]; return a[0][0];")]
  [TestCase("var a = new int[2][]; if (n > 1) { a[0] = [n]; a[1] = [1]; } else { a[0] = a[1]; a[1] = [n]; } return a[0][0];")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 1) { if (n > 2) break; } a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { switch (i) { case 1: continue; } a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (int i = 0, k = 0; i < n; ++i, i += k) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (int i = 0, k = 0; i < n; ++i, k += a[n - 1].Length) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (int i = 0, k = a[0].Length; i < n; ++i) a[i] = [k]; return 1;")]
  [TestCase("var a = new int[n][]; for (int i = 0, k = 0; k < n; ++k) a[i] = [1]; return 1;")]
  [TestCase("int i; var a = new int[n][]; void G() => ++i; for (i = 0; i < n; ++i) { a[i] = [1]; G(); } return 1;")]
  [TestCase("var a = new int[n][]; void G() => H(); void H() { a[0][0] = 1; } for (var i = 0; i < n; ++i) { G(); a[i] = [1]; } return 1;")]
  [TestCase("int[][] a; Func<int> f = () => 1; a = new int[n][]; if (n == 7) f = () => a[0].Length; for (var i = 0; i < n; ++i) a[i] = [f()]; return 1;")]
  [TestCase("int[][] a = [[1]]; try { a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = new int[2 - i]; } catch (OverflowException) { } return a[0].Length;")]
  [TestCase("int[][] a = [[1]]; for (var k = 0; k < 2; ++k) { a = new int[2][]; a[0] = [1]; if (n == k) continue; a[1] = [2]; } return a[1][0];")]
  [TestCase("int[][] a = [[1]]; for (var k = 0; k < 2; ++k) { a = new int[2][]; a[0] = [1]; if (n == k) break; a[1] = [2]; } return a[1][0];")]
  [TestCase("int[][] a = [[1]]; for (var k = 0; k < 2; ++k) { a = new int[2][]; a[0] = [1]; while (n == k) { if (n > 0) goto end; } a[1] = [2]; } end: return a[1][0];")]
  [TestCase("List<int[]> l = [[1]]; var a = new int[l.Count][]; for (var i = 0; i < l.Count; ++i) { a[i] = l[i]; l.RemoveAt(0); } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { try { a[i] = [1 / i]; } catch (DivideByZeroException) { } } return a[0].Length;")]
  [TestCase("var a = new int[n][]; for (var i = 0; ; ++i) { if (i == n) break; a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i != n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var i = 0; var a = new int[n][]; for (; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var i = 0; var a = new int[n][]; for (i += 1; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var i = 0; var a = new int[n][]; for (i = 0; n < i; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 3; i >= 0; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 0; i < 4; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 0; i <= 7; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 1; i < 1; ++i) a[i] = [1]; return 1;")]
  [TestCase("var k = n; var a = new int[n + 1][]; for (var i = 0; i < n + k; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n * 2][]; for (var i = 0; i < n + 2; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[(int)(long)n][]; for (var i = 0; i < (byte)(long)n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[2][]; if (n > 1) { a[0] = [n]; } else { a[0] = [1]; } if (n > 2) a[1] = [1]; else { ++n; } return a[1][0];")]
  [TestCase("for (int[][] a = [[1]]; n > 0; --n) { a = new int[1][]; a[0] = [1]; } return 1;")]
  [TestCase("int[][][] a = [[[1]], [[1]]]; a[n] = new int[1][]; a[n - 1] = a[n]; a[n][0] = [1]; return 1;")]
  [TestCase("int[][][] a = new int[2][][]; a[n - 1] = new int[1][]; a[n - 1][0] = [1]; return 1;")]
  public void ARowOnePathMisses_IsRefused(string body) => IsRefused($"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 5: a row that is such an array itself, reached before its own rows are given.</summary>
  [TestCase("var a = new int[n][][]; for (var i = 0; i < n; ++i) a[i] = new int[2][]; return 1;")]
  [TestCase("var a = new int[n][][]; for (var i = 0; i < n; ++i) { a[i] = new int[2][]; a[i][0] = [1]; } return 1;")]
  [TestCase("var a = new int[2][][]; for (var i = 0; i < 2; ++i) { a[i] = new int[2][]; for (var j = 0; j < 2; ++j) a[0][j] = [1]; } return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; var b = a; a[0] = new int[1][]; a[0][0] = b[0][0]; return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; a[0] = new int[1][]; var b = a[n]; a[0][0] = [b.Length]; return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; for (var k = 0; k < 2; ++k) { a[0] = new int[1][]; a[0][0] = [1]; G(a); } return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; var i = 0; a[i] = new int[1][]; i = 1; a[i][0] = [1]; return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; var i = 0; a[i] = new int[1][]; a[i] = [[2]]; return 1;")]
  [TestCase("var a = new int[2][][]; a[0] = [[1]]; a[1] = [[1]]; Func<int> f = () => a[0][0][0]; a[0] = new int[1][]; a[0][0] = [f()]; return 1;")]
  [TestCase("int[][] h = [[1]]; int[][][] a = [h, h]; a[0] = new int[1][]; a[0][0] = [1]; return 1;")]
  [TestCase("var a = new int[2][][][]; a[0] = [[[1]]]; a[1] = a[0]; var i = 0; a[i][0] = new int[1][]; a[i][0][0] = [a[1][0].Length]; return 1;")]
  [TestCase("P[0] = new int[1][]; P[0][0] = [1]; return 1;")]
  public void ARowOfARowThatMayBeMissing_IsRefused(string body)
    => IsRefused($"private static readonly int[][][] P = [[[1]]]; private static void G(int[][][] a) => a[0][0][0]++; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 5: the row of a parameter, whose caller has another name for it.</summary>
  [Test]
  public void ARowOfAParameter_IsRefused()
    => IsRefused("public static int F(int[][][] a) { a[0] = new int[1][]; a[0][0] = [1]; return 1; }");

  /// <summary>Test design 5: a count passed by reference, and one of another object of the class.</summary>
  [TestCase("public static int F(ref int n) { var a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = [1]; return 1; }", "")]
  [TestCase("public static int F(int n) => n;", "public sealed class State { private readonly int _n; public State(int n) { this._n = n; } public int Get(State o) { var a = new int[this._n][]; for (var i = 0; i < o._n; ++i) a[i] = [1]; return 1; } }")]
  [TestCase("public static int F(int n) => n;", "public sealed class State { private readonly int _n; public State(int n) { this._n = n; } public int Get(State o) { var a = new int[o._n][]; for (var i = 0; i < _n; ++i) a[i] = [1]; return 1; } }")]
  [TestCase("public static int F(int n) => n;", "public sealed class State(int n) { public int Get() { int[][][] a = new int[2][][]; a[n] = new int[1][]; a[n][0] = [1]; return n; } }")]
  public void ACountOrAPlaceSomethingElseHolds_IsRefused(string members, string types) => IsRefused(members, types);

  /// <summary>Test design 5: counts something may write between the creation and the end of the loop.</summary>
  [TestCase("private int _n; public State(int n) { this._n = n; } public void Bump() => --this._n;")]
  [TestCase("private int _n; public State(int n) { this._n = n; } public void Bump() { State o = new State(1); (o._n, _) = (2, 3); }")]
  [TestCase("private int _n; public State(int n) { this._n = n; } public void Bump() => G(ref this._n); private static void G(ref int n) => n = 0;")]
  [TestCase("private int _n; public State(int n) { this._n = n; } public State(State o) { o._n = 0; } public void Bump() => new State(this).Get();")]
  [TestCase("public int _n; public State(int n) { this._n = n; } public void Bump() { }")]
  [TestCase("public int _n { get; set; } public State(int n) { this._n = n; } public void Bump() { }")]
  [TestCase("private int _k; private int _n => this._k; public State(int n) { this._k = n; } public void Bump() => --this._k;")]
  [TestCase("private static int _n; public State(int n) { _n = n; } public void Bump() => --_n;")]
  public void ACountSomethingWrites_IsRefused(string members)
    => IsRefused("public static int F(int n) => n;", $"public sealed class State {{ {members} public int Get() {{ var a = new int[_n][]; for (var i = 0; i < _n; ++i) {{ a[i] = [1]; this.Bump(); }} return 1; }} }}");

  /// <summary>Test design 5: a count of a parameter of a primary constructor, one the constructor writes in between.</summary>
  [TestCase("public sealed class State(int n) { public void Bump() => --n; public int Get() { var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; this.Bump(); } return 1; } }")]
  [TestCase("public sealed class State { private readonly int _n; private readonly int[][] _b; public State(int n) { this._n = n; this._b = new int[this._n][]; this._n = 1; for (var i = 0; i < this._n; ++i) this._b[i] = [1]; } }")]
  public void ACountThatIsNotFixed_IsRefused(string type) => IsRefused("public static int F(int n) => n;", type);

  /// <summary>Test design 5: a member whose constructor misses a row or hands the object on before.</summary>
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [n]; if (n > 1) return; this._b[1] = [n]; }")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; while (n > 1) { if (n > 2) return; --n; } this._b[0] = [n]; this._b[1] = [n]; }")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [this.G()]; this._b[1] = [n]; } private int G() => this._b[1].Length;")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [this.G()]; this._b[1] = [n]; } private int G() => this.H(); private int H() => this._b[1].Length;")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [this.G()]; this._b[1] = [n]; } private int G() => K(this); private static int K(State s) => s._b.Length;")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [this.P]; this._b[1] = [n]; } private int P => this._b[1].Length;")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) => Console.Write(n);")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[2][]; this._b[0] = [this.GetHashCode()]; this._b[1] = [n]; }")]
  [TestCase("private readonly int[][] _b; public State(int n) { State o = new State(); this._b = new int[2][]; this._b[0] = [o._b[0][0]]; this._b[1] = [n]; } public State() { this._b = [[1], [2]]; }")]
  [TestCase("private readonly int[][] _b; public State(int n) { try { this._b = new int[2][]; this._b[0] = [1 / n]; this._b[1] = [n]; } catch (DivideByZeroException) { } }")]
  [TestCase("private int[][] _b { get => field; set => field = value; } public State(int n) { this._b = new int[2][]; this._b[0] = [n]; this._b[1] = [n]; }")]
  [TestCase("private int[][] _b = [[1]]; public State(int n) { } public void Make(int n) { this._b = new int[1][]; this._b[0] = [1]; }")]
  [TestCase("private int[][] _b { get; } = new int[2][]; public State(int n) { this._b[0] = [n]; }")]
  public void AMemberWhoseRowMayBeMissing_IsRefused(string members)
    => IsRefused("public static int F(int n) => n;", $"public sealed class State {{ {members} public int Get() => _b[1][0]; }}");

}
