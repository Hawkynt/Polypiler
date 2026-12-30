using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of arrays (#2939): what the imported module computes against the C# compiler's build of the
/// same source, the shape of a table of rows, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpRowsTests {

  private const string Boxes = "private static readonly byte[][] Boxes = [[3, 8, 15], [1, 10], []]; ";

  private static string Snippet(string members, string types = "") => $"using System;\n{types} public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var source = Snippet(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: a table of rows is one global, whose binding is never written.</summary>
  [Test]
  public void ATableOfRows_IsAGlobalOfArrays() {
    var module = AgreesWithDotNet(Boxes + "public static int F() => Boxes.Length * 100 + Boxes[0].Length * 10 + Boxes[2].Length;", "", [[]]);
    var table = module.Globals.Single();
    Assert.That((table.Name, table.Type, module.Constants.Count), Is.EqualTo(("Boxes", IrType.Array(IrType.Array(IrType.U8)), 0)));
    Assert.That(((IrIntrinsic)table.Initializer!).Arguments.Select(row => ((IrIntrinsic)row).Arguments.Count), Is.EqualTo(new[] { 3, 2, 0 }));
  }

  /// <summary>Test design 1: loops over the rows and their elements.</summary>
  [TestCase("var s = 0; foreach (var row in Boxes) foreach (var b in row) s = s * 31 + b; return s;")]
  [TestCase("var s = 0; for (var i = 0; i < Boxes.Length; ++i) { var row = Boxes[i]; for (var j = 0; j < row.Length; ++j) s = s * 31 + row[j]; } return s;")]
  public void Loops_VisitEveryElement(string body) => AgreesWithDotNet($"{Boxes} public static int F() {{ {body} }}", "", [[]]);

  /// <summary>Test design 2: the ends of the outer and of the inner array, and the indices beside them.</summary>
  [Test]
  public void Indices_TrapWhereDotNetThrows()
    => AgreesWithDotNet(Boxes + "public static int F(int i, int j) => Boxes[i][j];", "",
      [0, 0], [0, 2], [0, 3], [0, -1], [1, 1], [1, 2], [2, 0], [3, 0], [-1, 0], [int.MaxValue, int.MinValue]);

  /// <summary>Test design 3: every way to write the rows.</summary>
  [TestCase("int[][] a = [[1, 2], [3]];")]
  [TestCase("int[][] a = { new[] { 1, 2 }, new int[] { 3 } };")]
  [TestCase("var a = new[] { new[] { 1, 2 }, new[] { 3 } };")]
  [TestCase("var a = new int[][] { new[] { 1, 2 }, new[] { 3 } };")]
  [TestCase("var a = new int[2][] { [1, 2], [3] };")]
  [TestCase("var a = new int[][] { new int[i + 2], [i] };")]
  [TestCase("var a = i == 0 ? new int[][] { [1, 2] } : [[3], [4, 5]];")]
  public void Rows_AreMadeInEveryNotation(string declaration)
    => AgreesWithDotNet($"public static int F(int i) {{ {declaration} return a.Length * 100 + a[i].Length * 10 + a[i][0]; }}", "", [0], [1], [2]);

  /// <summary>Test design 3: the types of the elements, and a deeper array.</summary>
  [TestCase("sbyte[][]", "[[-1, 2], [127]]", "int")]
  [TestCase("ushort[][]", "[[1, 2], [65535]]", "int")]
  [TestCase("char[][]", "[['a', 'b'], ['c']]", "char")]
  [TestCase("uint[][]", "[[1, 2], [4294967295]]", "uint")]
  [TestCase("ulong[][]", "[[1, 2], [18446744073709551615]]", "ulong")]
  [TestCase("double[][]", "[[1.5, 2], [-0.0]]", "double")]
  [TestCase("string[][]", "[[\"a\", \"bc\"], [\"\"]]", "string")]
  public void Elements_KeepTheirType(string type, string rows, string result)
    => AgreesWithDotNet($"private static readonly {type} T = {rows}; public static {result} F(int i, int j) => T[i][j];", "", [0, 0], [0, 1], [1, 0], [1, 1]);

  [Test]
  public void ThreeLevels_AreReadLevelByLevel()
    => AgreesWithDotNet("private static readonly int[][][] T = [[[1, 2], [3]], [[4]]]; public static int F(int i, int j, int k) => T[i][j][k] + T[i][j].Length + T[i].Length;", "",
      [0, 0, 1], [0, 1, 0], [1, 0, 0], [1, 1, 0], [0, 2, 0], [2, 0, 0], [0, 1, 1]);

  /// <summary>Test design 4: writes reach the row, under each of its names.</summary>
  [TestCase("a[i][0] = 9;")]
  [TestCase("a[i][0] += 5; a[i][0] <<= 1;")]
  [TestCase("a[i][0]++; --a[1][0]; a[0][1] = a[i][0]--;")]
  [TestCase("var row = a[i]; row[0] = 7; a[1][0] += row[0];")]
  [TestCase("a[0] = a[1]; a[0][0] = 8;")]
  [TestCase("var row = a[1]; a[0] = row; a[0][1] = 6; row[0] = 5;")]
  [TestCase("a[i] = new int[2]; a[0][0] = 4;")]
  [TestCase("a[i] = [i, 40];")]
  [TestCase("var b = a; b[i][1] = 3; b[0] = b[1];")]
  public void Writes_ReachTheRow(string writes)
    => AgreesWithDotNet($"public static int F(int i) {{ int[][] a = [[1, 2], [3, 4]]; {writes} return a[0][0] * 1000 + a[0][1] * 100 + a[1][0] * 10 + a[1][1]; }}", "", [0], [1], [2], [-1]);

  [Test]
  public void AStaticTable_KeepsWhatIsWritten()
    => AgreesWithDotNet("private static readonly uint[][] T = { new uint[] { 1, 2 }, new uint[] { 3, 4 } }; static void W(int i, uint v) { T[i][1] ^= v; ++T[i][1]; } "
      + "public static uint F(int i) { W(i, 0xFFFFFFFF); W(1, 8); return T[0][1] ^ T[1][1]; }", "", [1], [2]);

  /// <summary>Test design 5: across calls, and as a field of a class.</summary>
  [TestCase("static int G(int[][] a, int i) => a[i][0]; public static int F(int i) => G([[1], [2, 3]], i);", "")]
  [TestCase("static int[][] Made(int n) => [[n], [n, n + 1]]; public static int F(int i) => Made(i)[1][i];", "")]
  [TestCase("static void G(int[][] a) { a[0][0] = 5; a[1] = a[0]; } public static int F(int i) { int[][] a = [[1], [2]]; G(a); a[0][0]++; return a[i][0]; }", "")]
  [TestCase("public static uint F(int i) { uint[][] a = [[1, 2], [3]]; var t = new Table(a); a[0][0] = 9; return t.At(i, 0) + t.Rows; }",
    "public sealed class Table { private readonly uint[][] _rows; public Table(uint[][] rows) { this._rows = rows; } public uint Rows => (uint)this._rows.Length; public uint At(int i, int j) => this._rows[i][j]; }")]
  public void Rows_PassBetweenFunctions(string members, string types) => AgreesWithDotNet(members, types, [0], [1], [2]);

  /// <summary>Test design 6: no rows, and a row that is <c>null</c>.</summary>
  [TestCase("private static readonly int[][] T = []; public static int F(int i) => T.Length;")]
  [TestCase("private static readonly int[][] T = []; public static int F(int i) => T[i][0];")]
  [TestCase("public static bool F(int i) { int[][] a = [null, [1]]; return a[i] == null; }")]
  [TestCase("public static bool F(int i) { int[][] a = [null, [1]]; return a[i] is not null; }")]
  [TestCase("public static int F(int i) { int[][] a = [null, [1]]; return a[i][0]; }")]
  [TestCase("public static int F(int i) { int[][] a = [[2], [1]]; a[1] = null; return a[i].Length; }")]
  public void MissingRows_AreWhatDotNetHas(string members) => AgreesWithDotNet(members, "", [0], [1]);

  /// <summary>Test design 7: what is refused, by name.</summary>
  [TestCase("public static int F(int n) { var a = new int[n][]; return a[0].Length; }", "new int[n][], an array of arrays without its rows, which .NET fills with null")]
  [TestCase("public static int F() { int[][] a = [[1]]; Array.Fill(a, a[0]); return 1; }", "Array.Fill on an array of arrays")]
  [TestCase("public static int F() { int[][] a = [[1]]; Array.Clear(a); return 1; }", "Array.Clear on an array of arrays")]
  [TestCase("public static int F() { int[][] a = [[1]]; Array.Copy(a, 0, a, 0, 1); return 1; }", "Array.Copy on an array of arrays")]
  [TestCase("public static readonly int[][] T = [[1]]; public static int F() => 1;", "a public mutable static field T")]
  [TestCase("public static readonly int[] R = [1]; private static readonly int[][] T = [R]; public static int F() => 1;", "the static readonly array 'R' used as a value")]
  [TestCase("public struct P { public int X; } public static int F(P[][] a) => 1;", "Snippet.P[][]")]
  [TestCase("public static int F(Func<int>[][] a) => 1;", "System.Func<int>[][]")]
  [TestCase("public static int F(int[][,] a) => 1;", "int[*,*]")]
  public void WhatIsLeftOut_IsRefusedByName(string members, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo((CSharpFrontend.Unsupported, $"'{what}' is not supported yet")));
  }

  /// <summary>The operations of <c>System.Array</c> on one row are those on any array.</summary>
  [TestCase("Array.Fill(a[i], 7);")]
  [TestCase("Array.Clear(a[i]);")]
  [TestCase("Array.Copy(a[0], 0, a[1], 0, i + 1);")]
  public void OperationsOnOneRow_StayOperations(string operation)
    => AgreesWithDotNet($"public static int F(int i) {{ int[][] a = [[1, 2], [3, 4]]; {operation} return a[0][0] * 1000 + a[0][1] * 100 + a[1][0] * 10 + a[1][1]; }}", "", [0], [1], [2]);

  /// <summary>LINQ and the searches of <c>System.Array</c> take the rows as they take any reference.</summary>
  [TestCase("System.Linq.Enumerable.Sum(a, r => r[0])", 4)]
  [TestCase("System.Linq.Enumerable.Count(a, r => r.Length > 1)", 1)]
  [TestCase("Array.FindIndex(a, r => r[0] == 3)", 1)]
  public void Sequences_OfRows(string value, int expected) {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet($"public static int F() {{ int[][] a = [[1, 2], [3]]; return {value}; }}"));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(expected));
  }

}
