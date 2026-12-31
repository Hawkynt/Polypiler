using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The tables a module computes from constants when it is loaded (#4656) are constants. The oracle of the values is the
/// program itself: each index is read from the table and from an array the same function, compiled by g++, makes at run time.
/// </summary>
[TestFixture]
public sealed class CppComputedTableTests {

  /// <summary>Test design 1, 3 and 6: every type of element, a table of another table and of a text, every index around the bounds.</summary>
  private const string Computed = """
    using System;
    public static class Computed {
      private static uint[] _words = Words(8, 0x9E3779B9u);
      private static byte[] _bytes = Bytes("00017f80ff10a5");
      private static byte[] _box = { 3, 0, 2, 1 };
      private static int[] _inverse = Inverted(_box);
      private static ulong[] _wide = Wide(5);
      private static long[] _longs = Signed(5);
      private static double[] _reals = Reals(6);
      private static float[] _singles = Singles(4);
      private static bool[] _truths = Truths(7);
      private static int[] _once = Squares(6), _twice = Doubled(_once, 1u);
      private static uint[] Words(int n, uint k) { var t = new uint[n]; for (var i = 0; i < n; ++i) t[i] = (uint)(i + 1) * k; return t; }
      private static byte[] Bytes(string s) { var t = new byte[s.Length / 2]; for (var i = 0; i < t.Length; ++i) t[i] = (byte)(Digit(s[2 * i]) * 16 + Digit(s[2 * i + 1])); return t; }
      private static int Digit(char c) => c <= '9' ? c - '0' : c - 'a' + 10;
      private static int[] Inverted(byte[] box) { var t = new int[box.Length]; for (var i = 0; i < t.Length; ++i) t[box[i]] = i; return t; }
      private static ulong[] Wide(int n) { var t = new ulong[n]; for (var i = 0; i < n; ++i) t[i] = ulong.MaxValue - (ulong)i; return t; }
      private static long[] Signed(int n) { var t = new long[n]; for (var i = 0; i < n; ++i) t[i] = long.MinValue + i; return t; }
      private static double[] Reals(int n) { var t = new double[n]; for (var i = 0; i < n; ++i) t[i] = i == 5 ? -0.0 : 1.0 / (i - 1); return t; }
      private static float[] Singles(int n) { var t = new float[n]; for (var i = 0; i < n; ++i) t[i] = 0.1f * i; return t; }
      private static bool[] Truths(int n) { var t = new bool[n]; for (var i = 0; i < n; ++i) t[i] = i % 3 == 0; return t; }
      private static int[] Squares(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * i; return t; }
      private static int[] Doubled(int[] a, uint by) { var t = new int[a.Length]; for (var i = 0; i < t.Length; ++i) t[i] = a[i] << (int)by; return t; }
      public static uint Word(int i) => _words[i] ^ Words(8, 0x9E3779B9u)[i];
      public static int Byte(int i) => _bytes[i] - Bytes("00017f80ff10a5")[i];
      public static int Box(int i) => _inverse[_box[i]] - i;
      public static ulong WideAt(int i) => _wide[i] ^ Wide(5)[i];
      public static long SignedAt(int i) => _longs[i] ^ Signed(5)[i];
      public static long Real(int i) => BitConverter.DoubleToInt64Bits(_reals[i]) ^ BitConverter.DoubleToInt64Bits(Reals(6)[i]);
      public static int Single(int i) => BitConverter.SingleToInt32Bits(_singles[i]) ^ BitConverter.SingleToInt32Bits(Singles(4)[i]);
      public static int Truth(int i) => _truths[i] == Truths(7)[i] ? 0 : 1;
      public static int Twice(int i) => _twice[i] - 2 * i * i;
      public static int Known(int i) { var s = 0u; for (var k = 0; k < _words.Length; ++k) s += _words[k]; return (int)(s % 1000u) + i; }
    }
    """;

  [Test, Category("Slow")]
  public void ATableComputedFromConstants_IsAConstant([Values] CppStandard standard) {
    var source = Check(Computed, standard);
    Assert.Multiple(() => {
      foreach (var table in new[] { "std::uint32_t, 8> ply_g_words", "std::uint8_t, 7> ply_g_bytes", "std::uint8_t, 4> ply_g_box", "std::int32_t, 4> ply_g_inverse", "std::uint64_t, 5> ply_g_wide", "std::int64_t, 5> ply_g_longs", "double, 6> ply_g_reals", "float, 4> ply_g_singles", "bool, 7> ply_g_truths" })
        Assert.That(source, Does.Contain($"constexpr std::array<{table} = {{"));
      Assert.That(source, Does.Contain("ply_g_inverse = {1, 3, 2, 0};"));
      // It might be the array it is given, which has the same type.
      Assert.That(source, Does.Contain("ply_g_twice = doubled(ply_g_once, 1u);"));
      Assert.That(source, Does.Contain("+= ply_g_words[k]").Or.Contain("ply_g_words[k];"));
    });
  }

  private const string Filler = "private static int[] Made(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3; return t; } ";

  /// <summary>A slice of a computed table is a view of the constant where it is only read (#4592), and a copy where it is written.</summary>
  [Test, Category("Slow")]
  public void ASliceOfAComputedTable_IsAViewOfTheConstant([Values] CppStandard standard) {
    var source = Check($$"""
      using System;
      public static class Parts {
        {{Filler}}
        private static int[] _t = Made(8);
        public static int Read(int n) { var part = _t.AsSpan(n, 3).ToArray(); return part[0] * 100 + part[1] * 10 + part[2] + part.Length; }
        public static int Written(int n) { var copy = _t.AsSpan(1, 3).ToArray(); copy[0] = n; return copy[0] * 10 + _t[1]; }
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("constexpr std::array<std::int32_t, 8> ply_g_t = {0, 3, 6, 9, 12, 15, 18, 21};"));
      Assert.That(source, Does.Match(@"[Ss]pan<const std::int32_t> part = "));
      Assert.That(source, Does.Contain("std::vector<std::int32_t> copy = "));
    });
  }

  /// <summary>Test design 4 and 5: what may write the array or keep it, and what is no value of its own.</summary>
  [TestCase("private static int[] _t = Made(8); public static int F(int n) { _t[n] = 9; return _t[1]; }", TestName = "Written")]
  [TestCase("private static int[] _t = Made(8); public static int[] F(int n) => _t;", TestName = "Returned")]
  [TestCase("private static int[] _t = Made(8); private static void Set(int[] a) { a[0]++; } public static int F(int n) { Set(_t); return _t[n]; }", TestName = "GivenToAWriter")]
  [TestCase("private static int[] _t = Made(0); public static int F(int n) => _t.Length + n;", TestName = "Empty")]
  [TestCase("private static int[] _t = Made(-1); public static int F(int n) => _t[n];", TestName = "Throwing")]
  [TestCase("private static int[] _t = Long(9000000); private static int[] Long(int n) { var t = new int[2]; for (var i = 0; i < n; ++i) t[i & 1] += i; return t; } public static int F(int n) => _t[n];", TestName = "TooManySteps")]
  [TestCase("private static byte[] _s = { 1, 2 }; private static int[] _t = Changed(_s); private static int[] Changed(byte[] a) { a[0] = 7; return new[] { a[1] * 2, 4 }; } public static int F(int n) => _t[n] + _s[0];", TestName = "ChangingAnother")]
  [TestCase("private static byte[] _s = { 1, 2 }; private static int _u = Changed(_s); private static int[] _t = Sum(_s); private static int Changed(byte[] a) { a[0] = 7; return 1; } private static int[] Sum(byte[] a) => new[] { a[0] + a[1], 4 }; public static int F(int n) => _t[n] + _u;", TestName = "OfOneThatIsChanged")]
  public void AnotherArray_IsMadeWhenTheProgramStarts(string members) {
    var module = ImportCSharp($"using System; public static class C {{ {Filler}{members} }}");
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>Test design 4: a variable that is given another list, by a function or by a function value.</summary>
  [TestCase("export function f(n) { if (n > 3) T = made(9); return T[n & 7]; }")]
  [TestCase("export function f(n) { const g = () => { T = made(9); }; if (n > 3) g(); return T[n & 7]; }")]
  public void AVariableGivenAnotherList_KeepsItsFunction(string function) {
    var module = JavaScriptFrontend.Import("m.js", "function made(n) { const t = []; for (let i = 0; i < n; i++) t.push(i * n); return t; }\nlet T = made(8);\n" + function).Module!;
    Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
  }

  /// <summary>A static field stays as its class declares it, with what its first value reads; a variable that is assigned beside a table still is.</summary>
  [Test]
  public void AStaticField_KeepsItsFunction() {
    var module = ImportCSharp("""
      public sealed class Box {
        public static int[] Own = Made(3);
        public static int At(int n) => Own[n];
        public static int[] Made(int n) { var t = new int[n]; for (var i = 0; i < n; ++i) t[i] = i * 3; return t; }
      }
      """);
    Assert.Multiple(() => {
      Assert.That(module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields), Is.Not.Empty);
      Assert.That(CppComputedTables.Run(module), Is.SameAs(module));
    });
  }

  [Test]
  public void AVariableAssignedBesideATable_IsAssigned() {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = Made(4); private static int _n; public static int F(int n) {{ _n = n; return _t[_n] + _n; }} }}");
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(computed.Globals.Count(global => CppTables.Elements(global.Initializer) is not null), Is.EqualTo(1));
      Assert.That(Eval(computed, "F", 3), Is.EqualTo(12));
    });
  }

  /// <summary>Test design 2: the most elements, one more, and one more made from a text of as many characters.</summary>
  [TestCase("Made(1024)", true)]
  [TestCase("Made(1025)", false)]
  [TestCase("OfText(\"TEXT\"); private static int[] OfText(string s) => Made(s.Length)", true)]
  public void ALongTable_IsWrittenDownWhereItsTextIsAsLong(string first, bool isWritten) {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = {first.Replace("TEXT", new string('x', CppComputedTables.Limit + 1))}; public static int F(int n) => _t[n]; }}");
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(CppTables.Elements(computed.Globals.Single().Initializer), isWritten ? Has.Count.GreaterThanOrEqualTo(CppComputedTables.Limit) : Is.Null);
      Assert.That(computed.Functions.Select(function => function.Name), isWritten ? Is.EqualTo(new[] { "F" }) : Has.Some.EqualTo("Made"));
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
    });
  }

  [Test]
  public void AListOfJavaScript_IsATable() {
    var module = JavaScriptFrontend.Import("m.js", """
      function words(text) { const t = []; for (let i = 0; i < text.length; i += 8) t.push(parseInt(text.substring(i, i + 8), 16) >>> 0); return t; }
      const K = words("428a2f9871374491");
      export function f(n) { return K[n & 1]; }
      """).Module!;
    // What another first value reads of the table is read of the new one.
    var table = module.Globals.Single();
    var second = new IrGlobal("second", table.Type.Element!, new IrCollection(IrCollectionOp.ListGet, table.Type.Element!, [new IrGlobalRef(table), I(1)]));
    module = module with { Globals = [table, second], Functions = [.. module.Functions, Function("g", second.Type, [], new IrReturn(new IrGlobalRef(second)))] };
    var computed = CppComputedTables.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(computed), Is.Empty);
      Assert.That(CppTables.Elements(computed.Globals[0].Initializer), Has.Count.EqualTo(2));
      Assert.That(Eval(computed, "f", 1), Is.EqualTo(Eval(module, "f", 1)));
      Assert.That(Eval(computed, "g"), Is.EqualTo(Eval(module, "g")));
      Assert.That(CppComputedTables.Run(computed), Is.SameAs(computed));
    });
  }

  [Test]
  public void TheComputedTables_AreAnOptionOfTheLegalization() {
    var module = ImportCSharp($"public static class C {{ {Filler}private static int[] _t = Made(4); public static int F(int n) => _t[n]; }}");
    bool Calls(TargetPassOptions? passes) => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes).Functions.Any(function => function.Name == "Made");
    Assert.Multiple(() => {
      Assert.That(CppEmitter.ComputedTables.Id, Is.EqualTo("O0002"));
      Assert.That(Calls(null), Is.False);
      Assert.That(Calls(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0002" } }), Is.True);
      Assert.That(Calls(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.True);
    });
  }

}
