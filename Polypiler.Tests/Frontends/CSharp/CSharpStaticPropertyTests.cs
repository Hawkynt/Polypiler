using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Static properties that are constants (#3034), <c>ReadOnlySpan&lt;T&gt;</c> tables among them: what the
/// imported module computes against the C# compiler's build of the same source, how the module holds a
/// table, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpStaticPropertyTests {

  private static string Snippet(string members, string types = "") => $"using System;\n{types} public static class Snippet {{ {members} }}";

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

  /// <summary>Test design 1: every way to write a getter that gives a constant.</summary>
  [TestCase("private static int P => 5;")]
  [TestCase("private static int P => Two + 3;")]
  [TestCase("private static int P { get => 5; }")]
  [TestCase("private static int P { get { return 5; } }")]
  [TestCase("private static int P { get; } = 5;")]
  [TestCase("internal static unsafe int P => -5;")]
  [TestCase("public static int P => int.MinValue;")]
  public void ConstantGetter_IsAConstantOfTheModule(string property) {
    var module = AgreesWithDotNet($"private const int Two = 2; {property} public static int F(int n) => P + Snippet.P * n;", "", 0, 1, -3);
    Assert.That((module.Constants.Count(constant => constant.Name == "P"), module.Globals.Count), Is.EqualTo((1, 0)));
  }

  /// <summary>Test design 1: every type of constant, a constant that widens to the type of the property included.</summary>
  [TestCase("static byte P => 255;", "P + n")]
  [TestCase("static long P => 5;", "(int)(P >> n)")]
  [TestCase("static ulong P => ulong.MaxValue;", "(int)(P >> 60) + n")]
  [TestCase("static char P => 'x';", "P + n")]
  [TestCase("static double P => 1.5;", "(int)(P * 2) + n")]
  [TestCase("static bool P => true;", "P ? n : 0")]
  [TestCase("static string P => \"abc\";", "P.Length + n")]
  [TestCase("static Kind P => Kind.B;", "P == Kind.B ? n : -n")]
  public void ConstantGetter_OfEveryType(string property, string read)
    => AgreesWithDotNet($"private {property} public static int F(int n) => {read};", "public enum Kind { A, B }", 0, 7);

  /// <summary>Test design 2 and 3: tables of every element type with the ends of the type, read by element, from the end, by length and by foreach, and as a whole.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void Table_OfEveryIntegerType(string type)
    => AgreesWithDotNet($$"""
      private static ReadOnlySpan<{{type}}> T => [{{type}}.MinValue, 0, 1, {{type}}.MaxValue];
      private static ReadOnlySpan<{{type}}> W => new {{type}}[] { {{type}}.MaxValue, 100, {{type}}.MinValue };
      private static long Sum(ReadOnlySpan<{{type}}> values) { long s = 0; foreach (var v in values) s = s * 3 + unchecked((long)v); return s; }
      public static long F(int n) { long s = Sum(W); foreach (var v in T) s = s * 5 + unchecked((long)v); return s + unchecked((long)T[n]) + unchecked((long)W[^1]) + T.Length; }
      """, "", 0, 1, 3);

  /// <summary>Test design 2: floating-point tables.</summary>
  [TestCase("float", "0.5f, -1.25f"), TestCase("double", "0.1, -2.5")]
  public void Table_OfFloatingPointNumbers(string type, string values)
    => AgreesWithDotNet($"private static ReadOnlySpan<{type}> T => [{values}]; public static double F(int n) => T[n] * 2 + T.Length;", "", 0, 1);

  /// <summary>Test design 2 and 3: a UTF-8 literal is its bytes, of characters of one to four, and none for an empty one.</summary>
  [TestCase("SZDD"), TestCase("ZBM\\x09"), TestCase("a\\0\\\"\\\\"), TestCase("\\u00e9"), TestCase("\\u20ac!"), TestCase("\\U0001F600"), TestCase("")]
  public void Utf8Literal_IsItsBytes(string text) {
    AgreesWithDotNet($"private static ReadOnlySpan<byte> T => \"{text}\"u8; public static int F(int n) {{ var s = T.Length; foreach (var b in T) s = s * 31 + b; return s + n; }}", "", 1);
    AgreesWithDotNet($"private static ReadOnlySpan<byte> T => \"{text}\"u8; public static int F(int n) {{ var t = T; var s = t.Length; for (var i = 0; i < t.Length; ++i) s = s * 31 + t[i]; return s + n; }}", "", 1);
  }

  /// <summary>Test design 4: an index below, on and past the ends traps as one of a span does, however the module holds the table.</summary>
  [TestCase("T[n]"), TestCase("T[^n]"), TestCase("T[n] + Whole(T)"), TestCase("T[^n] + Whole(T)"), TestCase("Snippet.T[n]")]
  public void Index_TrapsOutsideTheTable(string read)
    => AgreesWithDotNet($"private static ReadOnlySpan<int> T => [7, 8, 9]; private static int Whole(ReadOnlySpan<int> t) => t.Length; public static int F(int n) => {read};", "", -1, 0, 1, 2, 3, 4);

  /// <summary>Test design 4: a slice up to the ends of the table; one past them traps as a slice of any view does.</summary>
  [TestCase("T[n..].Length", new[] { 0, 1, 3 }, -1), TestCase("T[..n].Length", new[] { 0, 1, 3 }, 4), TestCase("T[^n..].Length", new[] { 0, 1, 3 }, 4)]
  public void Slice_TrapsOutsideTheTable(string read, int[] inside, int outside) {
    var module = AgreesWithDotNet($"private static ReadOnlySpan<int> T => [7, 8, 9]; public static int F(int n) => {read};", "", inside);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [outside])).ToString(), Is.EqualTo("trap: argument out of range"));
  }

  /// <summary>Test design 5: each kind of read of a table as a whole.</summary>
  [TestCase("var a = new byte[6]; T.CopyTo(a); return a[n];")]
  [TestCase("var a = new byte[6]; T.CopyTo(a.AsSpan(2)); return a[n];")]
  [TestCase("var a = new byte[] { 1, 2, 3, (byte)n }; return a.AsSpan().SequenceEqual(T) ? 1 : 0;")]
  [TestCase("var a = new byte[] { 1, 2, (byte)n }; return T[..3].SequenceEqual(a) ? 1 : 0;")]
  [TestCase("var a = T.ToArray(); a[0] = 9; return a[0] * 10 + T[0] + n;")]
  [TestCase("var t = n > 2 ? T : U; return t[0] + t.Length;")]
  [TestCase("ReadOnlySpan<byte> t = T; return t[n];")]
  [TestCase("return T.Slice(1, 2)[n & 1];")]
  [TestCase("return (T)[n] + (T.IsEmpty ? 1 : 0) + (Empty.IsEmpty ? 2 : 0) + Empty.Length;")]
  public void Table_AsAWhole(string body)
    => AgreesWithDotNet($"private static ReadOnlySpan<byte> T => [1, 2, 3, 4]; private static ReadOnlySpan<byte> U => new[] {{ (byte)9 }}; private static ReadOnlySpan<byte> Empty => []; public static int F(int n) {{ {body} }}", "", 0, 1, 2, 3);

  /// <summary>Test design 6: a table read by element, length and foreach is a constant, and no view of it is made.</summary>
  [Test]
  public void PartReads_MakeNoView() {
    var module = AgreesWithDotNet("private static ReadOnlySpan<int> T => [3, 4, 5]; public static int F(int n) { var s = T[n] + T[^1] + T.Length + (T.IsEmpty ? 1 : 0); foreach (var v in T) s += v; return s; }", "", 0, 2);
    Assert.That((module.Constants.Single().Name, module.Constants.Single().Values, module.Globals.Count), Is.EqualTo(("T", new long[] { 3, 4, 5 }, 0)));
    Assert.That(Views(module), Is.Empty);
  }

  /// <summary>Test design 6: a table used as a whole stays a constant, seen through a read-only view there (#4321); its elements are read without one all the same.</summary>
  [TestCase("private static int G(ReadOnlySpan<int> t) => t[0]; public static int F(int n) => G(T) + T[n] + T.Length;")]
  [TestCase("public static int F(int n) { var t = T; return t[n] + T[0]; }")]
  [TestCase("public static int F(int n) => T[1..][n & 1] + T.Length;")]
  [TestCase("public static int F(int n) => T.ToArray()[n];")]
  [TestCase("private static readonly int[] Sums = Made(); private static int[] Made() { var a = new int[3]; for (var i = 0; i < 3; ++i) a[i] = T[i] + i; return a; } public static int F(int n) { var t = T; return Sums[n] * 10 + t[n]; }")]
  public void WholeRead_LeavesTheTableAConstant(string members) {
    var module = AgreesWithDotNet("private static ReadOnlySpan<int> T => [3, 4, 5]; " + members, "", 0, 2);
    Assert.That((module.Constants.Single().Name, module.Globals.Any(global => global.Name == "T")), Is.EqualTo(("T", false)));
    Assert.That(Views(module), Has.Length.EqualTo(1));
  }

  /// <summary>A table of an enum used as a whole, of which the IR has no view, is one read-only array of the module.</summary>
  [Test]
  public void WholeRead_OfAnEnum_MakesTheTableAnArrayOfTheModule() {
    var module = AgreesWithDotNet("private enum E { A, B } private static ReadOnlySpan<E> T => [E.A, E.B, E.A]; private static int G(ReadOnlySpan<E> t) => (int)t[1]; public static int F(int n) => G(T) * 10 + (int)T[n];", "", 0, 2);
    Assert.That((module.Constants.Count, module.Globals.Single().Name, module.Globals.Single().Mutability), Is.EqualTo((0, "T", IrGlobalMutability.ReadOnly)));
  }

  private static IrExpr[] Views(IrModule module)
    => [.. module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>().Where(node => node.Op is IrIntrinsicOp.ViewOf or IrIntrinsicOp.ViewLength && node.Arguments[0] is not IrLocalRef)];

  /// <summary>Test design 7: properties of other static classes, of the same name too, nested and beside the host.</summary>
  [Test]
  public void Properties_OfOtherStaticClasses()
    => AgreesWithDotNet("private static ReadOnlySpan<int> T => [1, 2]; private static int P => 3; private static class In { internal static int P => 5; } public static int F(int n) => T[n] + P + In.P + Other.P + Other.T[n] + Other.G(Other.T) + Other.W[n];",
      "internal static class Other { internal static ReadOnlySpan<int> T => [10, 20]; internal static ReadOnlySpan<int> W => [100, 200]; internal static int P => 30; internal static int G(ReadOnlySpan<int> t) => t[1]; }", 0, 1);

  /// <summary>Test design 8: the forms out of scope.</summary>
  [TestCase("static int _n; static int P => ++_n; public static int F() => P;", "a static property that is not a constant")]
  [TestCase("static int P { get; set; } public static int F() => P;", "a static property that is not a constant")]
  [TestCase("static int P { get; } public static int F() => P;", "a static property that is not a constant")]
  [TestCase("static int P { get { var a = 1; return a; } } public static int F() => P;", "a static property that is not a constant")]
  [TestCase("static int? P => 5; public static int F() => 1;", "a static property that is not a constant")]
  [TestCase("static byte[] P => [1, 2]; public static int F() => P[0];", "a static property that is not a constant")]
  [TestCase("static int G() => 1; static ReadOnlySpan<int> P => new[] { 1, G() }; public static int F() => P[0];", "a static property that is not a constant")]
  [TestCase("static readonly int[] _t = [1]; static ReadOnlySpan<int> P => _t; public static int F() => P[0];", "a static property that is not a constant")]
  [TestCase("static ReadOnlySpan<byte> P => \"a\"u8.Slice(1); public static int F() => P.Length;", "a static property that is not a constant")]
  [TestCase("static ReadOnlySpan<char> P => ['a']; public static int F() => P.Length;", "System.ReadOnlySpan<char>")]
  [TestCase("[Obsolete] static int P => 1; public static int F() => 1;", "the attribute [Obsolete] on a property")]
  [TestCase("static extern int P { get; } public static int F() => 1;", "the modifier extern on a property")]
  public void OtherProperties_AreRefusedByName(string members, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

}
