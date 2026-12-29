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
/// The internal fields that hold more than a word of BigInt and of which only the low 64 bits are read (#3611). The oracles
/// are the interpreter on the module before the pass, <c>ulong</c> of .NET, and java, which reads the types by reflection.
/// </summary>
[TestFixture]
public sealed class JvmWordLowFieldsTests {

  private const string Mask = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  /// <summary>With a helper whose result is no more than a <c>bigint</c> to the frontend, which may know the type of a number better.</summary>
  private const string Helpers = Mask + """
    /** @param {bigint} v @returns {bigint} */
    function same(v) { let whole = v; whole = whole | 0n; return whole; }

    """;

  /// <summary>The generator xoshiro256+ as Cipher writes it: no mask where the state is shifted and stored.</summary>
  private const string Xoshiro = Mask + """
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) { this._s0 = seed; this._s1 = seed * 0x9E3779B97F4A7C15n; this._s2 = 3n; this._s3 = 4n; }
      /** @returns {bigint} */
      next() {
        const result = cut(this._s0 + this._s3);
        const t = this._s1 << 17n;
        this._s2 = this._s2 ^ this._s0;
        this._s3 = this._s3 ^ this._s1;
        this._s1 = this._s1 ^ this._s2;
        this._s0 = this._s0 ^ this._s3;
        this._s2 = this._s2 ^ t;
        const word = cut(this._s3);
        this._s3 = cut((word << 45n) | (word >> 19n));
        return result;
      }
    }
    export function f(n) { const g = new Generator(BigInt(n)); let sum = 0n; for (let i = 0; i < 20; i++) sum = (sum ^ g.next()) & M; return sum.toString(); }
    """;

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  private static string[] Held(IrModule module) {
    var fields = new JvmWordFields(module);
    return [.. module.Types.SelectMany(type => type.Fields.Where(fields.IsHeld).Select(field => $"{type.Name}.{field.Name}"))];
  }

  /// <summary>Test design 1: java against the same steps in <c>ulong</c>, and no arithmetic on a <c>BigInteger</c> is left.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AStateThatGoesOver64BitsUnseen_IsHeldInLongs(string profile) {
    static string Expected(int n) {
      var (s0, s1, s2, s3, sum) = ((ulong)n, unchecked((ulong)n * 0x9E3779B97F4A7C15UL), 3UL, 4UL, 0UL);
      for (var i = 0; i < 20; ++i) {
        sum ^= unchecked(s0 + s3);
        var t = s1 << 17;
        s2 ^= s0;
        s3 ^= s1;
        s1 ^= s2;
        s0 ^= s3;
        s2 ^= t;
        s3 = BitOperations.RotateLeft(s3, 45);
      }

      return sum.ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Xoshiro);
    var words = Same(module);
    Assert.That(Held(words), Is.EquivalentTo(new[] { "Generator._s0", "Generator._s1", "Generator._s2", "Generator._s3" }));
    Assert.That(words.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), """
      import java.math.BigInteger;
      public class Harness { public static void main(String[] args) {
        for (int n = 0; n < 50; n++) System.out.println(Words.f(n));
        System.out.println(new Generator(BigInteger.ONE.shiftLeft(64).add(BigInteger.TEN))._s0);
      } }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 50).Select(Expected).Append("10")));
  }

  /// <summary>A class whose field <c>_x</c> gets a number, and what <c>f</c> makes of it.</summary>
  private static string Reads(string stored, string read) => $"class A {{ constructor(n) {{ this._x = same({stored}); }} }}\n/** @param {{A}} a @returns {{string}} */ function read(a) {{ return ({read}).toString(); }}\nexport function f(n) {{ return read(new A(n)); }}";

  private static IEnumerable<TestCaseData> Fields() {
    const string Wide = "(1n << 70n) + BigInt(n) * 0x9E3779B97F4A7C15n";
    TestCaseData Of(string name, string source, string held) => new TestCaseData(source, held).SetName(name);
    // Test design 2: what is stored.
    yield return Of("Stored_TheFirstNumberThatIsNoWord", Reads("0x10000000000000000n", "cut(a._x)"), "A._x");
    yield return Of("Stored_ANegativeNumber", Reads("-1n - BigInt(n)", "cut(a._x)"), "A._x");
    yield return Of("Stored_ANumberOf70Bits", Reads(Wide, "cut(a._x)"), "A._x");
    // Test design 3: the shift.
    yield return Of("Read_ShiftedBy63", Reads(Wide, "cut(a._x << 63n)"), "A._x");
    yield return Of("Read_ShiftedBy64", Reads(Wide, "cut(a._x << 64n)"), "A._x");
    // Test design 4: the low bits are enough.
    yield return Of("Read_ByAMaskBelow64Bits", Reads(Wide, "a._x & 0xFFn"), "A._x");
    yield return Of("Read_ByAsUintN", Reads(Wide, "BigInt.asUintN(64, a._x)"), "A._x");
    yield return Of("Read_ByASumAndAProduct", Reads(Wide, "cut(a._x * 3n + a._x - 5n)"), "A._x");
    yield return Of("Read_ByAComplementAndANegation", Reads(Wide, "cut(~a._x ^ -a._x)"), "A._x");
    yield return Of("Read_IntoAVariable", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} }}\nexport function f(n) {{ const a = new A(n); let v = a._x; v = v ^ 1n; return cut(v).toString(); }}", "A._x");
    // Test design 5: all of it is needed.
    yield return Of("Read_ByAMaskOver64Bits", Reads(Wide, "a._x & 0x1FFFFFFFFFFFFFFFFn"), "");
    yield return Of("Read_ByAComparison", Reads(Wide, "a._x > 5n ? 1 : 2"), "");
    yield return Of("Read_ByAShiftToTheRight", Reads(Wide, "cut(a._x >> 8n)"), "");
    yield return Of("Read_ByADivision", Reads(Wide, "cut(a._x / 3n)"), "");
    yield return Of("Read_AsAText", Reads(Wide, "a._x"), "");
    yield return Of("Read_AsANumber", Reads(Wide, "Number(a._x)"), "");
    yield return Of("Read_LowAndWhole", Reads(Wide, "cut(a._x) + a._x"), "");
    yield return Of("Read_ByTheCallerOfAMethod", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} /** @returns {{bigint}} */ whole() {{ return this._x; }} }}\nexport function f(n) {{ return cut(new A(n).whole()).toString(); }}", "");
    // Test design 6: one field put into another one.
    yield return Of("Put_IntoAFieldReadLow", $"class A {{ constructor(n) {{ this._x = same({Wide}); this._y = this._x; }} }}\nexport function f(n) {{ return cut(new A(n)._y).toString(); }}", "A._x A._y");
    yield return Of("Put_IntoAFieldReadWhole", $"class A {{ constructor(n) {{ this._x = same({Wide}); this._y = this._x; }} }}\nexport function f(n) {{ return new A(n)._y.toString() + cut(new A(n)._x); }}", "");
    yield return Of("Put_IntoAPublicField", $"class A {{ constructor(n) {{ this._x = same({Wide}); this.y = this._x; }} }}\nexport function f(n) {{ return cut(new A(n).y).toString(); }}", "");
    // Test design 7: names and closures.
    yield return Of("TwoClasses_OneReadWhole", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} }}\nclass B {{ constructor(n) {{ this._x = same({Wide}); }} }}\nexport function f(n) {{ return cut(new A(n)._x) + new B(n)._x.toString(); }}", "");
    yield return Of("TwoClasses_BothReadLow", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} }}\nclass B {{ constructor(n) {{ this._x = same({Wide}); }} }}\nexport function f(n) {{ return cut(new A(n)._x + new B(n)._x).toString(); }}", "A._x B._x");
    yield return Of("TwoClasses_OneWithANumber", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} }}\nclass B {{ constructor(n) {{ this._x = n + 0.5; }} }}\nexport function f(n) {{ return cut(new A(n)._x) + ' ' + new B(n)._x; }}", "A._x");
    yield return Of("APublicName", Reads(Wide, "cut(a._x)").Replace("_x", "x", StringComparison.Ordinal), "");
    yield return Of("AClosure_ReadsLow", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} sum() {{ let s = 0n; [1, 2].forEach(k => {{ this._x = this._x * 5n + BigInt(k); s = cut(s + this._x); }}); return s; }} }}\nexport function f(n) {{ return new A(n).sum().toString(); }}", "A._x");
    yield return Of("AClosure_ReadsWhole", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} sum() {{ let s = ''; [1, 2].forEach(k => {{ s += this._x + ' ' + k; }}); return s; }} }}\nexport function f(n) {{ return new A(n).sum() + cut(new A(n)._x); }}", "");
    // Test design 8: what fails, and what nobody reads.
    yield return Of("AStore_WhoseValueThrows", "class A { constructor(n) { this._x = same((1n << 70n) + 7n); } /** @param {number} n @returns {bigint} */ check(n) { if (n > 1) throw new Error('large'); return 3n; } set(n) { this._x = same(this.check(n) << 66n); } }\nexport function f(n) { const a = new A(n); try { a.set(n); } catch (e) { return e.message + cut(a._x); } return cut(a._x).toString(); }", "A._x");
    yield return Of("AField_NobodyReads", $"class A {{ constructor(n) {{ this._x = same({Wide}); }} }}\nexport function f(n) {{ const a = new A(n); return a ? 'made' : 'none'; }}", "");
  }

  /// <summary>Test design 2 to 8: which fields are held in a <c>long</c>, and that the values are those of the interpreter.</summary>
  [TestCaseSource(nameof(Fields))]
  public void AField_IsHeldWhereNoReadNeedsMore(string source, string held) {
    var module = Script(Helpers + source);
    string[] expected = held.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    Assert.That(Held(Same(module)), Is.EquivalentTo(expected));
    int[] numbers = [0, 1, 2, 7, 1000];
    var fields = module.Types.SelectMany(type => type.Fields.Where(field => field.Type.IsBigInt).Select(field => (Class: type.Name, field.Name, Type: expected.Contains($"{type.Name}.{field.Name}") ? "long" : "java.math.BigInteger"))).ToList();
    Assert.That(fields, Is.Not.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) throws Exception {
        for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n));
        {{string.Concat(fields.Select(field => $"System.out.println({field.Class}.class.getField(\"{field.Name}\").getType().getName());\n"))}}
      } }
      """).Split('\n'), Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n)).Concat(fields.Select(field => field.Type))));
  }

  /// <summary>A module of one class whose field gets 2^70 + 5 and is read under a mask by <c>f</c>.</summary>
  private static IrModule Built(Func<IrLocal, IrField, IrStmt[]> more, params IrFunction[] functions) {
    var type = new IrClassType("Box") { IsSealed = true };
    var field = new IrField("_x", IrType.BigInt, false);
    type.Define([field]);
    type.Inherit(null, []);
    var constructor = new IrConstructor("Box$new");
    type.DefineMembers([constructor], [], [], []);
    var box = L("box", IrType.Object(type));
    return new("Words", [
      Function("Box$new", false, IrType.Void, [L("self", IrType.Object(type))]),
      Function("f", IrType.BigInt, [], [
        new IrDeclare(box, new IrNew(IrType.Object(type), constructor, [])),
        new IrFieldStore(R(box), field, new IrBigConst((BigInteger.One << 70) + 5)),
        .. more(box, field),
        new IrReturn(Bin(IrBinaryOp.And, new IrFieldLoad(R(box), field), new IrBigConst(ulong.MaxValue)))
      ]),
      .. functions
    ]) { Types = [type] };
  }

  private static string Java(IrModule module) => RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { System.out.println(Words.f()); } }");

  /// <summary>Test design 8: the module as it is built, which the one below changes by one call.</summary>
  [Test]
  public void AFieldReadUnderAMask_IsHeld() {
    var module = Built((_, _) => []);
    Assert.That(Held(Run(module)), Is.EqualTo(new[] { "Box._x" }));
    Assert.That((Called(module, "f"), Java(module)), Is.EqualTo(("5", "5")));
  }

  /// <summary>Test design 6: a variable bound inside of an expression that needs it whole takes the field it is given back too.</summary>
  [Test]
  public void AFieldBoundToAVariableThatIsReadWhole_StaysABigInteger() {
    var bound = L("bound", IrType.BigInt);
    var module = Built((box, field) => [
      new IrDeclare(bound, null),
      new IrFieldStore(R(box), field, Bin(IrBinaryOp.ShiftRight, new IrBind(bound, new IrFieldLoad(R(box), field)), new IrConst(IrType.I32, 8)))
    ]);
    Assert.That(Held(Run(module)), Is.Empty);
    Assert.That((Called(module, "f"), Java(module)), Is.EqualTo(("4611686018427387904", "4611686018427387904")));
  }

  /// <summary>Test design 8: who has the address of a field reads all of it.</summary>
  [Test]
  public void AFieldPassedByReference_StaysABigInteger() {
    var place = new IrLocal("place", IrType.BigInt) { Mode = IrLocalMode.Ref };
    var module = Built((box, field) => [new IrExprStmt(new IrCall("half", IrType.Void, [new IrRef(new IrFieldLoad(R(box), field))]))],
      Function("half", false, IrType.Void, [place], new IrRefStore(place, Bin(IrBinaryOp.ShiftRight, new IrRefLoad(place), new IrConst(IrType.I32, 8))), new IrReturn(null)));
    Assert.That(Held(Run(module)), Is.Empty);
    Assert.That((Called(module, "f"), Java(module)), Is.EqualTo(("4611686018427387904", "4611686018427387904")));
  }

}
