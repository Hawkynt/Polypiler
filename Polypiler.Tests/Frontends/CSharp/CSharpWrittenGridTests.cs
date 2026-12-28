using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of several dimensions whose elements are written (#3730): one flat array of the constant sizes,
/// every index checked against its own dimension. Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpWrittenGridTests {

  /// <summary>Counts what is evaluated, and in which order.</summary>
  private const string Next = "private static int _seen; private static int Next(int by, int gives) { _seen = _seen * 10 + by; return gives; } ";

  /// <summary>A class around the members that <c>F</c> of the module uses.</summary>
  private static string Held(string members, string body) => $"internal sealed class C {{ {members} }} public static class Snippet {{ public static int F(int i, int j) {{ {body} }} }}";

  private static string Module(string members) => $"public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string types, params object[][] calls) {
    var source = "using System; " + types;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static object[][] Pairs(params int[] values) => [.. values.SelectMany(first => values.Select(second => new object[] { first, second }))];

  private static readonly int[] _around = [-1, 0, 1, 2, 3, int.MinValue, int.MaxValue, 1431655766, 715827883];

  /// <summary>Test design 1 and 2: a local variable, stored and read inside and outside of each dimension.</summary>
  [TestCase("var t = new int[2, 3]; t[i, j] = 7; var s = 0; foreach (var x in t) s = s * 10 + x; return s;")]
  [TestCase("int[,] t = { { 1, 2, 3 }, { 4, 5, 6 } }; t[i, j] += 9; return t[0, 2] * 100 + t[1, 0] + t[i, j];")]
  [TestCase("var t = new[,] { { 1, 2, 3 }, { 4, 5, 6 } }; t[i, j]++; --t[1, 1]; return t[i, j] * 10 + t[1, 1];")]
  [TestCase("const int n = 2; var t = new byte[n, n + 1]; t[i, j] -= 1; return t[i, j] + t[0, 1];")]
  [TestCase("var t = new long[2, 3]; t[1, 2] = 1L << 40; t[i, j] |= 5; return (int)(t[i, j] >> 1) + (int)(t[1, 2] >> 38);")]
  [TestCase("var t = new double[2, 3]; t[i, j] = 1.5; return (int)(t[i, j] * 4 + t[0, 0]);")]
  [TestCase("var t = new bool[2, 3]; t[i, j] = true; t[1, 1] ^= true; var s = 0; foreach (var x in t) s = s * 2 + (x ? 1 : 0); Array.Clear(t); return t[i, j] ? -1 : s;")]
  [TestCase("var t = new char[2, 3]; t[i, j] = 'b'; return t[i, j] + t[0, 0];")]
  [TestCase("var t = new int[2, 3]; t[1, 1] = 4; Array.Clear(t); t[i, j] = 2; return t[1, 1] + t.Length * 10 + t.GetLength(0) * 100 + t.GetLength(1) * 1000;")]
  public void Local(string body) {
    var module = AgreesWithDotNet(Module($"public static int F(int i, int j) {{ {body} }}"), Pairs(_around));
    Assert.That(module.Functions.SelectMany(function => function.Locals).Where(local => local.Type.IsArray).Select(local => local.Type.Element!.IsArray), Is.All.False);
  }

  /// <summary>Test design 3: three dimensions.</summary>
  [Test]
  public void Local_OfThreeDimensions()
    => AgreesWithDotNet(Module("public static int F(int i, int j) { var t = new short[2, 3, 2]; t[i, j, 1] = 3; t[1, i, j] += 4; var s = 0; foreach (var x in t) s = s * 5 + x; return s; }"), Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 2: arrays with a dimension of no or one element.</summary>
  [TestCase("0, 3"), TestCase("2, 0"), TestCase("1, 1")]
  public void Local_OfFewElements(string sizes)
    => AgreesWithDotNet(Module($"public static int F(int i, int j) {{ var t = new int[{sizes}]; try {{ t[i, j] = 4; return t[i, j]; }} catch (IndexOutOfRangeException) {{ return t.Length * 100 + t.GetLength(0) * 10 + t.GetLength(1); }} }}"), Pairs(-1, 0, 1));

  /// <summary>Test design 1: an element whose value is used, in one expression with its write.</summary>
  [TestCase("return t[i, j]++ * 10 + t[i, j];")]
  [TestCase("return --t[i, j] * 10 + t[i, j];")]
  [TestCase("var x = t[i, j] = 5; return x * 10 + t[i, j];")]
  [TestCase("t[0, 0] = t[i, j] = 5; return t[0, 0] * 10 + t[i, j];")]
  [TestCase("(t[0, 1], t[i, j]) = (t[i, j], t[0, 1] + 3); return t[0, 1] * 10 + t[i, j];")]
  public void Element_AsAValue(string body)
    => AgreesWithDotNet(Module($"public static int F(int i, int j) {{ var t = new int[2, 3]; t[1, 2] = 8; {body} }}"), Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 1: a reference to an element, whose indices are checked where it is taken.</summary>
  [TestCase("Add(ref t[i, j], 4);")]
  [TestCase("Add(ref t[Next(1, i), Next(2, j)], Next(3, 4));")]
  [TestCase("Swap(ref t[1, 0], ref t[i, j]);")]
  public void Element_ByReference(string call)
    => AgreesWithDotNet(Module(Next + "private static void Add(ref int to, int by) { to += by; to *= 2; } private static void Swap(ref int a, ref int b) { (a, b) = (b, a + 1); } "
      + $"public static int F(int i, int j) {{ _seen = 0; var t = new int[2, 3]; t[1, 0] = 6; try {{ {call} }} catch (IndexOutOfRangeException) {{ return -_seen - 1; }} var s = _seen; foreach (var x in t) s = s * 9 + x; return s; }}"), Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 3: indices with effects are evaluated once, from left to right, before the value, and a value before the store traps.</summary>
  [TestCase("t[Next(1, i), Next(2, j)] = Next(3, 7);")]
  [TestCase("t[Next(1, i), Next(2, j)] += Next(3, 7);")]
  [TestCase("t[Next(1, i), Next(2, j)]++;")]
  [TestCase("t[i++, j] = i;")]
  [TestCase("t[j, i++] += i;")]
  public void Indices_WithAnEffect(string statement)
    => AgreesWithDotNet(Module(Next + $"public static int F(int i, int j) {{ _seen = 0; var t = new int[2, 3]; try {{ {statement} }} catch (IndexOutOfRangeException) {{ return -_seen * 10 - i; }} var s = _seen; foreach (var x in t) s = s * 3 + x; return s + i; }}"), Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 1 and 3: fields made by an initializer, by nested lists and by a constructor, and made anew.</summary>
  [TestCase("private readonly int[,] _t = new int[2, 3];")]
  [TestCase("private readonly int[,] _t = { { 0, 0, 0 }, { 0, 0, 0 } };")]
  [TestCase("private int[,] _t; public C() { this._t = new int[2, 3]; }")]
  [TestCase("private readonly int[] _u = new int[2]; private readonly int[,] _t; public C() { this._u[1] = 3; this._t = new int[2, 3]; this._t[1, 0] = this._u[1]; }")]
  [TestCase("private readonly int[,] _t; public C() => _t = new[,] { { 0, 0, 0 }, { 0, 0, 0 } };")]
  [TestCase("private int[,] _t = new int[2, 3]; public C() { this._t[0, 0] = 5; this._t = new int[1 + 1, 3]; }")]
  [TestCase("internal int[,] _t = new int[2, 3];")]
  [TestCase("public int[,] _t = new int[2, 3];")]
  public void Field(string field) {
    var module = AgreesWithDotNet(Held(
      field + " public void Add(int i, int j) { this._t[i, j] += 4; ++_t[1, 1]; } public int Sum() { var s = 0; foreach (var x in this._t) s = s * 6 + x; return s + this._t.Length; } public void Clear() => Array.Clear(this._t);",
      "var c = new C(); c.Add(i, j); c.Add(1, 2); var s = c.Sum(); c.Clear(); return s * 10 + c.Sum();"), Pairs(-1, 0, 1, 2, 3));
    Assert.That(module.Types.SelectMany(type => type.Fields).Single(member => member.Name == "_t").Type, Is.EqualTo(IrType.Array(IrType.I32)));
  }

  /// <summary>Test design 3: a field of a generic class, and one read through another object.</summary>
  [Test]
  public void Field_OfAnotherObject()
    => AgreesWithDotNet(
      "internal sealed class C<T> { private readonly int[,] _t = new int[2, 3]; public void Copy(C<T> from, int i, int j) { this._t[i, j] = from._t[i, j] + 1; Array.Copy(this._t, from._t, 6); } public int At(int i, int j) => this._t[i, j]; } "
      + Module("public static int F(int i, int j) { var a = new C<int>(); var b = new C<int>(); a.Copy(b, i, j); b.Copy(a, 1, 2); return a.At(i, j) * 10 + b.At(1, 2); }"), Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 1: static fields of the module and of a class; the size of one is a constant.</summary>
  [TestCase("private static readonly int[,] T = new int[2, 3];")]
  [TestCase("private static int[,] T = { { 1, 2, 3 }, { 4, 5, 6 } };")]
  [TestCase("private static readonly int[,] T = { { 1, 2, 3 }, { 4, 5, 6 } };")]
  public void StaticField(string field) {
    const string Rest = " internal static int G(int i, int j) { T[i, j] += 2; T[1, 0]--; var s = T[i, j] * 10 + T[1, 0] + T.GetLength(1); T[i, j] -= 2; T[1, 0]++; return s; }";
    AgreesWithDotNet(Module(field + Rest + " public static int F(int i, int j) => G(i, j);"), Pairs(-1, 0, 1, 2, 3));
    AgreesWithDotNet(Held(field + Rest, "return C.G(i, j);"), Pairs(-1, 0, 1, 2, 3));
  }

  /// <summary>Test design 2: an index whose form shows that it lies in its dimension is not checked.</summary>
  [TestCase("for (var a = 0; a < 2; ++a) for (var b = 0; b < 3; ++b) t[a, b] = a * b + i;", 0)]
  [TestCase("t[i & 1, (j & 7) >> 2] = 1;", 0)]
  [TestCase("t[0, j] = 1;", 1)]
  public void Index_IsCheckedWhereItMayBeOutside(string statement, int checks) {
    var module = AgreesWithDotNet(Module($"public static int F(int i, int j) {{ var t = new int[2, 3]; {statement} return t[1, 1]; }}"), Pairs(0, 1, 2, 3, 7));
    Assert.That(IrTree.Nodes(module.Functions.Single().Body).OfType<IrConditional>().Count(), Is.EqualTo(checks));
  }

  /// <summary>Test design 4: arrays without constant sizes, and those an array cannot have.</summary>
  [TestCase("var t = new int[i, 2]; t[0, 0] = 1;")]
  [TestCase("var t = new byte[65536, 65536]; t[0, 0] = 1;")]
  [TestCase("var t = new byte[3000000000, 1]; t[0, 0] = 1;")]
  [TestCase("int[,] t; t = new int[2, 2]; t[0, 0] = 1;")]
  [TestCase("var u = new int[2, 2]; var t = u;")]
  [TestCase("var t = (int[,])new int[2, 2].Clone();")]
  public void Sizes_ThatAreNotKnown(string body)
    => Refuses(Module($"public static void F(int i) {{ {body} }}"), $"the array t of the type {(body.Contains("byte") ? "byte" : "int")}[*,*], which is not made with constant sizes");

  [TestCase("private static int[,] Make() => new int[2, 2]; private static readonly int[,] T = Make(); public static int F() => T[0, 0];", "the array T of the type int[*,*], which is not made with constant sizes")]
  [TestCase("private static int[,] T; public static int F() => T[0, 0];", "the array T of the type int[*,*], which is not made with constant sizes")]
  [TestCase("public static int[,] T = new int[2, 2]; public static int F() => T[0, 0];", "the public array T of the type int[*,*]")]
  [TestCase("public static void F() { var t = new string[2, 2]; t[0, 0] = \"\"; }", "string[*,*]")]
  [TestCase("public static void F() { var t = new int[2, 2][]; }", "int[*,*][]")]
  [TestCase("private static int G(int[,] t) => t[0, 0]; public static int F() { var t = new int[2, 2]; return G(t); }", "the array t of the type int[*,*] used as a whole")]
  [TestCase("private static int[,] G() => new int[2, 2]; public static int F() => G()[0, 0];", "int[*,*]")]
  [TestCase("public static int F() => new int[2, 2].Length;", "int[*,*]")]
  [TestCase("public static void F() { var t = new int[2, 2]; var u = new int[4]; Array.Copy(t, u, 4); }", "Array.Copy from int[*,*] to int[]")]
  [TestCase("public static void F() { var t = new int[2, 2]; var u = new int[4]; Array.Copy(u, 0, t, 0, 4); }", "Array.Copy from int[] to int[*,*]")]
  [TestCase("public static void F() { var t = new int[2, 2]; var u = new int[4]; t.CopyTo(u, 0); }", "Array.CopyTo of an array of several dimensions")]
  [TestCase("public static void F() { var t = new int[2, 2]; var u = new int[4]; u.CopyTo(t, 0); }", "Array.CopyTo of an array of several dimensions")]
  public void OtherUses_AreRefusedByName(string members, string what) => Refuses(Module(members), what);

  [TestCase("private int[,] _t = new int[2, 2]; public void M() => this._t = new int[4, 1];", "an array of other sizes given to _t")]
  [TestCase("private int[,] _t = new int[2, 2]; public void M(int n) => this._t = new int[n, 2];", "an array of other sizes given to _t")]
  [TestCase("private int[,] _t = new int[2, 2], _u = new int[2, 2]; public void M() => this._t = this._u;", "the array this._u of the type int[*,*] used as a whole")]
  [TestCase("private int[,] _t = new int[2, 2], _u = new int[1, 4]; public void M() { this._u = this._t = new int[2, 2]; }", "the array this._t = new int[2, 2] of the type int[*,*] used as a whole")]
  [TestCase("private int[,] _t; public C() => this._t = new int[2, 2]; public int M() => this._t.GetLength(0);", "GetLength of the array _t, which may be null")]
  public void Field_IsRefusedByName(string members, string what) => Refuses(Held(members, "return i + j;"), what);

  /// <summary>Test design 4: the type of a field that code outside the assembly can name would change.</summary>
  [Test]
  public void PublicField_IsRefusedByName()
    => Refuses("public sealed class C { public readonly int[,] T = new int[2, 2]; } public static class Snippet { public static int F() => new C().T[0, 0]; }", "the public array T of the type int[*,*]");

  private static void Refuses(string types, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", "using System; " + types);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(CSharpFrontend.Unsupported));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Does.Contain($"'{what}' is not supported yet"));
  }

}
