using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The fields that only hold a table (#4563): each is a constant of its class, declared in the header, and the values are
/// those of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppFieldTableTests {

  private const string Tables = """
    using System;
    public static class Holds {
      private sealed class Given { private readonly uint[] _t; public Given() { this._t = new uint[] { 7u, 11u, uint.MaxValue }; } public uint At(int i) => this._t[i]; }
      private sealed class First { private readonly byte[] _t = { 0, 128, 255 }; public int At(int i) => this._t[i] + this._t.Length; }
      private sealed class Called { private uint[] _t; public Called() { this.Init(); } private void Init() { this._t = new uint[] { 1u, 2u, 3u }; } public uint At(int i) => this._t[i]; }
      private sealed class Chained { private readonly int[] _t; private readonly int _k; public Chained() : this(5) { } public Chained(int k) { this._t = new int[] { 4, -5, 6 }; this._k = k; } public int At(int i) => this._t[i] * this._k; }
      private sealed class Again { private int[] _t = { 9, 8, 7 }; private int _n; public void Reset() { this._t = new int[] { 9, 8, 7 }; this._n++; } public int At(int i) { this.Reset(); return this._t[i] + this._n; } }
      private sealed class Rows { private readonly int[][] _t = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } }; public int At(int i) { var r = this._t[1]; return this._t[0][i] * 10 + r[i]; } }
      private sealed class Reals { private readonly double[] _t = { 0.5, -0.0, double.PositiveInfinity, double.NegativeInfinity }; public long At(int i) => BitConverter.DoubleToInt64Bits(this._t[i]); }
      private sealed class None { private readonly int[] _t = { }; public int At(int i) { var s = i; foreach (var x in this._t) s += x; return s + this._t.Length; } }
      private sealed class Loops { private readonly int[] _t = { 3, 5, 8 }; public int At(int i) { var s = 0; foreach (var x in this._t) s = s * 7 + x; for (var k = 0; k < this._t.Length; ++k) s += this._t[k]; return s + i; } }
      private sealed class Copies { private readonly uint[] _t = { 21u, 22u, 23u }; public uint At(int i) { var d = (uint[])this._t.Clone(); d[0] = 1u; return d[i] + this._t[0]; } }
      private sealed class Views { private readonly uint[] _t = { 31u, 32u, 33u }; public uint At(int i) { ReadOnlySpan<uint> v = this._t; return v[i] + new ReadOnlySpan<uint>(this._t, 1, 2)[0]; } }
      private sealed class Passes { private readonly uint[] _t = { 41u, 42u, 43u }; private static uint Look(uint[] t, int i) => t[i]; private uint Mine(uint[] t, int i) => t[i]; public uint At(int i) => Look(this._t, i) + this.Mine(this._t, 0); }
      private sealed class Later { private readonly uint[] _t = { 51u, 52u, 53u }; public uint At(int i) { Func<int, uint> f = x => this._t[x]; return f(i); } }
      private sealed class Checks { private readonly uint[] _t; public Checks(int i) { if (i > 100) throw new ArgumentException("i"); var s = 0; for (var k = 0; k < i; ++k) s += k; this.S = s; this._t = new uint[] { 61u, 62u, 63u }; } public int S; public uint At(int i) => this._t[i] + (uint)this.S; }
      private sealed class Capital { public readonly uint[] SBOX_2 = { 71u, 72u, 73u }; public uint At(int i) => this.SBOX_2[i]; }
      private class Above { private readonly int[] _t = { 81, 82, 83 }; public int Up(int i) => this._t[i]; }
      private sealed class Below : Above { private readonly int[] _below = { 91, 92, 93 }; public int At(int i) => this._below[i] - this.Up(i); }
      private sealed class Empty { private uint[] _t; public Empty() { this._t = null; this.Init(); } private void Init() { this._t = new uint[] { 95u, 96u, 97u }; } public uint At(int i) => this._t[i]; }
      private sealed class Sets { private int[] _t; private int _n; private int[] _key; public Sets() { this.SetKey(null); this._t = new int[] { 6, 5, 4 }; this.SetKey(new int[] { 2 }); } private void SetKey(int[] k) { if (k == null) { this._n = 9; return; } this._key = k; this._n = this._t[k[0]]; } public int At(int i) => this._t[i] * 10 + this._n + this._key[0]; }
      public static int OfSets(int i) => new Sets().At(i);
      public static uint OfEmpty(int i) => new Empty().At(i);
      public static uint OfGiven(int i) => new Given().At(i);
      public static int OfFirst(int i) => new First().At(i);
      public static uint OfCalled(int i) => new Called().At(i);
      public static int OfChained(int i) => new Chained().At(i);
      public static int OfAgain(int i) { var a = new Again(); a.Reset(); return a.At(i); }
      public static int OfRows(int i) => new Rows().At(i);
      public static long OfReals(int i) => new Reals().At(i);
      public static int OfNone(int i) => new None().At(i);
      public static int OfLoops(int i) => new Loops().At(i);
      public static uint OfCopies(int i) => new Copies().At(i);
      public static uint OfViews(int i) => new Views().At(i);
      public static uint OfPasses(int i) => new Passes().At(i);
      public static uint OfLater(int i) => new Later().At(i);
      public static uint OfChecks(int i) => new Checks(i).At(i);
      public static uint OfCapital(int i) => new Capital().At(i);
      public static int OfBelow(int i) => new Below().At(i);
    }
    """;

  /// <summary>Test design 1, 2 and 3: every way to give the table and every kind of read, every index around the bounds.</summary>
  [Test, Category("Slow")]
  public void AFieldThatOnlyHoldsATable_IsAConstantOfItsClass([Values] CppStandard standard) {
    var (header, source) = Check(Tables, standard);
    Assert.Multiple(() => {
      Assert.That(Regex.Count(header, "\n  static constexpr std::array<"), Is.EqualTo(19), header);
      Assert.That(header, Does.Contain("  static constexpr std::array<std::uint32_t, 3> t = {7u, 11u, 4294967295u};"));
      Assert.That(header, Does.Contain("  static constexpr std::array<std::array<std::int32_t, 3>, 2> t = {{{1, 2, 3}, {4, 5, 6}}};"));
      Assert.That(header, Does.Contain("  static constexpr std::array<std::uint32_t, 3> sbox_2 = {71u, 72u, 73u};"));
      Assert.That(header, Does.Contain("#include <array>").And.Contain("#include <limits>"));
      Assert.That(source, Does.Contain("Given::t").And.Not.Contain("this->t"));
    });
  }

  /// <summary>Test design 4 and 5: any other use, and a read that may come before the table is given, keeps the field.</summary>
  [TestCase("private readonly uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { this._t[0] = 5u; return this._t[i]; }", TestName = "a written element")]
  [TestCase("private readonly uint[] _t = { 7u, 11u, 13u }; public uint[] All() => this._t; public uint At(int i) => this.All()[i];", TestName = "returned")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) => this._t == null ? 1u : this._t[i];", TestName = "compared with null")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { if (i > 1) this._t = new uint[] { 1u, 2u, 3u }; return this._t[i]; }", TestName = "two tables")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { if (i > 1) this._t = null; return i > 1 ? 3u : this._t[i]; }", TestName = "given nothing")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { this._t = new uint[] { (uint)i, 2u, 3u }; return this._t[i]; }", TestName = "given another array")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { var b = new Box(); return b._t[i]; }", TestName = "read through another object")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; public uint At(int i) { var b = new Box(); b._t = new uint[] { 7u, 11u, 13u }; return this._t[i]; }", TestName = "given through another object")]
  [TestCase("public uint[] Table = { 7u, 11u, 13u }; public uint At(int i) => this.Table[i];", TestName = "a public name in small letters")]
  [TestCase("public uint[] _1 { get; } = { 7u, 11u, 13u }; public uint At(int i) => this._1[i];", TestName = "a property")]
  [TestCase("private uint[][] _t = { new[] { 7u, 11u, 13u }, new[] { 1u } }; public uint At(int i) => this._t[0][i];", TestName = "rows of two lengths")]
  [TestCase("private uint[] _t; public void Late() { this._t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) { this.Late(); return this._t[i]; }", TestName = "no constructor gives it")]
  [TestCase("private readonly uint[] _t; public Box() { if (N > 0) this._t = new uint[] { 7u, 11u, 13u }; } public static int N = 1; public uint At(int i) => this._t[i];", TestName = "given on a condition")]
  [TestCase("private readonly uint[] _t; public Box() { if (N > 3) return; this._t = new uint[] { 7u, 11u, 13u }; } public static int N = 1; public uint At(int i) => this._t[i];", TestName = "returned before it")]
  [TestCase("private uint[] _t; private uint _u; public Box() { if (N > 3) this._u = this.At(0); this._t = new uint[] { 7u, 11u, 13u }; } public static int N = 1; public uint At(int i) => this._t[i] + this._u;", TestName = "read by a call before it")]
  [TestCase("private uint[] _t; private uint _u; public Box() { if (N > 3) this._u = this._t[0]; this._t = new uint[] { 7u, 11u, 13u }; } public static int N = 1; public uint At(int i) => this._t[i] + this._u;", TestName = "read before it")]
  [TestCase("private uint[] _t; public static Func<int> F = () => 1; private int _u; public Box() { this._u = F(); this._t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) => this._t[i] + (uint)this._u;", TestName = "behind the call of a value")]
  [TestCase("private uint[] _t; public Box() { this._t = new uint[] { 7u, 11u, 13u }; } public Box(int k) { } public uint At(int i) => this._t[i];", TestName = "a constructor without it")]
  [TestCase("private uint[] _t; public Box() { this.Turn(3); } private void Turn(int k) { if (k > 0) this.Turn(k - 1); else this._t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) => this._t[i];", TestName = "a method that calls itself")]
  [TestCase("private uint[] _t; public Box() { this._t = new uint[] { 7u, 11u, 13u }; if (N > 0) return; this._t = null; } public static int N = 1; public uint At(int i) => this._t[i];", TestName = "given nothing behind it")]
  [TestCase("private uint[] _t; private uint _n; public Box() { if (N > 3) this.SetKey(null); this._t = new uint[] { 7u, 11u, 13u }; } public static int N = 1; private void SetKey(uint[] k) { if (k == null) { this._n = this._t[0]; return; } this._n = k[0]; } public uint At(int i) => this._t[i] + this._n;", TestName = "read where the argument is missing")]
  [TestCase("private uint[] _t; private uint _n; public Box() { this.Set(null); this._t = new uint[] { 7u, 11u, 13u }; } private void Set(uint[] k) { if (this._n > 3u) { this._n = this._t[0]; return; } this._n = 1u; } public uint At(int i) => this._t[i] + this._n;", TestName = "read under another condition")]
  [TestCase("private uint[] _t; private static Box B; public Box() { if (B != null) this._u = 1u; Box other = B ?? this; other._t = null; this._t = new uint[] { 7u, 11u, 13u }; B = this; } private uint _u; public uint At(int i) { var second = new Box(); return second._u + this._t[i]; }", TestName = "another object is given nothing")]
  [TestCase("private uint[] _t; public Box() { this.Init(); } private void Init() { this._t = null; this._t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) => this._t[i];", TestName = "given nothing by a method")]
  [Category("Slow")]
  public void AFieldWithAnotherUse_StaysAField(string members) {
    var (header, _) = Check($$"""
      using System;
      public static class Keeps {
        private sealed class Box { {{members}} }
        public static uint F(int i) => new Box().At(i);
      }
      """, CppStandard.Cpp20);
    Assert.That(header, Does.Not.Contain("static constexpr"));
  }

  /// <summary>Test design 4: the fields of a record are compared and stay what they are.</summary>
  [Test]
  public void AFieldOfARecord_StaysAField() {
    var module = Legalize(ImportCSharp("public sealed record Box(int N) { private readonly uint[] _t = { 7u, 11u, 13u }; public uint At(int i) => this._t[i]; }"), CppProfile.Cpp20);
    Assert.That(Files(module, CppProfile.Cpp20).Header, Does.Not.Contain("static constexpr"));
  }

  /// <summary>Test design 4 and 5: a volatile field, a class whose constructor another one skips, one without a constructor, a method the constructor calls that another class overrides, and names the module has already.</summary>
  [TestCase("plain", true)]
  [TestCase("named", true)]
  [TestCase("volatile", false)]
  [TestCase("skipped", false)]
  [TestCase("unmade", false)]
  [TestCase("global", false)]
  [TestCase("virtual", true)]
  [TestCase("override", false)]
  public void AFieldOfAClassOfTheModule_IsAConstantWhereEachObjectHasIt(string kind, bool isConstant) {
    var array = IrType.Array(IrType.I32);
    var field = new IrField("_t", array, false) { IsVolatile = kind == "volatile" };
    var box = new IrClassType("Box");
    box.Define([field]);
    var (self, i) = (L("self", IrType.Object(box)), L("i", IrType.I32));
    // The method the constructor calls reads nothing, the one that overrides it reads the table.
    var look = new IrMethod("look", "look", false) { Dispatch = IrDispatch.Virtual };
    var early = new IrExprStmt(new IrMethodCall(IrType.I32, look, R(self), []) { Kind = IrMethodCallKind.Virtual });
    IrStmt[] given = [new IrFieldStore(R(self), field, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(4), I(5), I(6)]))];
    var make = Function("make", IrType.Void, [self], kind is "virtual" or "override" ? [early, .. given] : given);
    var at = Function("at", IrType.I32, [self, i], new IrReturn(new IrArrayLoad(new IrFieldLoad(R(self), field), R(i))));
    box.DefineMembers(kind == "unmade" ? [] : [new IrConstructor("make")], [new IrMethod("at", "at", false), look], [], []);
    var types = new List<IrTypeDeclaration> { box };
    var functions = new List<IrFunction> { make, at, Function("look", IrType.I32, [self], new IrReturn(I(1))) };
    if (kind is "skipped" or "override") {
      var other = new IrClassType("Other");
      other.Define([]);
      other.Inherit(box, []);
      var it = L("self", IrType.Object(other));
      functions.Add(Function("second", IrType.Void, [it], kind == "skipped" ? new IrReturn(null) : new IrExprStmt(new IrCall("make", IrType.Void, [R(it)]))));
      functions.Add(Function("again", IrType.I32, [it], new IrReturn(new IrArrayLoad(new IrFieldLoad(R(it), field), I(0)))));
      other.DefineMembers([new IrConstructor("second") { SkipsBase = kind == "skipped" }], [new IrMethod("again", "again", false) { Dispatch = IrDispatch.Override, Overrides = look }], [], []);
      types.Add(other);
    }

    List<IrGlobal> globals = kind == "named" ? [new("Box._t", IrType.I32, I(3))] : [];
    if (kind == "global")
      globals.Add(new("held", array, new IrFieldLoad(new IrNull(IrType.Object(box)), field)));
    var module = new IrModule("Made", functions) { Types = types, Globals = globals };
    Assert.That(CppFieldTables.Run(module, prepared => prepared, out var tables).Globals, Has.Count.EqualTo(globals.Count + (isConstant ? 1 : 0)));
    Assert.That(tables.ContainsKey(field), Is.EqualTo(isConstant));
  }

  /// <summary>Test design 1 and 4: a list of numbers in JavaScript, by the name of the field.</summary>
  [TestCase("SBOX", true)]
  [TestCase("_sbox", true)]
  [TestCase("K", true)]
  [TestCase("Sbox", false)]
  [TestCase("$", false)]
  public void AFieldOfJavaScript_IsAConstantByItsName(string name, bool isConstant) {
    var imported = JavaScriptFrontend.Import("cipher.js", $$"""
      class Cipher {
        constructor() { this.{{name}} = [7, 11, 13]; }
        /** @param {int32} i @returns {int32} */
        at(i) { return this.{{name}}[i]; }
      }
      /** @param {int32} i @returns {int32} */
      export function f(i) { return new Cipher().at(i); }
      """);
    var module = Legalize(imported.Module!, CppProfile.Cpp20);
    Assert.That(Files(module, CppProfile.Cpp20).Header.Contains("  static constexpr std::array<std::int32_t, 3> ", StringComparison.Ordinal), Is.EqualTo(isConstant));
  }

  /// <summary>Test design 1 and 5: <c>this.key = null</c> in the constructor runs the setter up to its return, which reads no table.</summary>
  [TestCase("if (!key) { this._key = null; return; } this._key = [key[0] ^ this.SBOX[0]];", true)]
  [TestCase("if (!key) { this._key = [this.SBOX[0]]; return; } this._key = [key[0]];", false)]
  public void ASetterGivenNothing_RunsToItsReturn(string setter, bool isConstant) {
    var imported = JavaScriptFrontend.Import("keyed.js", $$"""
      class Cipher {
        constructor() { this._key = null; this.key = null; this.SBOX = [7, 11, 13]; }
        /** @param {uint8[]} key */
        set key(key) { {{setter}} }
        /** @param {int32} i @returns {int32} */
        at(i) { return this.SBOX[i]; }
      }
      /** @param {int32} i @returns {int32} */
      export function f(i) { const c = new Cipher(); c.key = [1, 2]; return c.at(i); }
      """);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var module = Legalize(imported.Module!, CppProfile.Cpp20);
    Assert.That(Files(module, CppProfile.Cpp20).Header.Contains("  static constexpr std::array<", StringComparison.Ordinal), Is.EqualTo(isConstant));
  }

  /// <summary>Test design 5: the store behind a method that calls itself still comes before every read.</summary>
  [Test, Category("Slow")]
  public void AMethodThatCallsItself_IsLookedAtOnce() {
    var (header, _) = Check("""
      using System;
      public static class Turns {
        private sealed class Box { private uint[] _t; public Box(int k) { this.Turn(k); } private void Turn(int k) { if (k > 3) throw new ArgumentException("k"); this.Turn(k + 1); this._t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) => this._t[i]; }
        public static uint F(int i) => new Box(i).At(i);
      }
      """, CppStandard.Cpp20);
    Assert.That(header, Does.Contain("  static constexpr std::array<std::uint32_t, 3> t = "));
  }

  private const string Shared = """
    using System;
    public static class Shares {
      private static readonly uint[] One = { 7u, 11u, uint.MaxValue };
      private static readonly uint[] Two = { 17u, 19u, 23u };
      private static readonly int[][] Grid = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } };
      private static readonly uint[] Long = { 43u, 47u, 53u };
      private sealed class Given { private readonly uint[] _t; public Given() { this._t = One; } public uint At(int i) => this._t[i]; }
      private sealed class Both { private readonly uint[] _a; private uint[] _b; public Both() { this._a = One; this._b = null; this._b = Two; } public uint At(int i) => this._a[i] - this._b[i] + One[0] + (uint)this._b.Length; }
      private sealed class Rows { private readonly int[][] _g; public Rows() { this._g = Grid; } public int At(int i) { var r = this._g[1]; return this._g[0][i] * 10 + r[i]; } }
      private sealed class Again { private uint[] _t; public Again() { this._t = Long; } public void Reset() { this._t = new uint[] { 43u, 47u, 53u }; } public uint At(int i) { this.Reset(); return this._t[i]; } }
      private sealed class Source { public readonly uint[] SBOX = { 61u, 67u, 71u }; public readonly uint[] K_1; public int N = 2; public Source() { this.K_1 = Two; } public uint Own(int i) => this.SBOX[i]; }
      private sealed class Taker { public readonly uint[] SBOX; private readonly uint[] _k; private readonly int _n; public Taker(Source s) { this.SBOX = s.SBOX; this._k = s.K_1; this._n = s.N; } public uint At(int i) => this.SBOX[i] * this._k[i] + (uint)this._n; }
      private sealed class Later { public readonly uint[] SBOX; public Later(Taker t) { this.SBOX = t.SBOX; } public uint At(int i) => this.SBOX[i] + 1u; }
      private sealed class Inner { private readonly Source _s; private readonly uint[] _t; private readonly uint[] _u; public Inner(Source s) { this._s = s; this._t = this._s.SBOX; this._u = this._t; } public uint At(int i) => this._t[i] ^ this._u[0]; }
      private sealed class Self { private uint[] _t; public Self() { this._t = new uint[] { 81u, 83u, 85u }; } public Self(Self o) { this._t = o._t; } public uint At(int i) => this._t[i]; }
      public static uint OfGiven(int i) => new Given().At(i);
      public static uint OfBoth(int i) => new Both().At(i);
      public static int OfRows(int i) => new Rows().At(i);
      public static uint OfAgain(int i) => new Again().At(i);
      public static uint OfSource(int i) => new Source().Own(i);
      public static uint OfTaker(int i) => new Taker(new Source()).At(i);
      public static uint OfMissing(int i) => new Taker(i > 1 ? null : new Source()).At(i);
      public static uint OfLater(int i) => new Later(new Taker(new Source())).At(i);
      public static uint OfInner(int i) => new Inner(new Source()).At(i);
      public static uint OfNothing(int i) => new Inner(i > 1 ? null : new Source()).At(i);
      public static uint OfSelf(int i) => new Self(new Self()).At(i);
    }
    """;

  /// <summary>Test design 1, 2 and 3 of #4581: a table of the module or of another object, every index around the bounds, an object that is missing.</summary>
  [Test, Category("Slow")]
  public void AFieldGivenASharedTable_IsThatTable([Values] CppStandard standard) {
    var (header, source) = Check(Shared, standard);
    Assert.Multiple(() => {
      Assert.That(header, Does.Not.Contain("std::vector<"));
      Assert.That(header, Does.Contain("  static constexpr std::array<std::uint32_t, 3> sbox = {61u, 67u, 71u};"));
      Assert.That(Regex.Count(header, "  static const std::array<std::uint32_t, 3>& sbox;"), Is.EqualTo(2), header);
      Assert.That(header, Does.Contain("  static const std::array<std::uint32_t, 3>& k_1;"));
      Assert.That(source, Does.Contain("const std::array<std::uint32_t, 3>& Taker::sbox = Source::sbox;").And.Contain("const std::array<std::uint32_t, 3>& Later::sbox = Source::sbox;"));
      Assert.That(source, Does.Contain("const std::array<std::uint32_t, 3>& Source::k_1 = ply_g_two;"));
      Assert.That(source, Does.Contain("static_cast<void>(ply_nonnull(s));"));
      Assert.That(source, Does.Not.Contain("this->sbox").And.Not.Contain("this->t"));
    });
  }

  /// <summary>Test design 4 and 5 of #4581: any other use of the field or of what it is given keeps both.</summary>
  [TestCase("private uint[] _t; public Box() { this._t = T; } public uint At(int i) { this._t[0] = 5u; return T[i]; }", TestName = "written through the field")]
  [TestCase("private uint[] _t; public Box() { this._t = T; } public uint At(int i) { T[0] = 5u; return this._t[i]; }", TestName = "the table is written")]
  [TestCase("private uint[] _t; public Box() { this._t = T; } public uint[] All() => this._t; public uint At(int i) => this.All()[i];", TestName = "the shared table is returned")]
  [TestCase("private uint[] _t; public Box() { this._t = T; } public uint At(int i) { if (i > 1) this._t = U; return this._t[i]; }", TestName = "two tables of the module")]
  [TestCase("private uint[] _t; public Box() { this._t = V; } public static uint[] V = { 7u, 11u, 13u }; public uint At(int i) => this._t[i];", TestName = "a static field of a class")]
  [TestCase("public uint[] Table; public Box() { this.Table = T; } public uint At(int i) => this.Table[i];", TestName = "a public name for a shared table")]
  [TestCase("private uint[] _t; private uint[] _u; public Box() { this._u = new uint[] { 1u, 2u, 3u }; this._u[1] = 9u; this._t = this._u; } public uint At(int i) => this._t[i];", TestName = "a field that is written")]
  [TestCase("private uint[] _t; private uint[] _u; public Box() { this._t = this._u; this._u = this._t; } public uint At(int i) => i < 0 ? 1u : this._t[i];", TestName = "two fields given each other")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; private uint[] Other; public uint At(int i) { var b = new Box(); this.Other = b._t; this.Other[0] = 3u; return b._t[i]; }", TestName = "given to a field that is written")]
  [TestCase("private uint[] _t = { 7u, 11u, 13u }; private uint[] _u; public uint At(int i) { this._u = Make()._t; return this._u[i]; } private static Box Make() => new Box();", TestName = "read from the result of a call")]
  [Category("Slow")]
  public void ASharedTableWithAnotherUse_StaysAnArray(string members) {
    var (header, source) = Check($$"""
      using System;
      public static class Keeps {
        private static uint[] T = { 7u, 11u, 13u };
        private static uint[] U = { 17u, 19u, 23u };
        private sealed class Box { {{members}} }
        public static uint F(int i) => new Box().At(i);
      }
      """, CppStandard.Cpp20);
    Assert.That(header, Does.Not.Contain("static const"));
    Assert.That(source, Does.Contain("this->"));
  }

  /// <summary>A module without such a field is left as it is.</summary>
  [Test]
  public void AModuleWithoutSuchAField_IsTheSame() {
    var module = ImportCSharp("public sealed class Bare { private int _n = 3; private int[] _t; public Bare(int k) { this._t = new int[k]; } public int F(int i) => this._t[i] + this._n; }");
    Assert.That(CppFieldTables.Run(module, given => given, out var tables), Is.SameAs(module));
    Assert.That(tables, Is.Empty);
  }

  private static (string Header, string Source) Files(IrModule module, CppProfile profile) {
    var files = CppEmitter.Emit(module, profile);
    return (files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content, files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content);
  }

  /// <summary>Calls every public function of a source with the indices around the bounds of its tables, and gives the C++.</summary>
  private static (string Header, string Source) Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"public static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function.IsPublic && module.Types.OfType<IrClassType>().All(type => !type.Functions.Contains(function.Name))))
      for (var index = -1; index <= 4; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show([] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add(Value(module, function.Name, index));
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(F call) {
        try {
          std::cout << +call() << std::endl;
        } catch (const std::exception&) {
          std::cout << "trap" << std::endl;
        }
      }

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Files(module, profile);
  }

  private static string Value(IrModule module, string function, int index) {
    try {
      return Convert.ToString(Eval(module, function, index), CultureInfo.InvariantCulture)!;
    } catch (IrException) {
      return "trap";
    }
  }

}
