using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of arrays made without their rows, <c>new T[n][]</c> (#3122): where the statements behind the
/// creation give every row before one can be read, the module computes what the C# compiler's build of the
/// same source does; anywhere else the import refuses the creation by name.
/// </summary>
[TestFixture]
public sealed class CSharpRowFillTests {

  private const string Sum = " var s = a.Length * 1000; foreach (var row in a) { s = s * 3 + row.Length; foreach (var v in row) s = s * 31 + v; } return s;";

  private static string Snippet(string members, string types = "") => $"using System;\n{types} public static class Snippet {{ {members} }}";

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

  /// <summary>Test design 1 and 2: every way to give all rows, over 0, 1, 2 and 5 of them and a negative count.</summary>
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = new int[2];")]
  [TestCase("var a = new int[n][]; for (int i = 0; i < a.Length; i++) { a[i] = new int[i]; }")]
  [TestCase("var a = new int[n + 1][]; for (var i = 0; i < n + 1; ++i) { var b = i * 2; if (b > 4) b = 1; a[i] = [b, i]; a[i][0] += n; }")]
  [TestCase("var a = new int[(int)(n * 2L)][]; for (var i = 0; i < (int)(n * 2L); ++i) a[i] = [i];")]
  [TestCase("var x = new byte[n]; var a = new int[x.Length][]; x[0] = 3; for (var i = 0; i < x.Length; ++i) a[i] = [x[i]];")]
  [TestCase("var a = new int[n][]; var t = 0; while (t < 5) t += a.Length + 1; for (var i = 0; i < n; ++i) a[i] = [t];")]
  [TestCase("var a = new int[4][]; for (var i = 0; i < 4; ++i) { a[i] = [i]; if (i == n) continue; a[i][0] = 9; }")]
  [TestCase("var a = new int[4][]; for (var i = 0; i < 4; ++i) { for (var j = 0; j < 9; ++j) { if (j == i) continue; if (j > n) break; } switch (i) { case 1: break; } a[i] = [i, n]; }")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i > 3) return i; a[i] = [i]; }")]
  [TestCase("var a = new int[2][]; a[0] = [n]; a[1] = [a[0][0] + 1, 2];")]
  [TestCase("var a = new int[n][]; a[0] = [1, 2, 3]; for (var i = 1; i < n; ++i) { a[i] = new int[3]; for (var j = 0; j < 3; ++j) a[i][j] = a[i - 1][j] * 2 + a[0][j]; }")]
  [TestCase("var a = new int[n][]; a[0] = [1]; for (var i = 1; i < n; ++i) a[i] = a[i - 1];")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) a[i] = null; for (var i = 0; i < n; ++i) a[i] = [i];")]
  [TestCase("var a = new int[0][];")]
  [TestCase("const int N = 3; var a = new int[N][]; for (var i = 0; i < 3; ++i) a[i] = [n];")]
  public void RowsGivenBehindTheCreation(string rows)
    => AgreesWithDotNet($"public static int F(int n) {{ {rows}{Sum} }}", "", 0, 1, 2, 5, -1);

  /// <summary>Test design 4: the types of the elements.</summary>
  [TestCase("byte", "(byte)(i + 250)")]
  [TestCase("ulong", "18446744073709551615UL - (ulong)i")]
  [TestCase("double", "i / 4.0")]
  [TestCase("string", "\"ab\"")]
  [TestCase("char", "(char)('a' + i)")]
  public void Elements_KeepTheirType(string type, string value)
    => AgreesWithDotNet($"public static {type} F(int n) {{ var a = new {type}[3][]; for (var i = 0; i < 3; ++i) a[i] = [{value}]; return a[n][0]; }}", "", 0, 2, 3);

  /// <summary>Test design 3: a field whose constructors give the rows.</summary>
  [TestCase("private readonly int[][] _b = new int[3][]; public State(int n) { for (var i = 0; i < 3; ++i) this._b[i] = [n, i]; }")]
  [TestCase("private readonly int[][] _b = new int[3][]; private int _k = 1; public State(int n) { this._k = n; _k += Math.Max(n, 2); for (var i = 0; i < _b.Length; ++i) _b[i] = [_k, i]; }")]
  [TestCase("private readonly int[][] _b; public State(int n) { this._b = new int[n + 3][]; for (var i = 0; i < n + 3; ++i) this._b[i] = [n, i]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [n, 1]; this._b[1] = [2, n]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) : this(n, 4) { } private State(int n, int m) { this._b[0] = [n, 1]; this._b[1] = [2, m]; this.Bump(); } private void Bump() => ++this._b[1][1];")]
  public void RowsGivenInTheConstructor(string members)
    => AgreesWithDotNet("public static int F(int n) { var s = new State(n); s.Add(1); return s.Get(0) * 100 + s.Get(1); }",
      $"public sealed class State {{ {members} public void Add(int i) => this._b[i][0] += 5; public int Get(int i) => this._b[i][0] * 10 + this._b[i][1]; }}", 0, 1, 2);

  /// <summary>Test design 2 and 5: each rule broken once in a method.</summary>
  [TestCase("var a = new int[n][]; return a[0].Length;")]
  [TestCase("var a = new int[3][]; a[0] = [1]; a[1] = [1]; return a[2][0];")]
  [TestCase("var a = new int[2][]; a[1] = [1]; a[0] = a[0]; return a[1][0];")]
  [TestCase("var a = new int[2][]; a[0] = a[1]; a[1] = [1]; return 1;")]
  [TestCase("var a = new int[2][]; a[0] ??= [1]; a[1] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 1; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = -1; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = n; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i <= n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; n < i; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; i += 2) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; --i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; ++i; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n - 1; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[3][]; for (var i = 0; i < 2; ++i) a[i] = [1]; return a[2].Length;")]
  [TestCase("var a = new int[n][]; --n; for (var i = 0; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; --n; } return 1;")]
  [TestCase("Action f = () => --n; var a = new int[n][]; f(); for (var i = 0; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("var l = new System.Collections.Generic.List<int>(); var a = new int[l.Count][]; for (var i = 0; i < l.Count; ++i) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 2) break; a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; if (i == 2) break; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 2) continue; a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; if (n == 2) goto end; for (var i = 0; i < n; ++i) a[i] = [1]; end: return a[0].Length;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { if (i == 2) goto end; a[i] = [1]; } end: return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) if (i != 2) a[i] = [1]; return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { var x = a[i]; a[i] = [1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; n += a[i - 1][0]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; var x = a[n - 1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; var x = a[i + 1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; var x = a[^1]; } return 1;")]
  [TestCase("var a = new int[n][]; for (var i = 0; i < n; ++i) { a[i] = [1]; var x = a[-1]; } return 1;")]
  [TestCase("var a = new int[n][]; var b = a; for (var i = 0; i < n; ++i) a[i] = [1]; return b.Length;")]
  [TestCase("var a = new int[n][]; Func<int> f = () => a.Length; for (var i = 0; i < n; ++i) a[i] = [f()]; return 1;")]
  [TestCase("var a = new int[n][]; int G() => a[0].Length; for (var i = 0; i < n; ++i) a[i] = [G()]; return 1;")]
  [TestCase("var a = new int[n][]; var i = 0; while (i < n) a[i++] = [1]; return 1;")]
  [TestCase("int[][] a = new int[n][], b = [[1]]; for (var i = 0; i < n; ++i) a[i] = [1]; return b.Length;")]
  [TestCase("int[][] a, b; a = b = new int[n][]; for (var i = 0; i < n; ++i) a[i] = [1]; return 1;")]
  [TestCase("return new int[n][].Length;")]
  public void ARowThatMayBeMissing_IsRefused(string body) => IsRefused($"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 5: each rule broken once for a field.</summary>
  [TestCase("private readonly int[][] _b = new int[2][];")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [n]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [n]; this._b[1] = [n]; } public State() { }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { if (n > 1) return; this._b[0] = [n]; this._b[1] = [n]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this.G(); this._b[0] = [n]; this._b[1] = [n]; } void G() { this._b[0] = [1]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [G()]; this._b[1] = [n]; } int G() => _b.Length;")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [P]; this._b[1] = [n]; } int P => this._b.Length;")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [H(this)]; this._b[1] = [n]; } static int H(State s) => 1;")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { this._b[0] = [n]; this._b[1] = [ToString().Length]; }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { State o = new State(); this._b[0] = [o._b[0].Length]; this._b[1] = [n]; } public State() : this(1) { }")]
  [TestCase("private readonly int[][] _b = new int[2][]; public State(int n) { Func<int> f = () => 1; this._b[0] = [n]; this._b[1] = [f()]; }")]
  [TestCase("private static int _n = 2; private readonly int[][] _b = new int[_n][]; public State(int _n) { for (var i = 0; i < _n; ++i) this._b[i] = [1]; }")]
  [TestCase("private int[][] _b = [[1]]; public State(int n) { } public void Make(int n) { this._b = new int[n][]; for (var i = 0; i < n; ++i) this._b[i] = [1]; }")]
  [TestCase("private int[][] _b = [[1]]; public State(int n, State o) { o._b = new int[n][]; for (var i = 0; i < n; ++i) o._b[i] = [1]; }")]
  public void AFieldWhoseRowMayBeMissing_IsRefused(string members)
    => IsRefused("public static int F(int n) => n;", $"public sealed class State {{ {members} public int Get() => this._b[1][0]; }}");

  /// <summary>Test design 5: a base class may read the field before the constructor of its subclass gives the rows.</summary>
  [Test]
  public void AFieldOfASubclass_IsRefused()
    => IsRefused("public static int F(int n) => n;", "public class Base { public Base() { } } public sealed class State : Base { private readonly int[][] _b = new int[1][]; public State() { this._b[0] = [1]; } public int Get() => this._b[0][0]; }");

}
