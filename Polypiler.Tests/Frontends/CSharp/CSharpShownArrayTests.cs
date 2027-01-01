using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Public tables that are more than a list of constants read by element (#4361): the array is state of the module and a
/// function under the name of the field gives it. Against the C# compiler's build of the same source, with the names, and
/// <c>Array.Empty</c>.
/// </summary>
[TestFixture]
public sealed class CSharpShownArrayTests {

  private static string Snippet(string members, string types = "") {
    var code = $"public static class Snippet {{ {members} }} {types}";
    return new[] { "Span", "Array." }.Any(code.Contains) ? "using System;\n" + code : code;
  }

  private static IrModule AgreesWithDotNet(string members, string types, params int[] arguments) {
    var source = Snippet(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: why a table is not a constant.</summary>
  [TestCase("public static readonly int[] T = Build(); static int[] Build() { var a = new int[4]; for (var i = 0; i < 4; ++i) a[i] = i * i; return a; }", "T[n]")]
  [TestCase("public static readonly int[] T = new int[4];", "T.Length + T[n]"), TestCase("public static readonly int[][] T = [[1, 2], [3], [4, 5, 6]];", "T[n].Length * 10 + T[n][0]")]
  [TestCase("public static readonly int[] T = [1, 2, 3]; static int G(int[] a) { a[0] += 5; return a[0]; }", "G(T) * 10 + T[0] + n"), TestCase("public static readonly int[] T = [1, 2, 3]; static int W(int n) { T[n] = 7; return 1; }", "W(n) + T[n]")]
  [TestCase("public static readonly int[] T = [1, 2, 3]; static int S(Span<int> s) { s[1] = 9; return s.Length; }", "S(T) + T[1] + n"), TestCase("public static readonly int[] T = [1, 2, 3];", "T.AsSpan()[n]"), TestCase("public static readonly string[] T = Pair(); static string[] Pair() => [\"a\", \"bcd\", \"\"];", "T[n].Length")]
  [TestCase("public static readonly int[] T = [1, 2, 3]; static int[] G() => T;", "G()[n]"), TestCase("public static readonly int[] R = [1, 2, 3]; private static readonly int[][] Rows = [R, R];", "Rows[1][n] + R.Length")]
  public void Array_IsTheOneTheFunctionGives(string members, string read) {
    var module = AgreesWithDotNet($"{members} public static int F(int n) => {read};", "", 1);
    var field = members.Contains(" R ") ? "R" : "T";
    Assert.That(module.Globals.Select(global => global.Name), Does.Contain(field.ToLowerInvariant()));
    var shown = module.Functions.Single(function => function.Name == field);
    Assert.That((shown.IsPublic, shown.Parameters.Count, shown.Body.Statements.Single()), Is.EqualTo((true, 0, (IrStmt)new IrReturn(new IrGlobalRef(module.Globals.Single(global => global.Name == field.ToLowerInvariant()))))));
  }

  /// <summary>Test design 2: what is not shown, and the names beside the host.</summary>
  [Test]
  public void Function_IsMadeForWhatIsPublic() {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet("public static readonly int[] T = new int[1]; internal static readonly int[] I = new int[2]; public static int F(int n) => T.Length + I.Length + A.T.Length + B.T.Length + S.T.Length;",
      "public static class A { public static readonly int[] T = new int[3]; } internal static class B { public static readonly int[] T = new int[4]; } public struct S { public int V; public static readonly int[] T = new int[5]; }"));
    Assert.That(module.Functions.Where(function => function.IsPublic).Select(function => function.Name), Is.EquivalentTo(new[] { "F", "T", "A_T", "S_T" }));
    Assert.That(module.Globals.Select(global => global.Name), Is.EquivalentTo(new[] { "t", "I", "a_T", "B_T", "s_T" }));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [0])).ToString(), Is.EqualTo("15"));
  }

  /// <summary>Test design 2: a table that is only read by element stays a constant code outside the module sees.</summary>
  [Test]
  public void Table_OnlyRead_StaysAConstant() {
    var module = AgreesWithDotNet("public static readonly int[] T = [1, 2, 3]; public static int F(int n) => T[n] + T.Length;", "", 0, 2);
    Assert.That((module.Constants.Single().Name, module.Globals.Count, module.Functions.Count), Is.EqualTo(("T", 0, 1)));
  }

  /// <summary>Test design 3: the name of the array is taken, the field begins small, and a variable of either name.</summary>
  [TestCase("public static readonly int[] T = new int[3]; static int t = 4;", "T.Length * t + n"), TestCase("public static readonly int[] table = new int[3];", "table.Length + n")]
  [TestCase("public static readonly int[] T = new int[3]; static int G(int t) => t + T.Length;", "G(n)"), TestCase("public static readonly int[] T = new int[3]; static int G(int T) => T + Snippet.T.Length;", "G(n)")]
  [TestCase("public static readonly int[] T = [];", "T.Length + n"), TestCase("public static readonly int[] T = []; static int[] G() => T;", "G().Length + n")]
  public void Names_AreFree(string members, string read) => AgreesWithDotNet($"{members} public static int F(int n) => {read};", "", 0, 3);

  /// <summary>Test design 3: <c>Array.Empty</c> of every kind of element, wherever a value stands.</summary>
  [TestCase("", "Array.Empty<int>().Length + n"), TestCase("static readonly string[] _s = Array.Empty<string>();", "_s.Length + n"), TestCase("static int G(byte[] a) => a.Length;", "G(Array.Empty<byte>()) + n")]
  [TestCase("static int[][] G(int n) => n > 0 ? [[n]] : Array.Empty<int[]>();", "G(n).Length"), TestCase("static P[] G() => Array.Empty<P>();", "G().Length + n"), TestCase("static ReadOnlySpan<byte> G() => Array.Empty<byte>();", "G().Length + n")]
  public void EmptyArray_HasNoElements(string members, string read) => AgreesWithDotNet($"{members} public static int F(int n) => {read};", members.Contains("P[]") ? "public struct P { public int X; }" : "", 0, 2);

  /// <summary>Test design 4: what stays refused.</summary>
  [TestCase("public static int[] T = [1]; public static int F() => T[0];", "a public mutable static field T")]
  [TestCase("public static readonly (int A, int B)[] T = [(1, 2)]; public static int F() => 1;", "a static field of the type Tuple_i32_i32[]")]
  [TestCase("public static int[] P { get; set; } = [1]; public static int F() => P[0];", "a public mutable static field P")]
  public void Refusals_AreNamed(string members, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo($"'{what}' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

}
