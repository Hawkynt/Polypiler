using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Calls of looping functions of a byte as elements of a constant table (#4739). The oracle is the interpreter on the module before.</summary>
[TestFixture]
public sealed class CppLookupTableTests {

  /// <summary>The product in GF(2^8) of FIPS 197.</summary>
  private const string Product = "static byte Mul(uint a, uint b) { uint r = 0; for (var i = 0; i < 8; ++i) { if ((b & 1) != 0) r ^= a; var high = a & 128; a = (a << 1) & 255; if (high != 0) a ^= 27; b >>= 1; } return (byte)r; } ";

  /// <summary>The number of ones.</summary>
  private const string Count = "static int Ones(int a) { var r = 0; while (a != 0) { if ((a & 1) != 0) ++r; a >>= 1; } return r; } ";

  private static readonly int[] _numbers = [int.MinValue, -257, -256, -1, .. Enumerable.Range(0, 260), 511, 512, 65535, int.MaxValue];

  private static string Ran(IrModule module, int number) {
    try {
      return $"{Eval(module, "F", number)}";
    } catch (IrTrapException trap) {
      return $"{trap.Trap}";
    }
  }

  /// <summary>The module behind the pass, which gives for every number what the one in front of it does.</summary>
  private static IrModule Run(string body) {
    var module = ImportCSharp($"public static class T {{\n{body}\n}}\n");
    var changed = CppLookupTables.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Ran(changed, number), Is.EqualTo(Ran(module, number)), $"F({number})");
    return changed;
  }

  /// <summary>The tables the pass made, each with its elements' type and their number, and the functions it left.</summary>
  private static string Of(string body) {
    var changed = Run(body);
    return string.Join(", ", changed.Constants.Select(table => $"{table.Name}: {table.Type.Element}[{table.Values.Count}]")) + " | " + string.Join(", ", changed.Functions.Select(function => function.Name));
  }

  private static void Stays(string body, string why) {
    var module = ImportCSharp($"public static class T {{\n{body}\n}}\n");
    Assert.That(CppLookupTables.Run(module), Is.SameAs(module), why);
  }

  /// <summary>Test design 1.</summary>
  [Test]
  public void AProductWithAConstantFactor_IsAnElement() {
    var changed = Run(Product + "public static int F(int n) { var s = (byte)n; return Mul(s, 2) * 1000 + Mul((uint)n & 255, 2); }");
    var table = changed.Constants.Single();
    Assert.Multiple(() => {
      Assert.That(table.Name, Is.EqualTo("Mul_2"));
      Assert.That(table.Values, Has.Count.EqualTo(256));
      // FIPS 197, section 4.2.1: {57}·{02} = {ae}, {ae}·{02} = {47}, {47}·{02} = {8e}, {8e}·{02} = {07}.
      Assert.That(new[] { 0x57, 0xae, 0x47, 0x8e }.Select(index => table.Values[index]), Is.EqualTo(new long[] { 0xae, 0x47, 0x8e, 0x07 }));
      Assert.That(changed.Functions.Select(function => function.Name), Is.EqualTo(new[] { "F" }));
    });
  }

  /// <summary>Test design 1.</summary>
  [Test]
  public void EachSetOfConstants_HasATable() => Assert.Multiple(() => {
    Assert.That(Of(Product + "public static int F(int n) { var s = (byte)n; var t = (byte)(n >> 8); return Mul(s, 2) ^ Mul(t, 3) ^ Mul(t, 2) ^ Mul(s, 3); }"), Is.EqualTo("Mul_2: u8[256], Mul_3: u8[256] | F"));
    Assert.That(Of(Product + "public static int F(int n) { var s = (byte)n; var t = (byte)(n >> 8); return Mul(2, s) ^ Mul(2, t); }"), Is.EqualTo("Mul_2: u8[256] | F"), "the constant in front");
    Assert.That(Of(Product + "public static int F(int n) { var s = (byte)n; return Mul(2, s) ^ Mul(s, 2) ^ Mul(2, (byte)~s) ^ Mul((byte)~s, 2); }"), Is.EqualTo("Mul_2: u8[256], Mul_2_2: u8[256] | F"), "in front and behind");
    Assert.That(Of(Count + "public static int F(int n) { var s = (byte)n; return Ones(s) * 10 + Ones(255 - s & 255); }"), Is.EqualTo("Ones_table: u8[256] | F"), "no constant");
    Assert.That(Of("static int Low(int a, int b) { var r = 0; while (a > 0) { if (a > 9) r += b; a -= 7; } return r; } public static int F(int n) => Low(n & 63, -3) * 1000 + Low(n >> 6 & 63, -3);"), Is.EqualTo("Low_m3: i32[64] | F"), "a negative constant");
  });

  /// <summary>Test design 2.</summary>
  [TestCase(1, 2)]
  [TestCase(15, 16)]
  [TestCase(127, 128)]
  [TestCase(255, 256)]
  public void TheTable_EndsWithTheLargestArgument(int mask, int count)
    => Assert.That(Of(Count + $"public static int F(int n) => Ones(n & {mask}) * 10 + Ones(n >> 4 & 1);"), Is.EqualTo($"Ones_table: u8[{count}] | F"));

  /// <summary>Test design 2 and 6.</summary>
  [TestCase("Ones(n & 256) * 10 + Ones(n >> 4 & 256)", "257 numbers")]
  [TestCase("Mul((uint)n, 2) + Mul((uint)n + 1, 2)", "any number")]
  [TestCase("Ones((sbyte)(n & 127) >> 1) + Ones((short)n & 1023)", "one call too wide")]
  [TestCase("Mul((byte)n, (byte)(n >> 8)) + Mul((byte)(n >> 8), (byte)n)", "two arguments that are no constants")]
  public void AWideArgument_StaysOne(string value, string why) => Stays((value.Contains("Mul", StringComparison.Ordinal) ? Product : Count) + $"public static int F(int n) => {value};", why);

  /// <summary>Test design 2: the argument that may be negative.</summary>
  [Test]
  public void ANegativeArgument_StaysOne()
    => Stays("static int Up(int a) { var r = 0; while (a < 9) { if (a > 2) ++r; ++a; } return r; } public static int F(int n) => Up((sbyte)n) + Up(n % 4);", "below zero");

  /// <summary>Test design 3.</summary>
  [Test]
  public void OneCall_StaysOne() => Assert.Multiple(() => {
    Stays(Product + "public static int F(int n) => Mul((byte)n, 2);", "one call");
    Stays(Product + "public static int F(int n) => Mul((byte)n, 2) ^ Mul((byte)n, 3);", "one call for each constant");
    Stays(Product + "public static int F(int n) => Mul((byte)n, 2) ^ Mul(7, 2);", "one call and one of constants");
    Assert.That(Of(Product + "public static int F(int n) => Mul((byte)n, 2) ^ Mul((byte)(n + 1), 2) ^ Mul((byte)n, 3);"), Is.EqualTo("Mul_2: u8[256] | Mul, F"), "the function of the call that stays");
  });

  /// <summary>Test design 4.</summary>
  [TestCase("byte", "(byte)r", "u8")]
  [TestCase("ushort", "(ushort)(r * 200)", "u16")]
  [TestCase("uint", "r", "u8")]
  [TestCase("uint", "r * 70000", "u32")]
  [TestCase("ulong", "r * 5000000000UL", "u64")]
  [TestCase("ulong", "ulong.MaxValue - r", "u64")]
  [TestCase("long", "r * 70L", "u16")]
  [TestCase("long", "r - 1L", "i64")]
  [TestCase("sbyte", "(sbyte)(r - 3)", "i8")]
  [TestCase("int", "(int)r - 3", "i32")]
  public void TheElements_AreAsNarrowAsTheirNumbers(string type, string result, string element)
    => Assert.That(Of($"static {type} Of(uint a) {{ uint r = 0; while (a != 0) {{ if ((a & 1) != 0) ++r; a >>= 1; }} return {result}; }} public static ulong F(int n) => (ulong)Of((byte)n) * 31 + (ulong)Of((byte)(n >> 3));"), Is.EqualTo($"Of_table: {element}[256] | F"));

  /// <summary>Test design 5.</summary>
  [TestCase("static int S(int a) { var r = 0; for (var i = 1; i < 4; ++i) if (i != 2) r += 1000 / (a * i); return r; }", "a trap for 0")]
  [TestCase("static int S(int a) { var r = 0; for (var i = 1; i < 4; ++i) if (i != 2) r += 1000 / ((15 - a) * i); return r; }", "a trap for the last one")]
  [TestCase("static int S(int a) { var r = 0; for (var i = 0; i < 20000; ++i) if (i % 3 == a) ++r; return r; }", "too many steps")]
  [TestCase("static int _seen; static int S(int a) { var r = 0; while (a > 0) { if (a > 3) ++_seen; r += a--; } return r; }", "a write that is seen")]
  [TestCase("static int S(int a) { var r = 0.5; while (a > 0) { if (a > 3) r *= 1.5; --a; } return (int)System.Math.Sqrt(r); }", "a float")]
  [TestCase("static int H(int a) => (int)System.Math.Sqrt(a); static int S(int a) { var r = 0; while (a > 0) { if (a > 3) r += H(a); --a; } return r; }", "a float in what it calls")]
  [TestCase("static int S(int a) => a * a + 7;", "no loop")]
  [TestCase("static int S(int a) => a > 7 ? a * 3 : a;", "a branch without a loop")]
  [TestCase("static int S(int a) { var r = 0; for (var i = 0; i < 8; ++i) r ^= a << i & -(5 >> i & 1); return r; }", "a loop without a branch")]
  [TestCase("static double S(int a) { var r = 0; while (a > 0) { if (a > 3) ++r; --a; } return r; }", "no integer")]
  [TestCase("static int S(float a) { var r = 0; while (a > 0) { if (a > 3) ++r; --a; } return r; }", "no integer given")]
  public void AFunctionThatIsNoTable_IsCalled(string function, string why)
    => Stays(function + " public static int F(int n) => (int)S(n & 15) + (int)S(n >> 4 & 15);", why);

  /// <summary>Test design 1: a loop or a branch of any kind, also in what the function calls.</summary>
  [TestCase("static int S(int a) { var r = 0; do { r += a > 3 ? 2 : 1; } while (--a > 0); return r; }")]
  [TestCase("static int S(int a) { var r = 0; for (var i = a; i > 0; --i) switch (i) { case 2: r += 5; break; default: ++r; break; } return r; }")]
  [TestCase("static int H(int a) => a > 3 ? 2 : 1; static int S(int a) { var r = 0; while (a > 0) r += H(a--); return r; }")]
  public void ALoopWithABranch_IsATable(string function)
    => Assert.That(Of(function + " public static int F(int n) => S(n & 15) + S(n >> 4 & 15);"), Is.EqualTo("S_table: u8[16] | F"));

  /// <summary>Test design 4: the numbers a call passes, of every width.</summary>
  [TestCase("sbyte", 127)]
  [TestCase("byte", 255)]
  [TestCase("short", 255)]
  [TestCase("ushort", 255)]
  [TestCase("uint", 255)]
  [TestCase("long", 255)]
  [TestCase("ulong", 255)]
  public void AnArgument_MayBeOfAnyWidth(string type, int mask)
    => Assert.That(Of($"static int S({type} a, {type} b) {{ var r = 0; for (var i = 0; i < 9; ++i) {{ if ((a >> i & 1) != 0) r += (int)b; }} return r; }} public static int F(int n) => S(({type})(n & {mask}), 7) + S(({type})(n >> 4 & {mask}), 7);"), Is.EqualTo($"S_7: u8[{mask + 1}] | F"));

  /// <summary>Test design 2: one call that stands in two places, behind other numbers of its variable.</summary>
  [TestCase(15, 63, "Ones_table[64]")]
  [TestCase(63, 15, "Ones_table[64]")]
  [TestCase(15, 1023, "")]
  [TestCase(1023, 15, "")]
  public void ACallInTwoPlaces_HasTheNumbersOfBoth(int first, int second, string table) {
    var ones = ImportCSharp($"public static class T {{ {Count} public static int F(int n) => Ones(n); }}").Functions.Single(function => function.Name == "Ones");
    var (n, x, r) = (L("n", IrType.I32), L("x", IrType.I32), L("r", IrType.I32));
    var call = new IrCall("Ones", IrType.I32, [R(x)]);
    var module = new IrModule("M", [ones, Function("F", true, IrType.I32, [n],
      new IrDeclare(x, Bin(IrBinaryOp.And, R(n), I(first))), new IrDeclare(r, call),
      new IrAssign(x, Bin(IrBinaryOp.And, R(n), I(second))), new IrReturn(Bin(IrBinaryOp.Add, R(r), call)))], []);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppLookupTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(string.Join(", ", changed.Constants.Select(constant => $"{constant.Name}[{constant.Values.Count}]")), Is.EqualTo(table));
      foreach (var number in _numbers)
        Assert.That(Ran(changed, number), Is.EqualTo(Ran(module, number)), $"F({number})");
    });
  }

  /// <summary>Test design 7.</summary>
  [Test]
  public void AnArgument_IsEvaluatedOnce()
    => Assert.That(Of(Product + "public static int F(int n) { var i = n; var r = Mul((uint)(i++ & 255), 2) * 1000; return r + Mul((uint)(i++ & 255), 2) + i - n; }"), Is.EqualTo("Mul_2: u8[256] | F"));

  /// <summary>Test design 8.</summary>
  [Test]
  public void ATakenName_HasANumberBehindIt()
    => Assert.That(Of(Product + "static int Mul_2(int a) => Mul_2_2(a) + 1; static int Mul_2_2(int a) => a * 3; public static int F(int n) => Mul((byte)n, 2) ^ Mul((byte)(n >> 1), 2) ^ Mul_2(n & 7);"), Is.EqualTo("Mul_2_3: u8[256] | Mul_2, Mul_2_2, F"));

  /// <summary>Test design 8.</summary>
  [Test]
  public void APublicFunction_Stays()
    => Assert.That(Of(Product.Replace("static byte Mul", "public static byte Mul", StringComparison.Ordinal) + "public static int F(int n) => Mul((byte)n, 2) ^ Mul((byte)(n >> 1), 2);"), Is.EqualTo("Mul_2: u8[256] | Mul, F"));

  /// <summary>Test design 8: the notices name the code of a library.</summary>
  [Test]
  public void AFunctionOfALibrary_IsCalled() {
    var module = ImportCSharp($"public static class T {{\n{Count}public static int F(int n) => Ones(n & 7) * 10 + Ones(n >> 3 & 7);\n}}\n");
    module = module with { Implementations = [("Ones", "popcount")] };
    Assert.That(CppLookupTables.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 9.</summary>
  [TestCase(OptimizationLevel.Default, "", true)]
  [TestCase(OptimizationLevel.Default, "O0350", false)]
  [TestCase(OptimizationLevel.None, "", false)]
  public void ThePart_IsSwitchedWithItsRule(OptimizationLevel level, string disabled, bool isTable) {
    var module = ImportCSharp($"public static class T {{\n{Product}public static int F(int n) => Mul((byte)n, 2) ^ Mul((byte)(n >> 1), 2);\n}}\n");
    var passes = TargetPassOptions.Default with { Level = level, Disabled = new HashSet<string> { disabled } };
    var legalized = CppEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), CppProfile.Cpp20, passes: passes);
    Assert.Multiple(() => {
      Assert.That(CppEmitter.LookupTables.Id, Is.EqualTo("O0350"));
      Assert.That(legalized.Constants.Any(table => table.Name == "Mul_2"), Is.EqualTo(isTable));
      Assert.That(Ran(legalized, 0x57), Is.EqualTo(Ran(module, 0x57)));
    });
  }

  /// <summary>A few factors, and the product by one of them that a number chooses.</summary>
  private const string Factors = "static readonly int[] W = { 2, 3, 19, 1 }; ";

  /// <summary>Test design 1 of #4743.</summary>
  [TestCase("Mul((uint)W[n >> 8 & 3], (byte)n)", "Mul_W: u8[1024]")]
  [TestCase("Mul((byte)n, (uint)W[n >> 8 & 3])", "Mul_W: u8[1024]")]
  [TestCase("Mul((uint)W[n >> 8 & 3], (byte)n) ^ Mul((byte)n, (uint)W[n >> 9 & 3])", "Mul_W: u8[1024], Mul_W_2: u8[1024]")]
  [TestCase("Mul((uint)W[n >> 8 & 3], (uint)n & 15)", "Mul_W: u8[64]")]
  [TestCase("Mul((uint)W[n >> 8 & 3], (uint)n & 15) ^ Mul((uint)W[n & 1], (uint)n >> 4 & 63)", "Mul_W: u8[256]")]
  public void AnElementOfAFewNumbers_IsARow(string value, string tables)
    => Assert.That(Of(Factors + Product + $"public static int F(int n) => {value};"), Is.EqualTo($"W: i32[4], {tables} | F"));

  /// <summary>Test design 1 of #4743: FIPS 197, section 4.2, {57}·{02} = {ae} and {57}·{13} = {fe}.</summary>
  [Test]
  public void TheRows_AreInTheOrderOfTheTable() {
    var table = Run(Factors + Product + "public static int F(int n) => Mul((uint)W[n >> 8 & 3], (byte)n);").Constants[^1];
    Assert.That(new[] { 0x57, 2 * 256 + 0x57, 3 * 256 + 0x57 }.Select(index => table.Values[index]), Is.EqualTo(new long[] { 0xae, 0xfe, 0x57 }));
  }

  /// <summary>Test design 2 of #4743.</summary>
  [TestCase(1, 1, false)]
  [TestCase(1, 2, false)]
  [TestCase(2, 2, true)]
  [TestCase(16, 16, true)]
  [TestCase(17, 16, false)]
  public void ATable_HasAtMostSixteenRows(int count, int chosen, bool isTable) {
    var body = $"static readonly byte[] W = {{ {string.Join(", ", Enumerable.Range(3, count))} }}; {Product}public static int F(int n) => Mul(W[n >> 8 & {chosen - 1}], (byte)n);";
    if (isTable)
      Assert.That(Of(body), Is.EqualTo($"W: u8[{count}], Mul_W: u8[{count * 256}] | F"));
    else
      Stays(body, $"{count} rows");
  }

  /// <summary>Test design 3, 4 and 5 of #4743.</summary>
  [TestCase("Mul((uint)W[n >> 8 & 3], (uint)n & 256)", "257 numbers")]
  [TestCase("Mul((uint)W[n >> 8 & 3], (uint)n)", "any number")]
  [TestCase("Mul((uint)W[n >> 8 & 7], (byte)n)", "an index that may be behind the table")]
  [TestCase("Mul((uint)W[(n >> 8 & 3) - 1], (byte)n)", "an index that may be below zero")]
  [TestCase("Mul((uint)W[2], (byte)n)", "one element")]
  [TestCase("Mul((uint)W[n >> 8 & 3], (byte)n) ^ Mul((byte)n, (byte)(n >> 8))", "two numbers", "Mul, F")]
  [TestCase("Mul((uint)W[n >> 8 & 3] + 1, (byte)n)", "a sum with an element")]
  public void AnotherArgument_IsPassed(string value, string why, string left = "") {
    var body = Factors + Product + $"public static int F(int n) => {value};";
    if (left.Length == 0)
      Stays(body, why);
    else
      Assert.That(Of(body), Does.EndWith($"| {left}"), why);
  }

  /// <summary>Test design 4 of #4743: an index a loop counts to the end of the table, and one behind it.</summary>
  [TestCase(4, true)]
  [TestCase(5, false)]
  public void AnIndexOfALoop_IsInsideTheTable(int end, bool isTable) {
    var body = Factors + Product + $"public static int F(int n) {{ var r = 0; for (var k = 0; k < {end}; ++k) r = r * 256 + Mul((uint)W[k], (byte)n); return r; }}";
    if (isTable)
      Assert.That(Of(body), Is.EqualTo("W: i32[4], Mul_W: u8[1024] | F"));
    else
      Stays(body, "one behind the table");
  }

  /// <summary>Test design 5 of #4743.</summary>
  [Test]
  public void TwoElements_AreARowAndANumber()
    => Assert.That(Of("static readonly byte[] S = { 7, 200, 9, 255 }; " + Factors + Product + "public static int F(int n) => Mul((uint)W[n & 3], S[n >> 2 & 3]);"), Does.Contain("Mul_W: u8[1024]"));

  /// <summary>Test design 6 of #4743.</summary>
  [Test]
  public void EachElement_IsComputedWithItsSign() => Assert.Multiple(() => {
    const string sum = "static int S(int d, int a) { var r = 0; for (var i = 1; i < 4; ++i) if (i != 2) r += 1000 / (d * i) + a; return r; } public static int F(int n) => S(W[n >> 4 & 1], n & 15);";
    Assert.That(Of("static readonly int[] W = { -7, 5 }; " + sum), Is.EqualTo("W: i32[2], S_W: i32[32] | F"), "a negative element");
    Assert.That(Of("static readonly sbyte[] W = { -7, 5 }; " + sum), Is.EqualTo("W: i8[2], S_W: i32[32] | F"), "a negative element that is widened");
    Stays("static readonly int[] W = { 5, 0 }; " + sum, "a trap for an element");
  });

  /// <summary>Test design 6 of #4743: an element is what the conversions in front of the function leave of it.</summary>
  [Test]
  public void AnElementThatIsCut_HasATableOfItsOwn()
    => Assert.That(Of("static readonly int[] W = { 258, -3 }; static int S(long d, int a) { var r = 0; while (a > 0) { if (a > 3) r += (int)(d % 1000); --a; } return r; } public static int F(int n) => S((byte)W[n >> 4 & 1], n & 15) ^ S((uint)W[n >> 4 & 1], n & 15) ^ S(W[n >> 4 & 1], n & 15);"), Is.EqualTo("W: i32[2], S_W: u16[32], S_W_2: u16[32], S_W_3: i32[32] | F"));

  /// <summary>Test design 7 of #4743.</summary>
  [Test]
  public void ConstantsAndOtherTables_HaveTheirOwn() => Assert.Multiple(() => {
    const string scaled = "static int S(int d, int a, int c) { var r = 0; while (a > 0) { if (a > 3) r += d; r += c; --a; } return r; } ";
    Assert.That(Of(Factors + scaled + "public static int F(int n) => S(W[n >> 4 & 3], n & 15, 5) * 1000 + S(W[n >> 4 & 3], n & 15, -6);"), Is.EqualTo("W: i32[4], S_W_5: u16[64], S_W_m6: i32[64] | F"), "a third argument");
    Assert.That(Of("static readonly int[] U = { 9, 8 }; " + Factors + Product + "public static int F(int n) => Mul((uint)W[n >> 8 & 3], (byte)n) ^ Mul((uint)U[n >> 8 & 1], (byte)n);"), Does.EndWith("Mul_W: u8[1024], Mul_U: u8[512] | F"), "two tables");
  });

  /// <summary>Test design 8 of #4743.</summary>
  [TestCase("Mul((uint)W[i++ & 3], (uint)(i++ & 255))")]
  [TestCase("Mul((uint)(i++ & 255), (uint)W[i++ & 3])")]
  public void TheArguments_AreEvaluatedOnceInOrder(string call)
    => Assert.That(Of(Factors + Product + $"public static int F(int n) {{ var i = n; var r = {call} * 1000; return r + i - n; }}"), Is.EqualTo("W: i32[4], Mul_W: u8[1024] | F"));

  /// <summary>Test design 9 of #4743.</summary>
  [TestCase("", false)]
  [TestCase(" + W[n & 3]", true)]
  public void ATableNothingReads_IsLeftOut(string read, bool isWritten) {
    var cpp = CppEmitter.Emit(CppEmitter.Legalize(ImportCSharp($"public static class T {{\n{Factors}{Product}public static int F(int n) => Mul((uint)W[n >> 8 & 3], (byte)n){read};\n}}\n"), () => throw new InvalidOperationException("no library is needed"), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(cpp, Does.Contain("ply_c_mul_w[(((n >> 8) & 3) * 256) + "));
      Assert.That(cpp.Contains("ply_c_w =", StringComparison.Ordinal), Is.EqualTo(isWritten));
    });
  }

}
