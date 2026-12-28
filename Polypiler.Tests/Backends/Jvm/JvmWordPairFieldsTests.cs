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
/// The internal fields of BigInt that are two <c>long</c> fields (#3630). The oracles are the interpreter on the module
/// before the pass, <see cref="UInt128"/> of .NET, and java, which reads the fields by reflection.
/// </summary>
[TestFixture]
public sealed class JvmWordPairFieldsTests {

  /// <summary>With masks the frontend knows nothing of the result of.</summary>
  private const string Helpers = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    const W = 0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  /// <summary>The generator lehmer64 as Cipher writes it.</summary>
  private const string Lehmer = Helpers + """
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        const word = cut(seed);
        /** @type {bigint} */
        this._state = ((word << 64n) | (word ^ M)) & W;
      }
      /** @returns {bigint} */
      next() { this._state = (this._state * 0xda942042e4dd58b5n) & W; return (this._state >> 64n) & M; }
    }
    export function f(n) { const g = new Generator(BigInt(n)); let sum = 0n; for (let i = 0; i < 20; i++) sum = (sum ^ g.next()) & M; return sum.toString(); }
    """;

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  /// <summary>The fields of a module that hold a number or a half of one, with their types.</summary>
  private static string[] Fields(IrModule module) => [.. module.Types.SelectMany(type => type.Fields.Where(field => field.Type.IsBigInt || field.Type == IrType.U64).Select(field => $"{type.Name}.{field.Name}:{(field.Type.IsBigInt ? "big" : "word")}"))];

  private static IEnumerable<IrExpr> Arithmetic(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true });

  /// <summary>Test design 1: java against the same steps in <see cref="UInt128"/>, and no arithmetic on a <c>BigInteger</c> is left.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AStateOf128Bits_IsTwoLongs(string profile) {
    static string Expected(int n) {
      var (state, sum) = (new UInt128((ulong)n, ~(ulong)n), 0UL);
      for (var i = 0; i < 20; ++i) {
        state = unchecked(state * 0xda942042e4dd58b5UL);
        sum ^= (ulong)(state >> 64);
      }

      return sum.ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Lehmer);
    var words = Same(module);
    Assert.That(Fields(words), Is.EqualTo(new[] { "Generator._state$low:word", "Generator._state$high:word" }));
    Assert.That(Arithmetic(words), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), """
      import java.math.BigInteger;
      public class Harness { public static void main(String[] args) {
        for (int n = 0; n < 50; n++) System.out.println(Words.f(n));
        Generator g = new Generator(BigInteger.valueOf(5));
        System.out.println(g._state$low + " " + g._state$high);
      } }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 50).Select(Expected).Append("-6 5")));
  }

  private const string Wide = "((cut(BigInt(n)) * 0x9E3779B97F4A7C15n) << 60n) + 12345678901234567890n";

  /// <summary>A class whose field <c>_x</c> gets a number, and what <c>f</c> makes of it.</summary>
  private static string Reads(string stored, string read) => $"class A {{ constructor(n) {{ this._x = {stored}; }} }}\n/** @param {{A}} a @returns {{string}} */ function read(a) {{ return ({read}).toString(); }}\nexport function f(n) {{ return read(new A(n)); }}";

  private static IEnumerable<TestCaseData> Cases() {
    const string Cut = "(" + Wide + ") & W";
    const string Pair = "A._x$low:word A._x$high:word", Big = "A._x:big";
    TestCaseData Of(string name, string source, string fields) => new TestCaseData(source, fields).SetName(name);
    // Test design 2: the shift of a number below 2^128, and of one that may be larger.
    foreach (var count in new[] { 1, 63, 64, 65, 127 })
      yield return Of($"ACutNumber_ShiftedBy{count}", Reads(Cut, $"cut(a._x >> {count}n)"), Pair);
    yield return Of("ACutNumber_ShiftedBy128", Reads(Cut, "cut(a._x >> 128n)"), Big);
    yield return Of("ACutNumber_ShiftedBy64_IsAWord", Reads(Cut, "a._x >> 64n"), Pair);
    yield return Of("AnyNumber_ShiftedBy64", Reads($"({Wide}) * ({Wide})", "cut(a._x >> 64n)"), Pair);
    yield return Of("AnyNumber_ShiftedBy65", Reads($"({Wide}) * ({Wide})", "cut(a._x >> 65n)"), Big);
    yield return Of("ANegativeNumber_ShiftedBy64", Reads($"-1n - ({Wide})", "cut(a._x >> 64n)"), Pair);
    yield return Of("ANegativeNumber_ShiftedBy65", Reads($"-1n - ({Wide})", "cut(a._x >> 65n)"), Big);
    // Test design 3: what reads it.
    yield return Of("Read_Low", Reads(Cut, "cut(a._x)"), "A._x:big");
    yield return Of("Read_LowAndHigh", Reads(Cut, "cut(a._x) ^ cut(a._x >> 64n)"), Pair);
    yield return Of("Read_ByItsSquare", Reads(Cut, "cut((a._x * a._x + 3n) >> 32n)"), Pair);
    yield return Of("Read_ByAComplementAndANegation", Reads(Cut, "cut((~a._x ^ -a._x) >> 60n)"), Pair);
    yield return Of("Read_IntoAVariable", $"class A {{ constructor(n) {{ this._x = {Cut}; }} }}\nexport function f(n) {{ const a = new A(n); let v = a._x; v = v ^ 1n; return cut(v >> 9n).toString(); }}", Pair);
    yield return Of("Read_Whole", Reads(Cut, "a._x"), Big);
    yield return Of("Read_ByAComparison", Reads(Cut, "cut(a._x >> 64n) + (a._x > 5n ? 1n : 2n)"), Pair);
    yield return Of("Read_ByADivision", Reads(Cut, "cut(a._x / 3n)"), Big);
    yield return Of("Read_OfAnObjectThatIsNoVariable", $"class A {{ constructor(n) {{ this._x = {Cut}; }} }}\nexport function f(n) {{ return cut(new A(n)._x >> 9n).toString(); }}", Big);
    yield return Of("Read_LowOfAnObjectThatIsNoVariable", Reads(Cut, "cut(a._x >> 9n) + cut(new A(3)._x)"), Pair);
    yield return Of("Read_ByAMaskThatIsComputed", $"/** @param {{bigint}} v @param {{int32}} n @returns {{bigint}} */ function left(v, n) {{ return v << BigInt(n); }}\nclass A {{ constructor(n) {{ const mask = left(1n, 128) - 1n; this._x = ({Wide}) & mask; }} }}\nexport function f(n) {{ const a = new A(n); return (a._x >> 64n).toString(); }}", Pair);
    // Test design 4: what is stored.
    yield return Of("Stored_AWordBesideAPair", $"class A {{ constructor(n) {{ this._x = 7n; }} set(n) {{ this._x = {Cut}; }} }}\nexport function f(n) {{ const a = new A(n); const before = cut(a._x >> 8n); a.set(n); return (before + cut(a._x >> 8n)).toString(); }}", Pair);
    yield return Of("Stored_AQuotient", Reads($"(({Wide}) / 3n) & W", "cut(a._x >> 64n)"), Big);
    yield return Of("Stored_ByItself", $"class A {{ constructor(n) {{ this._x = {Cut}; }} step() {{ this._x = (this._x + (this._x << 1n)) & W; }} }}\nexport function f(n) {{ const a = new A(n); for (let i = 0; i < 9; i++) a.step(); return cut(a._x >> 64n).toString(); }}", Pair);
    yield return Of("Stored_FromOneFieldToAnother", $"class A {{ constructor(n) {{ this._x = {Cut}; this._y = 1n; }} swap() {{ const x = this._x; this._x = this._y; this._y = x; }} }}\nexport function f(n) {{ const a = new A(n); a.swap(); return (cut(a._x >> 1n) ^ cut(a._y >> 64n)).toString(); }}", Pair + " A._y$low:word A._y$high:word");
    yield return Of("Stored_IntoAFieldReadWhole", $"class A {{ constructor(n) {{ this._x = {Cut}; this._y = this._x; }} }}\nexport function f(n) {{ const a = new A(n); return cut(a._x >> 64n) + a._y.toString(); }}", "A._x:big A._y:big");
    yield return Of("Stored_IntoAnObjectThatIsNoVariable", $"class A {{ constructor(n) {{ this._x = {Cut}; }} me() {{ return this; }} }}\nexport function f(n) {{ const a = new A(n); a.me()._x = 5n; return cut(a._x >> 1n).toString(); }}", Big);
    // Test design 5: names, classes and closures.
    yield return Of("APublicName", Reads(Cut, "cut(a._x >> 64n)").Replace("_x", "x", StringComparison.Ordinal), "A.x:big");
    yield return Of("ANameThatIsTaken_Low", $"class A {{ constructor(n) {{ this._x = {Cut}; this._x$low = n; }} }}\nexport function f(n) {{ const a = new A(n); return cut(a._x >> 64n).toString() + a._x$low; }}", Big);
    yield return Of("ANameThatIsTaken_InAPair", $"class A {{ constructor(n) {{ this._x = {Cut}; this._x$low = n; }} }}\nexport function f(n) {{ const a = new A(n); return cut((a._x + 1n) >> 60n).toString() + a._x$low; }}", Big);
    yield return Of("ANameThatIsTaken_High", $"class A {{ constructor(n) {{ this._x = {Cut}; this._x$high = n; }} }}\nexport function f(n) {{ const a = new A(n); return cut(a._x >> 64n).toString() + a._x$high; }}", Big);
    yield return Of("TwoClasses", $"class A {{ constructor(n) {{ this._x = {Cut}; }} }}\nclass B {{ constructor(n) {{ this._x = ({Wide} + 1n) & W; }} }}\nexport function f(n) {{ const a = new A(n), b = new B(n); return cut((a._x + b._x) >> 64n).toString(); }}", Pair + " B._x$low:word B._x$high:word");
    yield return Of("ADerivedClass", $"class A {{ constructor(n) {{ this._x = {Cut}; }} }}\nclass B extends A {{ constructor(n) {{ super(n); this.k = 1; }} high() {{ return cut(this._x >> 64n); }} }}\nexport function f(n) {{ return new B(n).high().toString(); }}", Pair);
    yield return Of("AClosure_ReadsTheHighHalf", $"class A {{ constructor(n) {{ this._x = {Cut}; }} sum() {{ let s = 0n; [1, 2].forEach(k => {{ s = cut(s + cut(this._x >> 64n)); }}); return s; }} }}\nexport function f(n) {{ return new A(n).sum().toString(); }}", Big);
    // Test design 6: what fails.
    yield return Of("AStore_WhoseValueThrows", "class A { constructor(n) { this._x = (7n << 70n) & W; } /** @param {number} n @returns {bigint} */ check(n) { if (n > 1) throw new Error('large'); return 3n; } set(n) { this._x = cut(this.check(n)) << 60n; } }\nexport function f(n) { const a = new A(n); try { a.set(n); } catch (e) { return e.message + cut(a._x >> 64n); } return cut(a._x >> 1n).toString(); }", Pair);
  }

  /// <summary>Test design 2 to 6: which fields are two, and that the values are those of the interpreter, on java too.</summary>
  [TestCaseSource(nameof(Cases))]
  public void AField_IsTwoWhereItsReadsAllow(string source, string fields) {
    var module = Script(Helpers + source);
    var words = Same(module);
    var held = new JvmWordFields(words);
    var low = words.Types.SelectMany(type => type.Fields.Where(held.IsHeld).Select(field => field.Name)).ToList();
    if (source.Contains("(cut(a._x)).toString()", StringComparison.Ordinal))
      Assert.That(low, Is.EqualTo(new[] { "_x" }), "one long is enough");
    else
      Assert.That(low, Is.Empty);
    Assert.That(Fields(words), Is.EqualTo(fields.Split(' ')));
    int[] numbers = [0, 1, 2, 7, 1000];
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) { for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n)); } }
      """).Split('\n'), Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n))));
  }

  /// <summary>Test design 3: code that never runs says nothing of a field of words, which stays one <c>long</c>.</summary>
  [Test]
  public void AFieldOfWordsReadWholeWhereNothingRuns_StaysALong() {
    var module = Script(Helpers + """
      class A { constructor(n) { this._x = cut(BigInt(n) * 0x9E3779B97F4A7C15n); } }
      function fail() { throw new Error('never'); }
      export function f(n) { const a = new A(n); if (n > 1) { fail(); return a._x.toString(); } return cut(a._x + 1n).toString(); }
      """);
    var words = Same(module);
    var held = new JvmWordFields(words);
    Assert.That(words.Types.SelectMany(type => type.Fields.Where(held.IsHeld)).Select(field => field.Name), Is.EqualTo(new[] { "_x" }));
  }

  /// <summary>Test design 5: an object in a variable that the stored value writes is not read twice.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AStoreWhoseValueWritesTheObject_StaysABigInteger(bool writes) {
    var type = new IrClassType("Box") { IsSealed = true };
    var field = new IrField("_x", IrType.BigInt, false);
    type.Define([field]);
    type.Inherit(null, []);
    var constructor = new IrConstructor("Box$new");
    type.DefineMembers([constructor], [], [], []);
    var (box, other) = (L("box", IrType.Object(type)), L("other", IrType.Object(type)));
    var number = new IrBigConst((BigInteger.One << 70) + 5);
    IrExpr stored = writes ? new IrBlockValue(new([new IrAssign(box, R(other))]), number) : number;
    IrNew Made() => new(IrType.Object(type), constructor, []);
    var module = new IrModule("Words", [
      Function("Box$new", false, IrType.Void, [L("self", IrType.Object(type))]),
      Function("f", IrType.BigInt, [], [
        new IrDeclare(other, Made()),
        new IrFieldStore(R(other), field, new IrBigConst(0)),
        new IrDeclare(box, Made()),
        new IrFieldStore(R(box), field, stored),
        new IrReturn(Bin(IrBinaryOp.And, Bin(IrBinaryOp.ShiftRight, new IrFieldLoad(R(box), field), new IrConst(IrType.I32, 64)), new IrBigConst(ulong.MaxValue)))
      ])
    ]) { Types = [type] };
    Assert.That(Fields(Run(module)), Is.EqualTo(writes ? new[] { "Box._x:big" } : ["Box._x$low:word", "Box._x$high:word"]));
    var expected = writes ? "0" : "64";
    Assert.That((Called(module, "f"), RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { System.out.println(Words.f()); } }")), Is.EqualTo((expected, expected)));
  }

  private static IEnumerable<TestCaseData> Computed() {
    static IrExpr Big(int value) => new IrBigConst(value);
    static IrExpr Count(int value) => new IrConst(IrType.I32, value);
    TestCaseData Of(string name, IrExpr expression, BigInteger? value) => new TestCaseData(expression, value).SetArgDisplayNames(name);
    yield return Of("sum", Bin(IrBinaryOp.Add, Big(5), Big(3)), 8);
    yield return Of("difference", Bin(IrBinaryOp.Subtract, Big(5), Big(8)), -3);
    yield return Of("and", Bin(IrBinaryOp.And, Big(12), Big(10)), 8);
    yield return Of("or", Bin(IrBinaryOp.Or, Big(12), Big(10)), 14);
    yield return Of("shift by 255", Bin(IrBinaryOp.ShiftLeft, Big(1), Count(255)), BigInteger.One << 255);
    yield return Of("shift by 256, of 257 bits", Bin(IrBinaryOp.ShiftLeft, Big(1), Count(256)), null);
    yield return Of("shift of zero by 256", Bin(IrBinaryOp.ShiftLeft, Big(0), Count(256)), 0);
    yield return Of("shift of zero by 257", Bin(IrBinaryOp.ShiftLeft, Big(0), Count(257)), null);
    yield return Of("shift by -1", Bin(IrBinaryOp.ShiftLeft, Big(4), Count(-1)), null);
    yield return Of("shift by a converted 256", Bin(IrBinaryOp.ShiftLeft, Big(0), new IrConvert(IrType.I32, Big(256))), 0);
    yield return Of("shift by a converted 257", Bin(IrBinaryOp.ShiftLeft, Big(0), new IrConvert(IrType.I32, Big(257))), null);
    yield return Of("shift by a converted -1", Bin(IrBinaryOp.ShiftLeft, Big(4), new IrConvert(IrType.I32, Big(-1))), null);
    yield return Of("shift by a count made a BigInt and converted back", Bin(IrBinaryOp.ShiftLeft, Big(1), new IrConvert(IrType.I32, new IrConvert(IrType.BigInt, Count(128)))), BigInteger.One << 128);
    yield return Of("shift by a converted 127 of eight bits", Bin(IrBinaryOp.ShiftLeft, Big(1), new IrConvert(IrType.I8, Count(127))), BigInteger.One << 127);
    yield return Of("shift by a converted 128 of eight bits", Bin(IrBinaryOp.ShiftLeft, Big(1), new IrConvert(IrType.I8, Count(128))), null);
    yield return Of("shift by a converted double", Bin(IrBinaryOp.ShiftLeft, Big(1), new IrConvert(IrType.I32, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(8)))), null);
    yield return Of("shift by a count made a double", Bin(IrBinaryOp.ShiftLeft, Big(1), new IrConvert(IrType.F64, Count(8))), null);
    yield return Of("product", Bin(IrBinaryOp.Multiply, Big(5), Big(3)), null);
    yield return Of("sum with a variable", Bin(IrBinaryOp.Add, Big(5), R(L("x", IrType.BigInt))), null);
    yield return Of("sum of a variable", Bin(IrBinaryOp.Add, R(L("x", IrType.BigInt)), Big(5)), null);
    yield return Of("a constant", Big(5), 5);
  }

  /// <summary>Test design 7: which operators on constants are computed, at the limits of the count and the result.</summary>
  [TestCaseSource(nameof(Computed))]
  public void AnOperatorOnConstants_IsAConstant(IrExpr expression, BigInteger? value)
    => Assert.That((JvmWords.Constants.Folded(expression) as IrBigConst)?.Value, Is.EqualTo(value));

  /// <summary>Test design 7: a constant of 128 bits is written where it is read, unless something writes the global or others may.</summary>
  [TestCase("none", true)]
  [TestCase("assigned", false)]
  [TestCase("referenced", false)]
  [TestCase("field of a class", false)]
  [TestCase("computed", true)]
  [TestCase("called", false)]
  [TestCase("without a value", false)]
  public void AGlobalConstant_IsWrittenWhereItIsRead(string what, bool isWritten) {
    var mask = new IrGlobal("mask", IrType.BigInt, what switch {
      "computed" => Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.ShiftLeft, new IrBigConst(1), new IrConst(IrType.I32, 128)), new IrBigConst(1)),
      "without a value" => null,
      "called" => new IrCall("one", IrType.BigInt, []),
      _ => new IrBigConst((BigInteger.One << 128) - 1)
    });
    var x = L("x", IrType.BigInt);
    var place = new IrLocal("place", IrType.BigInt) { Mode = IrLocalMode.Ref };
    IrStmt[] more = what switch {
      "assigned" or "without a value" => [new IrGlobalAssign(mask, new IrBigConst(255))],
      "referenced" => [new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(new IrGlobalRef(mask))]))],
      _ => []
    };
    var module = new IrModule("Words", [
      Function("f", IrType.BigInt, [x], [.. more, new IrReturn(Bin(IrBinaryOp.And, R(x), new IrGlobalRef(mask)))]),
      Function("set", false, IrType.Void, [place], new IrRefStore(place, new IrBigConst(255)), new IrReturn(null)),
      Function("one", IrType.BigInt, [], [new IrReturn(new IrBigConst(1))])
    ]) { Globals = [mask] };
    if (what == "field of a class") {
      var type = new IrClassType("Box") { IsSealed = true };
      type.Define([]);
      type.Inherit(null, []);
      type.DefineMembers([], [], [], [mask]);
      module = module with { Types = [type] };
    }

    var words = Run(module);
    Assert.That(IrTree.Nodes(words.Functions[0].Body).OfType<IrGlobalRef>().Any(node => node.Type.IsBigInt), Is.EqualTo(!isWritten));
    var number = (BigInteger.One << 130) + 1000;
    Assert.That(Called(words, "f", number), Is.EqualTo(Called(module, "f", number)));
  }

}
