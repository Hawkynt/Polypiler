using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Buffers and tables written with their values: <c>stackalloc</c> with an initializer (#3895) and the static
/// properties of classes that are constants (#3896); the bits of floating-point numbers as unsigned integers
/// (#3897); and the fields no record may have (#3898). What the imported module computes is held against the C#
/// compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpWrittenBufferTests {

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

  private static void IsRefused(string members, string types, string construct) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members, types));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>#3895, test design 1, 2 and 5: every spelling, no value and one, and an index behind the end.</summary>
  [TestCase("Span<int> s = stackalloc int[] { n, 2, 3 }; s[1] += s[0]; return s[1] * s.Length;")]
  [TestCase("Span<int> s = stackalloc int[3] { 7, n, 3 }; return s[n];")]
  [TestCase("Span<int> s = stackalloc[] { 7, n, 3 }; return s[^1] + s[1];")]
  [TestCase("ReadOnlySpan<int> s = stackalloc int[] { 7, n }; return s[n];")]
  [TestCase("ReadOnlySpan<int> s = stackalloc[] { 7, n }; return s[0] + s[1];")]
  [TestCase("Span<int> s = stackalloc int[0] { }; return s.Length + n;")]
  [TestCase("Span<byte> s = stackalloc byte[1] { 255 }; ++s[0]; return s[0] + n;")]
  public void StackAllocWithValues(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", "", -1, 0, 1, 3);

  /// <summary>#3895, test design 3: every number type with the ends of the type, and values that widen to it.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void StackAllocWithValues_OfEveryIntegerType(string type)
    => AgreesWithDotNet($"public static long F(int n) {{ Span<{type}> s = stackalloc {type}[] {{ {type}.MinValue, 1, {type}.MaxValue }}; return unchecked((long)s[n] * 3 + (long)s[2]); }}", "", 0, 1, 2);

  /// <summary>#3895, test design 3: values that widen, an argument, an assignment, an arm, and a buffer of its own in each pass of a loop.</summary>
  [TestCase("Span<double> s = stackalloc double[] { n, 1.5f, 2 }; return (int)(s[0] * 2 + s[1] * 2 + s[2]);")]
  [TestCase("Span<long> s = stackalloc long[] { n, 'a', (byte)3 }; return (int)(s[0] + s[1] + s[2]);")]
  [TestCase("return Sum(stackalloc int[] { n, 2, 3 }) * 10 + Sum(stackalloc[] { 4, n });")]
  [TestCase("Span<int> s = stackalloc int[2]; if (n > 0) s = stackalloc int[] { 5, n, 6 }; return s.Length * 100 + s[1];")]
  [TestCase("var r = 0; for (var i = 0; i < 3; ++i) { Span<int> s = stackalloc int[] { n, i }; s[0] += 5; r = r * 7 + s[0] + s[1]; } return r;")]
  [TestCase("Span<int> s = stackalloc int[] { ++n, n * 2, n++ }; return s[0] + s[1] * 10 + s[2] * 100 + n * 1000;")]
  [TestCase("Span<int> s = stackalloc int[] { 1, 2 / n }; return s[1];")]
  public void StackAllocWithValues_WhereverASpanStands(string body)
    => AgreesWithDotNet($"static int Sum(ReadOnlySpan<int> t) {{ var s = 0; foreach (var v in t) s = s * 3 + v; return s; }} public static int F(int n) {{ {body} }}", "", 0, 1, 4);

  /// <summary>#3895, test design 6: into a pointer.</summary>
  [TestCase("int* p = stackalloc int[] { 1, n };"), TestCase("int* p = stackalloc[] { 1, n };"), TestCase("int* p = stackalloc int[2] { 1, n };")]
  public void StackAllocWithValues_IntoAPointer(string statement)
    => IsRefused($"public static unsafe int F(int n) {{ {statement} return *p; }}", "", "stackalloc with an initializer");

  /// <summary>#3896, test design 1 to 3: constants and tables of a class, by every getter, read inside and outside of it, on and past the end.</summary>
  [TestCase("public static int P => 5; public int G(int n) => P + C.P * n;", "new C().G(n) + C.P")]
  [TestCase("internal static int P { get; } = 5; public int G(int n) => P * n;", "new C().G(n) + C.P")]
  [TestCase("private static string P { get { return \"abc\"; } } public int G(int n) => P.Length * n;", "new C().G(n)")]
  [TestCase("public static ReadOnlySpan<int> T => [5, 6, 7]; public int G(int n) => T[n] + T.Length;", "new C().G(n) + C.T[^1]")]
  [TestCase("public static ReadOnlySpan<int> T => [5, 6, 7]; public int G(int n) => Sum(T) + T[n]; private static int Sum(ReadOnlySpan<int> t) { var s = 0; foreach (var v in t) s = s * 3 + v; return s; }", "new C().G(n) + C.T[1..].Length")]
  [TestCase("public static ReadOnlySpan<byte> T => \"RIFF\"u8; public int G(int n) { var s = n; foreach (var b in T) s = s * 31 + b; return s; }", "new C().G(n) + C.T[n]")]
  [TestCase("public static ReadOnlySpan<byte> T => []; public int G(int n) => T.Length + n;", "new C().G(n)")]
  [TestCase("private static ReadOnlySpan<int> T => [5, 6, 7]; private readonly int _v = T[1]; private static readonly int[] _s = [T[0], P]; private static int P => 9; public int G(int n) => _v + _s[1] + n;", "new C().G(n)")]
  public void StaticPropertyOfAClass(string members, string read) {
    var call = $"public static int F(int n) => {read};";
    AgreesWithDotNet(call, $"public sealed class C {{ {members} }}", -1, 0, 1, 2, 3, 4);
    AgreesWithDotNet(call, $"public sealed record C {{ {members} }}", 1);
    AgreesWithDotNet(call.Replace("C", "O.C"), $"public sealed class O {{ public sealed class C {{ {members} }} }}", 1);
  }

  /// <summary>#3896, test design 1 and 4: a table read by element is a constant named after its class, which no other name of the module is.</summary>
  [Test]
  public void StaticPropertiesOfOneName_AreConstantsOfTheirClasses() {
    var module = AgreesWithDotNet("static int A_T(int n) => n + 1; public static int F(int n) => A.T[n] * 100 + B.T[n] * 10 + A_T(n);",
      "public sealed class A { public static ReadOnlySpan<int> T => [1, 2]; } public sealed class B { public static ReadOnlySpan<int> T => [3, 4]; }", 0, 1, 2);
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EquivalentTo(new[] { "A_T_2", "B_T" }));
    Assert.That(module.Globals, Is.Empty);
  }

  /// <summary>#3896, test design 5: the forms out of scope.</summary>
  [TestCase("public sealed class C { static int _n; public static int P => ++_n; }", "a static property that is not a constant")]
  [TestCase("public sealed class C { public static int P { get; set; } }", "a static property that is not a constant")]
  [TestCase("public sealed class C { public static C P { get; } = new(); }", "a static property that is not a constant")]
  [TestCase("public sealed class C { [Obsolete] public static int P => 1; }", "the attribute [Obsolete] on a property")]
  [TestCase("public class C { protected static int P => 1; }", "the modifier protected on a property")]
  public void OtherStaticProperties_AreRefusedByName(string type, string construct) => IsRefused("public static int F(int n) => n;", type, construct);

  /// <summary>#3896, test design 5: a generic class has a property per instantiation.</summary>
  [Test]
  public void StaticPropertyOfAGenericClass_IsRefused()
    => IsRefused("public static int F(int n) => new C<int>().V;", "public sealed class C<T> { public static int P => 1; public int V; }", "a static property of a generic class");

  /// <summary>#3897, test design 1 to 3: every kind of number and of pattern, both ways, in a checked context too.</summary>
  [TestCase("UInt32BitsToSingle", "SingleToUInt32Bits", "uint", "0, 0x80000000, 1, 0x007FFFFF, 0x7F7FFFFF, 0xFF7FFFFF, 0x7F800000, 0xFF800000, 0xC0000000, 0x3DCCCCCD")]
  [TestCase("UInt64BitsToDouble", "DoubleToUInt64Bits", "ulong", "0, 0x8000000000000000, 1, 0x000FFFFFFFFFFFFF, 0x7FEFFFFFFFFFFFFF, 0xFFEFFFFFFFFFFFFF, 0x7FF0000000000000, 0xFFF0000000000000, 0xC000000000000000, 0x3FB999999999999A")]
  public void BitsAsUnsignedIntegers(string toNumber, string toBits, string type, string patterns) {
    var all = Enumerable.Range(0, 10).ToArray();
    AgreesWithDotNet($"private static readonly {type}[] _p = [{patterns}]; public static ulong F(int n) => BitConverter.{toBits}(BitConverter.{toNumber}(_p[n]));", "", all);
    AgreesWithDotNet($"private static readonly {type}[] _p = [{patterns}]; public static double F(int n) => checked(BitConverter.{toNumber}(_p[n]) + 0);", "", all);
    AgreesWithDotNet($"private static readonly {type}[] _p = [{patterns}]; public static ulong F(int n) => checked(BitConverter.{toBits}(BitConverter.{toNumber}(_p[n])) / 2);", "", all);
  }

  /// <summary>#3897, test design 2 and 3: patterns that are no number, and an argument that widens.</summary>
  [TestCase("float.IsNaN(BitConverter.UInt32BitsToSingle(0xFFFFFFFF - (uint)n)) ? 1 : 0"), TestCase("float.IsNaN(BitConverter.UInt32BitsToSingle(0x7FFFFFFF)) ? n : 0")]
  [TestCase("double.IsNaN(BitConverter.UInt64BitsToDouble(ulong.MaxValue - (uint)n)) ? 1 : 0"), TestCase("BitConverter.UInt32BitsToSingle((byte)n) > 0 ? 1 : 0")]
  [TestCase("BitConverter.DoubleToUInt64Bits(n) > BitConverter.SingleToUInt32Bits(n) ? 1 : 0")]
  public void BitsAsUnsignedIntegers_OfOtherValues(string value) => AgreesWithDotNet($"public static int F(int n) => {value};", "", 0, 1, 200);

  /// <summary>#3897, test design 4.</summary>
  [Test]
  public void BitsOfAHalf_AreRefused()
    => IsRefused("public static float F(ushort n) => (float)BitConverter.UInt16BitsToHalf(n);", "", "System.Half");

  /// <summary>#3898, test design 1 and 4: a field two records would be compared by is named with its type.</summary>
  [TestCase("public byte[][] M { get; init; } = [];", "u8[][]"), TestCase("public byte[][] M = [];", "u8[][]"), TestCase("public bool[] M { get; } = [];", "bool[]"), TestCase("internal bool[,] M = new bool[2, 3];", "bool[]")]
  [TestCase("public Func<int, int> M { get; init; } = x => x;", "fn(i32) -> i32")]
  public void FieldARecordCannotCompare_IsRefusedByName(string member, string type) {
    IsRefused("public static int F(int n) => n;", $"public sealed class D {{ {member} }} public sealed record R {{ {member} }}", $"a field of the type {type} in a record, which compares it");
    AgreesWithDotNet("public static int F(int n) { var d = new D(); return d is null ? 1 : n; }", $"public sealed class D {{ {member} }}", 3);
  }

  /// <summary>#3898, test design 1: a positional parameter.</summary>
  [Test]
  public void ParameterARecordCannotCompare_IsRefusedByName()
    => IsRefused("public static int F(int n) => n;", "public sealed record R(bool[] M);", "a field of the type bool[] in a record, which compares it");

  /// <summary>#3898, test design 3: what a record is not compared by, and an array of numbers, which it is by reference.</summary>
  [TestCase("public int[] M { get; init; } = [1, 2];", "new R().M[1] + n"), TestCase("private static readonly bool[] _m = [true, false]; public int G(int i) => _m[i] ? 1 : 0;", "new R().G(n)")]
  [TestCase("private static readonly byte[][] _m = [[1], [2, 3]]; public int G(int i) => _m[i].Length;", "new R().G(n)"), TestCase("public int V = 1; public bool[] M => [true, V > 1];", "new R().M[n & 1] ? 1 : 0")]
  public void OtherMembersOfARecord(string member, string read)
    => AgreesWithDotNet($"public static int F(int n) => {read};", $"public sealed record R {{ {member} }}", 0, 1, 2);

}
