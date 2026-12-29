using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The internal fields of a class that hold words of BigInt in a <c>long</c> (#3577). The oracles are the interpreter on
/// the module before the pass, <c>ulong</c> of .NET, and java, which reads the types of the fields by reflection.
/// </summary>
[TestFixture]
public sealed class JvmWordFieldsTests {

  /// <summary>The frontend makes a field a <c>u64</c> itself where it sees the mask at the store; what a helper gives is a <c>bigint</c> to it.</summary>
  private const string Mask = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    /** @param {bigint} v @returns {bigint} */
    function same(v) { let whole = v; whole = whole | 0n; return whole; }

    """;

  /// <summary>A generator as those of Cipher are written: two words of state, a rotation and a product.</summary>
  private const string Generator = Mask + """
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) { this._a = cut(seed); this._b = same(0x9E3779B97F4A7C15n); }
      /** @returns {bigint} */
      next() {
        const result = this._a;
        const mixed = cut(this._b * 0xD1342543DE82EF95n);
        this._b = cut(this._a + mixed);
        this._a = cut((mixed << 27n) | (mixed >> 37n));
        return cut(result + this._b);
      }
    }
    export function f(n) { const g = new Generator(BigInt(n)); let sum = 0n; for (let i = 0; i < 5; i++) sum = (sum ^ g.next()) & M; return sum.toString(); }
    """;

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  /// <summary>The fields the emitter writes as <c>long</c>, as <c>class.field</c>.</summary>
  private static string[] Held(IrModule module) {
    var fields = new JvmWordFields(module);
    return [.. module.Types.SelectMany(type => type.Fields.Where(fields.IsHeld).Select(field => $"{type.Name}.{field.Name}"))];
  }

  /// <summary>Holds what java prints of <c>f</c> for some numbers, and the type of each field, against the interpreter and what is expected.</summary>
  private static void RunsAs(IrModule module, params (string Class, string Field, string Type)[] fields) {
    int[] numbers = [0, 1, 2, 7, 1000];
    var types = string.Concat(fields.Select(field => $"System.out.println({field.Class}.class.getField(\"{field.Field}\").getType().getName());\n"));
    var printed = RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) throws Exception {
        for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n));
        {{types}}
      } }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n)).Concat(fields.Select(field => field.Type))));
  }

  /// <summary>Test design 1: java against the same steps in <c>ulong</c>; a step makes no <c>BigInteger</c> but its result.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AGenerator_KeepsItsStateInLongs(string profile) {
    static string Expected(int n) {
      var (a, b, sum) = ((ulong)n, 0x9E3779B97F4A7C15UL, 0UL);
      for (var i = 0; i < 5; ++i) {
        var mixed = unchecked(b * 0xD1342543DE82EF95UL);
        (var result, b, a) = (a, unchecked(a + mixed), BitOperations.RotateLeft(mixed, 27));
        sum ^= unchecked(result + b);
      }

      return sum.ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Generator);
    var words = Same(module);
    Assert.That(Held(words), Is.EquivalentTo(new[] { "Generator._a", "Generator._b" }));
    Assert.That(words.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), """
      import java.math.BigInteger;
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 50; n++) System.out.println(Words.f(n));
          Generator own = new Generator(BigInteger.ONE.negate());
          System.out.println(Long.toUnsignedString(own._a));
          own._a = 5L;
          System.out.println(own.next());
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 50).Select(Expected).Append("18446744073709551615").Append(unchecked(10 + (0x9E3779B97F4A7C15UL * 0xD1342543DE82EF95UL)).ToString(CultureInfo.InvariantCulture))));
  }

  private const string Read = "/** @param {number} n */ run(n) { if (n > 5) this._x = cut(this._x ^ BigInt(n)); return this._x.toString() + ' ' + Number(this._x); }";

  private const string Both = "const a = new A(n), b = new B(n); return a._x + ',' + b._x;";

  /// <summary>Test design 2 to 8, 10 and 11: which fields are held in a <c>long</c>, and that the module keeps the values of the interpreter.</summary>
  [TestCase("class A { constructor(n) { this._x = same(0xFFFFFFFFFFFFFFFFn); } " + Read + " }", "return new A(n).run(n);", "A._x", TestName = "AField_OfTheLargestWord")]
  [TestCase("class A { constructor(n) { this._x = same(0x8000000000000000n); } " + Read + " }", "return new A(n).run(n);", "A._x", TestName = "AField_WithTheHighBit")]
  [TestCase("class A { constructor(n) { this._x = same(0x10000000000000000n); } " + Read + " }", "return new A(n).run(n);", "", TestName = "AField_OfOneBitMore")]
  [TestCase("class A { constructor(n) { this._x = same(-1n); } " + Read + " }", "return new A(n).run(n);", "", TestName = "AField_OfANegativeNumber")]
  [TestCase("class A { #x; constructor(n) { this.#x = cut(BigInt(n)); } run() { this.#x = cut(this.#x * 3n); return this.#x; } }", "return new A(n).run().toString();", "A._x", TestName = "AField_ThatIsPrivate")]
  [TestCase("class A { constructor(n) { this.x = cut(BigInt(n)); } run() { this.x = cut(this.x * 3n); return this.x; } }", "return new A(n).run().toString();", "", TestName = "AField_WithAPublicName")]
  [TestCase("class A { constructor(n) { this._x = cut(BigInt(n)); this._y = this._x; } swap() { const x = this._x; this._x = this._y; this._y = same(x ^ 1n); return this; } }", "const a = new A(n).swap(); return a._x + ',' + a._y;", "A._x A._y", TestName = "AField_StoredIntoAnother")]
  [TestCase("class A { constructor(n) { this._x = same(BigInt(n) << 70n); this._y = this._x; } }", "const a = new A(n); return a._x + ',' + a._y;", "", TestName = "AWideField_StoredIntoAnother")]
  [TestCase("class A { constructor(n) { this._x = cut(BigInt(n)); } }\nclass B { constructor(n) { this._x = same(BigInt(n) << 80n); } }", Both, "", TestName = "AField_WithAWideOneOfItsName")]
  [TestCase("class A { constructor(n) { this._x = cut(BigInt(n)); } }\nclass B { constructor(n) { this._x = same(5n); } }", Both, "A._x B._x", TestName = "TwoFields_OfOneName")]
  [TestCase("class A { constructor(n) { this._x = cut(BigInt(n)); } wide() { return this._x * this._x * this._x; } }", "const a = new A(n * 9007199254740991 / 1000 | 0); return a.wide() + ',' + (a._x < (1n << 65n)) + (a._x == 5n) + (a._x < 7n) + (n > 2 ? a._x : 1n << 66n);", "A._x", TestName = "AField_ReadWhole")]
  [TestCase("class A { constructor(n) { this._x = cut(BigInt(n)); } }\nclass B extends A { constructor(n) { super(n); this._x = cut(this._x * 5n); } more() { [1, 2].forEach(k => { this._x = cut(this._x + BigInt(k)); }); return this._x; } }", "return new B(n).more().toString();", "A._x", TestName = "AField_OfTheBaseClass")]
  [TestCase("class A { constructor(n) { this._x = same(7n); } /** @param {number} n @returns {bigint} */ check(n) { if (n > 1) throw new Error('large'); return 3n; } set(n) { this._x = cut(this.check(n)); } }", "const a = new A(n); try { a.set(n); } catch (e) { return e.message + a._x; } return a._x.toString();", "A._x", TestName = "AField_WhoseValueThrows")]
  public void AField_IsHeldWhereItIsInternalAndAWord(string classes, string body, string held) {
    var module = Script($"{Mask}{classes}\nexport function f(n) {{ {body} }}");
    string[] expected = held.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    Assert.That(Held(Same(module)), Is.EquivalentTo(expected));
    RunsAs(module, [.. module.Types.SelectMany(type => type.Fields.Where(field => field.Type.IsBigInt).Select(field => (type.Name, field.Name, expected.Contains($"{type.Name}.{field.Name}") ? "long" : "java.math.BigInteger")))]);
  }

  /// <summary>A module of one class with a field of BigInt, and a function that reads it before and after a store.</summary>
  private static IrModule Built(IrVisibility visibility, string name, IrExpr? stored = null) {
    var type = new IrClassType("Box") { IsSealed = true };
    var field = new IrField(name, IrType.BigInt, false) { Visibility = visibility };
    type.Define([field]);
    type.Inherit(null, []);
    var (self, box, first) = (L("self", IrType.Object(type)), L("box", IrType.Object(type)), L("first", IrType.BigInt));
    var constructor = new IrConstructor("Box$new");
    type.DefineMembers([constructor], [], [], []);
    return new("Words", [
      Function("Box$new", false, IrType.Void, [self]),
      Function("f", IrType.BigInt, [],
        new IrDeclare(box, new IrNew(IrType.Object(type), constructor, [])),
        new IrDeclare(first, new IrFieldLoad(R(box), field)),
        new IrFieldStore(R(box), field, stored ?? new IrBigConst(5)),
        new IrReturn(Bin(IrBinaryOp.Subtract, new IrFieldLoad(R(box), field), Bin(IrBinaryOp.Add, R(first), new IrBigConst(7)))))
    ]) { Types = [type] };
  }

  /// <summary>Test design 3 and 4: who may name a field decides, and one nothing was stored into is 0.</summary>
  [TestCase(IrVisibility.Private, "x", true)]
  [TestCase(IrVisibility.Internal, "x", true)]
  [TestCase(IrVisibility.Protected, "x", false)]
  [TestCase(IrVisibility.Public, "x", false)]
  [TestCase(IrVisibility.Public, "_x", true)]
  public void WhoMayNameAField_Decides(IrVisibility visibility, string name, bool isHeld) {
    var module = Built(visibility, name);
    var words = Run(module);
    Assert.That(Held(words), Has.Length.EqualTo(isHeld ? 1 : 0));
    // The interpreter has no first value for a field of BigInt nothing was stored into; the IR says 0.
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { System.out.println(Words.f()); } }"), Is.EqualTo("-2"));
  }

  /// <summary>A module that is emitted without the pass, whose store is a word already: a read of the field is a whole number.</summary>
  [Test]
  public void AFieldOfWords_IsReadWholeWithoutThePass() {
    var module = Built(IrVisibility.Private, "x", new IrConvert(IrType.BigInt, U64(ulong.MaxValue)));
    Assert.That(Held(module), Has.Length.EqualTo(1));
    Assert.That(RunHarness(JvmEmitter.Emit(module), "public class Harness { public static void main(String[] args) { System.out.println(Words.f()); } }"), Is.EqualTo("18446744073709551608"));
  }

  /// <summary>Whoever has the address of a field can write any number to it.</summary>
  [Test]
  public void AFieldPassedByReference_StaysABigInteger() {
    var type = new IrClassType("Box") { IsSealed = true };
    var field = new IrField("_x", IrType.BigInt, false);
    type.Define([field]);
    type.Inherit(null, []);
    var constructor = new IrConstructor("Box$new");
    type.DefineMembers([constructor], [], [], []);
    var (self, box, place) = (L("self", IrType.Object(type)), L("box", IrType.Object(type)), new IrLocal("place", IrType.BigInt) { Mode = IrLocalMode.Ref });
    var module = new IrModule("Words", [
      Function("Box$new", false, IrType.Void, [self]),
      Function("f", IrType.BigInt, [],
        new IrDeclare(box, new IrNew(IrType.Object(type), constructor, [])),
        new IrFieldStore(R(box), field, new IrBigConst(5)),
        new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(new IrFieldLoad(R(box), field))])),
        new IrReturn(Bin(IrBinaryOp.Subtract, new IrFieldLoad(R(box), field), new IrBigConst(7)))),
      Function("set", false, IrType.Void, [place], new IrRefStore(place, new IrBigConst(BigInteger.One << 70)), new IrReturn(null))
    ]) { Types = [type] };
    var expected = ((BigInteger.One << 70) - 7).ToString(CultureInfo.InvariantCulture);
    Assert.That((Called(module, "f"), Called(Run(module), "f")), Is.EqualTo((expected, expected)));
    Assert.That(Held(Legal(module)), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { System.out.println(Words.f()); } }"), Is.EqualTo(expected));
  }

}
