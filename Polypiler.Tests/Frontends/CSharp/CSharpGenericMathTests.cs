using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Generic math of integers, <c>where T : IBinaryInteger&lt;T&gt;</c> (#3179): the operators, the constants
/// and the static methods of the constraint, held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpGenericMathTests {

  private static readonly string[] _types = ["sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong"];

  private static readonly string[] _operators = ["+", "-", "*", "/", "%", "&", "|", "^"];

  /// <summary>The boundaries of a type, signed or not: its top bit alone, all bits below it, all bits, and small values.</summary>
  private static object[] Values(string type) {
    var top = 1L << type switch { "sbyte" or "byte" => 7, "short" or "ushort" => 15, "int" or "uint" => 31, _ => 63 };
    return [top, unchecked(top - 1), -1L, 0L, 1L, 7L];
  }

  private static string Source(string members, string types = "")
    => $"#nullable disable\nusing System; using System.Numerics; public static class Snippet {{ {members} }} {types}";

  private static IrModule AgreesWithDotNet(string source, IEnumerable<object[]> arguments) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    Assert.Multiple(() => {
      foreach (var list in arguments) {
        var call = new PrototypeCall("F", list);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      }
    });
    return module;
  }

  private static IEnumerable<object[]> Pairs(string type) => Values(type).SelectMany(left => Values(type).Select(right => new[] { left, right }));

  /// <summary>A generic method of one type argument, called with the low bits of 64-bit arguments, and its result as 64 bits.</summary>
  private static string Of(string type, string body, string constraint = "IBinaryInteger<T>, IMinMaxValue<T>")
    => Source($"public static long F(long a, long b) => unchecked((long)G<{type}>(({type})a, ({type})b)); private static T G<T>(T a, T b) where T : {constraint} {{ {body} }}");

  /// <summary>The same with a third argument that chooses one of several bodies, so that one build serves all of them.</summary>
  private static IrModule EachAgrees(string type, IReadOnlyList<string> bodies, IEnumerable<object[]> arguments) {
    var cases = string.Join(" ", bodies.Select((body, index) => $"case {index}: {{ {body} }}"));
    return AgreesWithDotNet(
      Source($"public static long F(long a, long b, int k) => unchecked((long)G<{type}>(({type})a, ({type})b, k)); private static T G<T>(T a, T b, int k) where T : IBinaryInteger<T> {{ switch (k) {{ {cases} default: return a; }} }}"),
      arguments.SelectMany(list => Enumerable.Range(0, bodies.Count).Select(index => new[] { list[0], list[1], index })));
  }

  /// <summary>Test design 2: the binary operators compute in the type argument, wrapping or trapping at its width.</summary>
  [Test]
  public void BinaryOperator_ComputesInTheTypeArgument([ValueSource(nameof(_types))] string type, [Values("checked", "unchecked")] string context)
    => EachAgrees(type, [.. _operators.Select(op => $"return {context}(a {op} b);")], Pairs(type));

  /// <summary>Test design 2: the comparisons see the values of the type argument, signed or not.</summary>
  [Test]
  public void Comparison_OrdersTheTypeArgument([ValueSource(nameof(_types))] string type)
    => AgreesWithDotNet(
      Source($$"""
        public static int F(long a, long b) => unchecked(G<{{type}}>(({{type}})a, ({{type}})b));
        private static int G<T>(T a, T b) where T : INumber<T>
          => (a < b ? 1 : 0) | (a <= b ? 2 : 0) | (a > b ? 4 : 0) | (a >= b ? 8 : 0) | (a == b ? 16 : 0) | (a != b ? 32 : 0) | (a.Equals(b) ? 64 : 0) | (a.CompareTo(b) < 0 ? 128 : 0);
        """),
      Pairs(type));

  /// <summary>Test design 3: a count is taken modulo the width of the type argument, and <c>&gt;&gt;&gt;</c> shifts no more bits than it has.</summary>
  [Test]
  public void Shift_TakesTheCountModuloTheWidth([ValueSource(nameof(_types))] string type) {
    int[] counts = [-1, 0, 1, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, int.MinValue];
    string[] shifts = ["<<", ">>", ">>>"];
    var fixedCounts = string.Join(" ", counts.SelectMany(count => shifts.Select(op => $"r = r * T.CreateTruncating(3) ^ (a {op} ({count}));")));
    EachAgrees(type, [.. shifts.Select(op => $"return checked(a {op} int.CreateTruncating(b));")], Values(type).SelectMany(value => counts.Select(count => new[] { value, (long)count })));
    AgreesWithDotNet(Of(type, $"var r = T.Zero; {fixedCounts} return r;"), Values(type).Select(value => new[] { value, 0L }));
  }

  /// <summary>Test design 4: signs, the complement and steps.</summary>
  [Test]
  public void UnaryOperator_ComputesInTheTypeArgument([ValueSource(nameof(_types))] string type, [Values("checked", "unchecked")] string context) {
    string[] bodies = ["return -a;", "return +a;", "return ~a;", "++a; return a;", "a--; return a;", "return a++ ^ b;", "return --a ^ b;"];
    EachAgrees(type, [.. bodies.Select(body => $"{context} {{ {body} }}")], Values(type).Select(value => new[] { value, 1L }));
  }

  /// <summary>Test design 4: the compound assignments, of a variable and of an element.</summary>
  [Test]
  public void CompoundAssignment_ComputesInTheTypeArgument([ValueSource(nameof(_types))] string type, [Values("checked", "unchecked")] string context)
    => EachAgrees(type, [.. _operators.Select(op => $"var t = new T[2]; t[1] = a; {context} {{ a {op}= b; t[1] {op}= b; }} return a ^ t[1] << 1;")], Pairs(type));

  /// <summary>Test design 4: the shifting assignments.</summary>
  [Test]
  public void ShiftAssignment_ComputesInTheTypeArgument([ValueSource(nameof(_types))] string type)
    => AgreesWithDotNet(Of(type, "a <<= 1; a >>= 9; b >>>= 1; b >>>= 17; return a ^ b;"), Pairs(type));

  /// <summary>Test design 4: the six constants.</summary>
  [Test]
  public void Constant_IsTheOneOfTheTypeArgument([ValueSource(nameof(_types))] string type) {
    var module = AgreesWithDotNet(
      Of(type, "return a == T.Zero ? T.Zero : a == T.One ? T.One : b == T.Zero ? T.MinValue : b == T.One ? T.MaxValue : T.AllBitsSet;", "IBinaryInteger<T>, IMinMaxValue<T>"), Pairs(type));
    Assert.That(module.Functions.Single(function => function.Origin is not null).Origin!.Template, Is.Null);
  }

  /// <summary>Test design 4: -1 is a constant of the signed types.</summary>
  [TestCase("sbyte"), TestCase("short"), TestCase("int"), TestCase("long")]
  public void NegativeOne_IsAConstantOfSignedTypes(string type) => AgreesWithDotNet(Of(type, "return T.NegativeOne;", "ISignedNumber<T>"), [[0L, 0L]]);

  /// <summary>Test design 5: a static method of the constraint is the one of the type argument.</summary>
  [Test]
  public void StaticMethod_IsTheOneOfTheTypeArgument([ValueSource(nameof(_types))] string type)
    => EachAgrees(
      type,
      [
        "return T.CreateTruncating(a.Equals(b) ? 511 : -3);", "return T.CreateSaturating(a.Equals(b) ? 70000 : -70000);",
        "return T.CreateChecked(a.Equals(b) ? 200 : 100);", "return T.CreateTruncating(int.CreateTruncating(a) + 1) ^ T.CreateTruncating(0xFFu);"
      ],
      Pairs(type));

  /// <summary>Test design 5: bounds and bit counts of the types the integer operations have them on.</summary>
  [TestCase("uint"), TestCase("ulong")]
  public void BitOperation_IsTheOneOfTheTypeArgument(string type)
    => AgreesWithDotNet(Of(type, "return T.Min(a, b) + T.Max(a, b) * T.PopCount(a) ^ T.RotateLeft(b, 5) ^ T.LeadingZeroCount(a) ^ T.TrailingZeroCount(b);"), Pairs(type));

  /// <summary>Test design 5: of the overloads of a static method the one with the parameter types of the constraint is meant.</summary>
  [Test]
  public void StaticMethod_IsChosenByItsParameterTypes()
    => AgreesWithDotNet(
      Source("public static int F(string s) => G<int>(s); private static T G<T>(string s) where T : INumber<T> => T.Parse(s, System.Globalization.CultureInfo.InvariantCulture) + T.One;"),
      [["12"], ["-7"], ["x"], ["2147483648"]]);

  /// <summary>Test design 1: one table generator for CRCs of 16, 32 and 64 bits, with its slicing tables.</summary>
  [Test]
  public void CrcTables_AreGeneratedForEveryWidth() {
    var module = AgreesWithDotNet(
      Source("""
        public static ulong F(int slice, int n) => Slices(0xEDB88320u)[slice][n] ^ ((ulong)Slices((ushort)0xA001)[slice][n] << 32) ^ Slices(0xC96C5795D7870F42UL)[slice][n];
        private static T[] Generate<T>(T polynomial) where T : IBinaryInteger<T> {
          var table = new T[256];
          for (var i = 0; i < 256; ++i) {
            var crc = T.CreateTruncating(i);
            for (var j = 0; j < 8; ++j)
              crc = (crc & T.One) != T.Zero ? (crc >>> 1) ^ polynomial : crc >>> 1;

            table[i] = crc;
          }
          return table;
        }
        private static T[][] Slices<T>(T polynomial) where T : IBinaryInteger<T> {
          var tables = new T[4][];
          tables[0] = Generate(polynomial);
          for (var t = 1; t < 4; ++t) {
            tables[t] = new T[256];
            for (var i = 0; i < 256; ++i)
              tables[t][i] = (tables[t - 1][i] >>> 8) ^ tables[0][int.CreateTruncating(tables[t - 1][i] & T.CreateTruncating(0xFF))];
          }
          return tables;
        }
        """),
      new[] { 0, 1, 3 }.SelectMany(slice => new[] { 0, 1, 128, 255 }.Select(n => new object[] { slice, n })));
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "Generate<u16>", "Generate<u32>", "Generate<u64>" }));
  }

  private const string Accumulator = """
    public sealed class Sum<T> where T : struct, IBinaryInteger<T> {
      private T _value = T.One;
      public void Add(T value) { this._value += value; this._value <<= 1; }
      public T Value => this._value ^ T.One;
    }
    """;

  /// <summary>Test design 5: a generic class computes in its type argument; it has no template.</summary>
  [Test]
  public void GenericClass_ComputesInTheTypeArgument() {
    var module = AgreesWithDotNet(
      Source("public static long F(long a, long b) { var s = new Sum<byte>(); s.Add((byte)a); s.Add((byte)b); var t = new Sum<long>(); t.Add(a); return t.Value ^ s.Value; }", Accumulator), Pairs("byte"));
    Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Origin!.ClassTemplate!.IsDefined), Is.All.False);
  }

  /// <summary>Test design 6: the C# written for the newest and the oldest profile compiles.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var calls = string.Join(" + ", _types.Select(type => $"(long)G<{type}>(({type})a, 1)"));
    var module = PrototypeFixture.Import(
      "Snippet.cs",
      Source($"public static long F(long a) {{ var s = new Sum<short>(); s.Add((short)a); return s.Value + {calls}; }} private static T G<T>(T a, T b) where T : IBinaryInteger<T> => (a >>> 1) * b + ~a;", Accumulator));
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 7: a type argument that is no integer, and a static method the integer operations lack, are refused by name.</summary>
  [TestCase("public static double F(double a) => G(a); private static T G<T>(T a) where T : INumber<T> => a + a;", "generic math on double")]
  [TestCase("public static float F(float a) => G(a); private static T G<T>(T a) where T : INumber<T> => a;", "generic math on float")]
  [TestCase("public static char F(char a) => G(a); private static T G<T>(T a) where T : IBinaryInteger<T> => a;", "generic math on char")]
  [TestCase("public static double F(double a) => new Sum<double>().Twice(a);", "generic math on double", "public sealed class Sum<T> where T : INumber<T> { public T Twice(T a) => a + a; }")]
  [TestCase("public static int F(int a) => G(a); private static T G<T>(T a) where T : IBinaryInteger<T> => T.CopySign(a, a);", "Int32.CopySign")]
  [TestCase("public static int F(int a) => G(a); private static T G<T>(T a) where T : IBinaryInteger<T> => T.MinMagnitudeNumber(a, a);", "Int32.MinMagnitudeNumber")]
  [TestCase("public static int F(int a) => G(a); private static T G<T>(T a) where T : IBinaryInteger<T> => T.AdditiveIdentity;", "SimpleMemberAccessExpression")]
  public void OtherUse_IsRefusedByName(string members, string named, string types = "") {
    var result = CSharpFrontend.Import("Snippet.cs", Source(members, types));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo(("PLY1002", $"'{named}' is not supported yet")));
  }

}
