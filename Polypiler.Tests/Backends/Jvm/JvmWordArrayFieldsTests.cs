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
/// The internal fields of a class that hold an array or a list of BigInt words in <c>long</c> (#3588). The oracles are the
/// interpreter on the module before the pass, <c>ulong</c> of .NET, and java, which reads the types of the fields by reflection.
/// </summary>
[TestFixture]
public sealed class JvmWordArrayFieldsTests {

  private const string Mask = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  /// <summary>A generator as those of Cipher are written: an array of words, its place in it, a shift and a product.</summary>
  private const string Generator = Mask + """
    export class Generator {
      /** @param {bigint} seed */
      constructor(seed) {
        this._state = new Array(16).fill(0n);
        this._p = 0;
        let mix = cut(seed);
        for (let i = 0; i < 16; i++) { mix = cut(mix * 0xD1342543DE82EF95n + 0x9E3779B97F4A7C15n); this._state[i] = mix; }
      }
      /** @returns {bigint} */
      next() {
        const s0 = this._state[this._p];
        this._p = (this._p + 1) & 15;
        let s1 = this._state[this._p];
        s1 = s1 ^ cut(s1 << 31n);
        this._state[this._p] = s1 ^ s0 ^ (s1 >> 11n) ^ (s0 >> 30n);
        return cut(this._state[this._p] * 1181783497276652981n);
      }
    }
    export function f(n) { const g = new Generator(BigInt(n)); let sum = 0n; for (let i = 0; i < 40; i++) sum = sum ^ g.next(); return sum.toString(); }
    """;

  private static readonly IrType _numbers = IrType.Array(IrType.BigInt);

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  private static bool IsWords(IrType type) => type == IrType.Array(IrType.U64) || type == IrType.List(IrType.U64);

  /// <summary>The fields that hold words, as <c>class.field</c>.</summary>
  private static string[] Held(IrModule module) => [.. module.Types.SelectMany(type => type.Fields.Where(field => IsWords(field.Type)).Select(field => $"{type.Name}.{field.Name}"))];

  /// <summary>Holds what java prints of <c>f</c> for some numbers against the interpreter on the module before the pass.</summary>
  private static void RunsAs(IrModule module) {
    int[] numbers = [0, 1, 2, 7, 1000];
    var isWhole = module.Functions.Single(function => function.Name == "f").Parameters[0].Type != IrType.F64;
    var printed = RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) { for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n)); } }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(numbers.Select(n => Called(module, "f", isWhole ? (object)n : (double)n))));
  }

  /// <summary>Test design 1: java against the same steps in <c>ulong</c>; a step makes no <c>BigInteger</c> but its result.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AGenerator_KeepsItsStateInAnArrayOfLong(string profile) {
    static string Expected(int n) {
      var (state, p, mix, sum) = (new ulong[16], 0, (ulong)n, 0UL);
      for (var i = 0; i < 16; ++i)
        state[i] = mix = unchecked((mix * 0xD1342543DE82EF95UL) + 0x9E3779B97F4A7C15UL);
      for (var i = 0; i < 40; ++i) {
        var s0 = state[p];
        p = (p + 1) & 15;
        var s1 = state[p];
        s1 ^= s1 << 31;
        state[p] = s1 ^ s0 ^ (s1 >> 11) ^ (s0 >> 30);
        sum ^= unchecked(state[p] * 1181783497276652981UL);
      }

      return sum.ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Generator);
    var words = Same(module);
    Assert.That(Held(words), Is.EqualTo(new[] { "Generator._state" }));
    Assert.That(words.Functions.Where(function => IrTree.Nodes(function.Body).Any(node => node is IrBinary { Type.IsBigInt: true })).Select(function => function.Name), Has.None.StartsWith("Generator"));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), """
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 50; n++) System.out.println(Words.f(n));
          long[] state = new Generator(java.math.BigInteger.ONE)._state;
          System.out.println(state.length + " " + Long.toUnsignedString(state[0]));
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 50).Select(Expected).Append("16 " + unchecked(0xD1342543DE82EF95UL + 0x9E3779B97F4A7C15UL).ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 2: an element on both sides of the ends of a word, there at first or stored.</summary>
  [TestCase("0xFFFFFFFFFFFFFFFFn", true)]
  [TestCase("0x10000000000000000n", false)]
  [TestCase("-1n", false)]
  public void AnElement_IsAWordOrTheFieldStays(string element, bool isHeld) {
    foreach (var body in new[] { $"this._w = [cut(BigInt(n)), {element}];", $"this._w = [cut(BigInt(n)), 2n]; this._w[1] = {element};", $"this._w = new Array(2).fill({element});" }) {
      var module = Script($"{Mask}class A {{ constructor(n) {{ {body} }} }}\nexport function f(n) {{ const a = new A(n); return ((a._w[1] >> 3n) + a._w[0] * 3n).toString(); }}");
      Assert.That(Held(Same(module)), isHeld ? Is.EqualTo(new[] { "A._w" }) : Is.Empty, body);
      RunsAs(module);
    }
  }

  private const string Pair = "constructor(n) { this._w = [cut(BigInt(n)), 2n]; }";

  /// <summary>Test design 3 to 8 and 10: which fields hold words, and that the module keeps the values of the interpreter.</summary>
  [TestCase("class A { #w; constructor(n) { this.#w = [cut(BigInt(n)), 2n]; } run() { this.#w[0] = cut(this.#w[0] * 3n); return this.#w[0] + this.#w[1]; } }", "return new A(n).run().toString();", "A._w", TestName = "AnArrayField_ThatIsPrivate")]
  [TestCase("class A { constructor(n) { this.w = [cut(BigInt(n)), 2n]; } run() { this.w[0] = cut(this.w[0] * 3n); return this.w[0] + this.w[1]; } }", "return new A(n).run().toString();", "", TestName = "AnArrayField_WithAPublicName")]
  [TestCase("class A { constructor(n) { /** @type {bigint[]} */ this._w = []; for (let i = 0; i < 5; i++) this._w.push(cut(BigInt(n + i))); } run() { this._w.pop(); return this._w[0] * 7n + this._w[3] + BigInt(this._w.length); } }", "return new A(n).run().toString();", "A._w", TestName = "AListField_ThatGrows")]
  [TestCase("class A { constructor(n) { /** @type {bigint[]} */ this._w = []; for (let i = 0; i < n % 3; i++) this._w.push(cut(BigInt(n + i))); } run() { const last = this._w.pop(); return last === undefined ? 7n : last * 5n + BigInt(this._w.length); } }", "return new A(n).run().toString();", "", TestName = "AListField_WhoseLastElementIsUsed")]
  [TestCase("class A { constructor(n) { /** @type {bigint[]} */ this._w = [cut(BigInt(n))]; } run() { this._w.pop(); this._w.pop(); this._w.push(3n); return this._w[0] + BigInt(this._w.length); } }", "return new A(n).run().toString();", "A._w", TestName = "AListField_PoppedWhenEmpty")]
  [TestCase("class A { " + Pair + " run() { const w = this._w; w[1] = cut(w[0] * 5n); this._w[0] = 9n; return w[0] * 1000n + this._w[1]; } }", "return new A(n).run().toString();", "A._w", TestName = "AnArrayField_WithAnotherName")]
  [TestCase("class A { constructor(n) { this._w = [cut(BigInt(n)), 2n]; this._u = this._w; } run() { this._u[1] = 11n; this._w = [this._w[1], this._u[0]]; return this._w[0] * 1000n + this._w[1]; } }", "return new A(n).run().toString();", "A._w A._u", TestName = "AnArrayField_StoredIntoAnother")]
  [TestCase("class A { constructor(n) { this._w = [cut(BigInt(n)), 2n]; this._u = this._w; } run() { this._u[1] = 1n << 70n; return this._w[1] + this._w[0]; } }", "return new A(n).run().toString();", "", TestName = "AnArrayField_WidenedThroughAnother")]
  [TestCase("class A { " + Pair + " /** @returns {bigint[]} */ state() { return this._w; } }", "const w = new A(n).state(); w[0] = 1n << 70n; return (w[0] + w[1]).toString();", "", TestName = "AnArrayField_AMethodGives")]
  [TestCase("class A { " + Pair + " run() { change(this._w); return this._w[0]; } }\n/** @param {bigint[]} w */ export function change(w) { w[0] = 1n << 70n; }", "return new A(n).run().toString();", "", TestName = "AnArrayField_GivenAway")]
  [TestCase("class A { " + Pair + " run() { [1, 2].forEach(k => { this._w[0] = cut(this._w[0] + BigInt(k)); }); return this._w[0]; } }", "return new A(n).run().toString();", "", TestName = "AnArrayField_InAClosure")]
  [TestCase("class A { /** @param {bigint[]} w */ constructor(w) { this._w = w; } run() { return this._w[0] + this._w[1]; } }", "return new A([cut(BigInt(n)), 3n]).run().toString();", "", TestName = "AnArrayField_TakenFromAParameter")]
  [TestCase("class A { " + Pair + " }\nclass B { constructor(n) { this._w = [BigInt(n) << 80n]; } }", "return new A(n)._w[0] + ',' + new B(n)._w[0];", "", TestName = "AnArrayField_WithAWideOneOfItsName")]
  [TestCase("class A { " + Pair + " }\nclass B { constructor(n) { this._w = [cut(5n), 6n]; } }", "return new A(n)._w[0] + ',' + new B(n)._w[0];", "A._w B._w", TestName = "TwoArrayFields_OfOneName")]
  [TestCase("class A { " + Pair + " }\nclass B extends A { constructor(n) { super(n); this._w[1] = cut(this._w[0] * 5n); } more() { return this._w[1]; } }", "return new B(n).more().toString();", "A._w", TestName = "AnArrayField_OfTheBaseClass")]
  [TestCase("class A { " + Pair + " }\nclass B { constructor(n) { this.a = new A(n); /** @type {A[]} */ this.all = [this.a, new A(n + 1)]; } }", "const b = new B(n); let sum = 0n; for (const a of b.all) sum = sum + a._w[0]; return (sum * b.a._w[1]).toString();", "A._w", TestName = "AnArrayField_OfAClassInAnother")]
  [TestCase("class A { " + Pair + " }\nconst one = new A(5);", "one._w[1] = cut(BigInt(n)); const get = () => one._w[1] + 1n; return (one._w[0] + get()).toString();", "", TestName = "AnArrayField_OfAGlobalObjectAndAClosure")]
  [TestCase("class A { " + Pair + " }\nconst one = new A(5);", "one._w[1] = cut(BigInt(n)); return (one._w[0] + one._w[1]).toString();", "A._w", TestName = "AnArrayField_OfAGlobalObject")]
  [TestCase("class A { " + Pair + " /** @param {number} n @returns {bigint} */ check(n) { if (n > 1) throw new Error('large'); return 3n; } set(n) { this._w[0] = cut(this.check(n)); } }", "const a = new A(n); try { a.set(n); } catch (e) { return e.message + a._w[0]; } return a._w[0].toString();", "A._w", TestName = "AnArrayField_WhoseElementThrows")]
  [TestCase("class A { constructor(n) { /** @type {bigint[] | null} */ this._w = null; if (n > 1) this._w = [cut(BigInt(n)), 2n]; } run() { if (this._w === null) return 1n; const w = this._w; this._w = null; return w[0] + (this._w == null ? 5n : 6n); } }", "return new A(n).run().toString();", "A._w", TestName = "AnArrayField_ThatMayBeNull")]
  public void AnArrayField_HoldsWordsWhereItIsInternal(string classes, string body, string held) {
    var module = Script($"{Mask}{classes}\nexport function f(n) {{ {body} }}");
    var before = module.Types.SelectMany(type => type.Fields).ToList();
    Assert.That(Held(Same(module)), Is.EquivalentTo(held.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    Assert.That(module.Types.SelectMany(type => type.Fields), Is.EqualTo(before).Using<IrField>(ReferenceEqualityComparer.Instance.Equals));
    RunsAs(module);
  }

  /// <summary>
  /// An optional BigInt (#2850) is the reference, null for none: made, tested, unwrapped, taken off a list, and the left side of <c>??</c>.
  /// The interpreter is the oracle of <see cref="RunsAs"/>; the numbers are wider than any box.
  /// </summary>
  [TestCase("const x = maybe(n); if (x === null) return 'none'; return (x + 1n).toString();")]
  [TestCase("const x = maybe(n); return (x ?? 9n).toString();")]
  [TestCase("const x = maybe(n); return x ? 'true' : 'false';")]
  [TestCase("const x = maybe(n); try { return (1n + x).toString(); } catch (e) { return 'throws'; }")]
  [TestCase("/** @type {bigint[]} */ const w = []; for (let i = 0; i < n % 4; i++) w.push(BigInt(i) << 70n); const last = w.pop(), first = w.shift(); return (last === undefined ? '-' : last.toString()) + (first === undefined ? '-' : first.toString()) + w.length;")]
  public void AnOptionalBigInt_IsTheReference(string body)
    => RunsAs(Same(Script($"/** @param {{number}} n @returns {{bigint|null}} */\nfunction maybe(n) {{ return n % 2 === 0 ? null : BigInt(n) << 70n; }}\nexport function f(n) {{ {body} }}")));

  private static IrModule Sharp(string source) {
    var imported = Polypiler.Core.Frontends.CSharp.CSharpFrontend.Import("Words.cs", "using System; using System.Collections.Generic;\n" + source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Words" };
  }

  private const string Cell = """
    public class Cell {
      internal ulong[] w;
      public Cell(int n) { this.w = new ulong[2]; this.w[0] = (ulong)n * 77777777777UL; this.w[1] = 3; }
      public ulong Sum() { return this.w[0] * 5 + this.w[1]; }
    }

    """;

  /// <summary>Test design 8 and 9: whatever names the class of the field names the new one, or keeps the field as it is.</summary>
  [TestCase("", "var all = new List<Cell>(); all.Add(new Cell(n)); all.Add(new Cell(n + 1)); var list = new List<Cell>(); foreach (var one in all) list.Add(one); return (list[1].w[0] + (ulong)list.Count).ToString();", true, TestName = "AClass_InAList")]
  [TestCase("", "var map = new Dictionary<int, Cell>(); map[n] = new Cell(n); return map[n].Sum().ToString();", true, TestName = "AClass_InAMap")]
  [TestCase("", "Func<int, Cell> make = k => { var made = new Cell(k); made.w[1] = 9; return made; }; return make(n).w[1].ToString();", true, TestName = "AClass_InAFunctionThatWrites")]
  [TestCase("", "Func<int, Cell> make = k => new Cell(k); return make(n).Sum().ToString();", true, TestName = "AClass_InAFunction")]
  [TestCase("public sealed class More : Cell { public More(int n) : base(n) { this.w[1] = 4; } }", "Cell c = new Cell(n); if (n > 2) c = new More(n); string kind = c is More ? \"more\" : \"cell\"; var m = c as More; return kind + (m == null ? 1UL : m.w[1]).ToString() + c.Sum();", true, TestName = "AClass_ThatIsTestedAndCast")]
  [TestCase("public class Pair { public Cell Left { get; } public Cell Right { get; set; } public Pair(int n) { this.Left = new Cell(n); this.Right = this.Left; } }", "var p = new Pair(n); p.Right.w[1] = 8; return p.Left.Sum().ToString();", true, TestName = "AClass_BehindAProperty")]
  [TestCase("public sealed class Oops : Exception { internal ulong[] w; public Oops(int n) : base(\"oops\") { this.w = new ulong[1]; this.w[0] = (ulong)n; } }", "try { if (n > 1) throw new Oops(n); return new Cell(n).Sum().ToString(); } catch (Oops e) { return e.Message + e.w[0]; }", true, TestName = "AClass_ThatIsCaught")]
  [TestCase("public sealed class Open : IDisposable { internal ulong[] w; public Open(int n) { this.w = new ulong[1]; this.w[0] = (ulong)n; } public void Dispose() { this.w[0] = 0; } }", "using (var o = new Open(n)) { return (o.w[0] + new Cell(n).w[0]).ToString(); }", true, TestName = "AClass_ThatIsDisposed")]
  [TestCase("public sealed record Entry(Cell Cell, int Index);", "var s = new Entry(new Cell(n), 1); return (s.Cell.w[0] + (ulong)s.Index).ToString();", true, TestName = "AClass_InARecord")]
  [TestCase("public interface IHas { Cell Cell { get; } } public sealed class Has : IHas { private readonly Cell _cell; public Has(int n) { this._cell = new Cell(n); } public Cell Cell { get { return this._cell; } } }", "IHas h = new Has(n); return h.Cell.Sum().ToString();", false, TestName = "AClass_InAnInterface")]
  [TestCase("public sealed class Box<T> { private readonly T _value; public Box(T value) { this._value = value; } public T Get() { return this._value; } }", "var b = new Box<Cell>(new Cell(n)); return b.Get().Sum().ToString();", false, TestName = "AClass_InAGenericOne")]
  [TestCase("public static class Same { public static T Of<T>(T value) { return value; } }", "return Same.Of<Cell>(new Cell(n)).Sum().ToString();", false, TestName = "AClass_InAGenericFunction")]
  public void AClassThatIsNamed_IsNamedAnewEverywhere(string types, string body, bool canChange) {
    var module = Sharp($$"""
      {{Cell}}{{types}}
      public static class Words { public static string f(int n) { {{body}} } }
      """);
    Assert.That(JvmWords.Classes.CanChange(module, field => field.Name == "w"), Is.EqualTo(canChange));
    if (!canChange)
      return;

    // A field that is another one of the same type: only the names of the classes and fields change.
    var fields = module.Types.SelectMany(type => type.Fields).Where(field => field.Name == "w").ToDictionary(field => field, field => field with { }, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    var changed = JvmWords.Classes.Run(module, fields);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(changed.Types.Select(type => type.Name), Is.EqualTo(module.Types.Select(type => type.Name)));
    Assert.That(changed.Types.Where(type => type.Fields.Any(fields.ContainsKey)), Is.Empty);
    foreach (var n in new[] { 0, 1, 2, 7, 1000 })
      Assert.That(Called(changed, "f", n), Is.EqualTo(Called(module, "f", n)));
    RunsAs(changed);
  }

  /// <summary>Test design 9: the fields whose arrays can change their type, by where they are declared.</summary>
  [TestCase("class", true)]
  [TestCase("beside an instantiation", true)]
  [TestCase("record", false)]
  [TestCase("property", false)]
  [TestCase("struct", false)]
  [TestCase("named by a struct", false)]
  [TestCase("in a struct too", false)]
  [TestCase("in the first value of a global", false)]
  [TestCase("with a struct inside", false)]
  [TestCase("of an instantiation", false)]
  public void AnArrayField_CanChangeInAPlainClass(string place, bool canChange) {
    var field = new IrField("_w", _numbers, false);
    var type = new IrClassType("Cell") { IsRecord = place == "record", Origin = place == "of an instantiation" ? new("Cell", ["T"], [IrType.I32], []) : null };
    type.Define([field]);
    type.Inherit(null, []);
    type.DefineMembers([], [], place == "property" ? [new IrProperty("W", _numbers) { BackingField = field }] : [], []);
    var inside = new IrStructType("Inside", [new IrField("X", IrType.I32, false)]);
    inside.Nest(new("Inside", type));
    IrTypeDeclaration[] types = place switch {
      "with a struct inside" => [type, inside],
      "beside an instantiation" => [type, Defined(new IrClassType("Box") { Origin = new("Box", ["T"], [IrType.I32], []) })],
      "struct" => [new IrStructType("Slot", [field])],
      "named by a struct" => [type, new IrStructType("Slot", [new IrField("Cell", IrType.Object(type), false)])],
      "in a struct too" => [type, new IrStructType("Slot", [new IrField("_w", _numbers, false)])],
      _ => [type]
    };
    IrGlobal[] globals = place == "in the first value of a global" ? [new("g", _numbers, new IrFieldLoad(new IrNull(IrType.Object(type)), field))] : [];
    Assert.That(JvmWordFields.InternalArrays(new IrModule("Words", []) { Types = types, Globals = globals }), canChange ? Is.EquivalentTo(new[] { "_w" }) : Is.Empty);
  }

  private static IrClassType Defined(IrClassType type) {
    type.Define([]);
    return type;
  }

  /// <summary>Every kind of type that can name a class.</summary>
  private static IrType[] Kinds(IrType named) => [
    named, IrType.Array(named), IrType.Array(IrType.List(named)), IrType.List(named), IrType.Map(IrType.String, named, MapOrder.Insertion), IrType.Set(named, MapOrder.Insertion),
    IrType.Sequence(named, true), IrType.Cursor(named), IrType.Async(named, true), IrType.Optional(named, IrMissing.Undefined), IrType.Function(named, named, IrType.I32), IrType.Function(IrType.Void, named), IrType.Union(named, IrType.String)
  ];

  /// <summary>Test design 9: a struct that names the class in any way keeps it as it is.</summary>
  [Test]
  public void AStruct_ThatNamesAClassKeepsIt() {
    var cell = new IrClassType("Cell");
    cell.Define([new IrField("_w", _numbers, false)]);
    foreach (var kind in Kinds(IrType.Object(cell)))
      Assert.That(JvmWords.Classes.CanChange(new IrModule("Words", []) { Types = [cell, new IrStructType("Slot", [new IrField("X", kind, false)])] }, field => field.Name == "_w"), Is.False, kind.ToString());
  }

  /// <summary>Test design 8: the nodes that name a class and that no frontend writes around one with such a field.</summary>
  [Test]
  public void AClass_IsNamedAnewInEveryNode() {
    var field = new IrField("_w", _numbers, false);
    var cell = new IrClassType("Cell");
    cell.Define([field]);
    var old = IrType.Object(cell);
    var union = IrType.Union(old, IrType.String);
    var place = new IrLocal("place", old) { Mode = IrLocalMode.Ref };
    var (one, key, sequence, made) = (L("one", old), L("key", IrType.String), L("sequence", IrType.Sequence(old, true)), field with { Type = IrType.Array(IrType.U64) });
    var map = L("map", IrType.Map(IrType.String, old, MapOrder.Insertion));
    var nothing = new IrBlock([]);
    var body = new IrBlock([
      new IrRefStore(place, new IrRefLoad(place)),
      new IrExprStmt(new IrBind(one, new IrNull(old))),
      new IrExprStmt(new IrUnionOf(union, 0, R(one))),
      new IrFor(new IrConst(IrType.Bool, 0), nothing, nothing) { PerIteration = [one] },
      new IrForEachCollection(R(map), EnumerationMode.Checked, key, one, nothing),
      new IrForEachCollection(R(map), EnumerationMode.Checked, null, null, nothing),
      new IrForEachSequence(one, R(sequence), nothing)
    ]);
    var module = JvmWords.Classes.Run(new("Words", [new("f", false, IrType.Void, [place, map, sequence], [one, key], body)]) { Types = [cell] }, new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance) { [field] = made });
    var (function, anew) = (module.Functions[0], IrType.Object((IrClassType)module.Types[0]));
    var (thePlace, theOne, statements) = (function.Parameters[0], function.Locals[0], function.Body.Statements);
    Assert.Multiple(() => {
      Assert.That((thePlace.Type, thePlace.Mode, theOne.Type), Is.EqualTo((anew, IrLocalMode.Ref, anew)));
      Assert.That(function.Locals[1], Is.SameAs(key));
      Assert.That(((IrRefStore)statements[0]).Reference, Is.SameAs(thePlace));
      Assert.That(((IrRefLoad)((IrRefStore)statements[0]).Value).Reference, Is.SameAs(thePlace));
      Assert.That(((IrRefStore)statements[0]).Value.Type, Is.EqualTo(anew));
      Assert.That(((IrBind)((IrExprStmt)statements[1]).Expression).Local, Is.SameAs(theOne));
      Assert.That(((IrUnionOf)((IrExprStmt)statements[2]).Expression).Union, Is.EqualTo(IrType.Union(anew, IrType.String)));
      Assert.That(((IrFor)statements[3]).PerIteration[0], Is.SameAs(theOne));
      Assert.That((((IrForEachCollection)statements[4]).Element, ((IrForEachCollection)statements[4]).Value), Is.EqualTo((key, theOne)));
      Assert.That((((IrForEachCollection)statements[5]).Element, ((IrForEachCollection)statements[5]).Value), Is.EqualTo(((IrLocal?)null, (IrLocal?)null)));
      Assert.That(((IrForEachSequence)statements[6]).Element, Is.SameAs(theOne));
    });
  }

  /// <summary>Test design 8: every kind of type that can name a class, and every part a class can have.</summary>
  [Test]
  public void AClass_IsNamedAnewInEveryKindOfType() {
    IrType[] others = [IrType.Span(IrType.U8), IrType.I32, IrType.String];
    var field = new IrField("_w", _numbers, false);
    var cell = new IrClassType("Cell") { Visibility = IrVisibility.Internal };
    cell.Define([field]);
    var part = new IrClassType("Part");
    part.Define([]);
    part.Nest(new("Part", cell));
    var inner = new IrClassType("Inner");
    inner.Define([]);
    inner.Nest(new("Inner", null));
    var holder = new IrClassType("Holder") { IsShape = true };
    holder.Define([.. Kinds(IrType.Object(cell)).Concat(others).Select((type, index) => new IrField($"f{index}", type, false))]);
    holder.Inherit(null, []);
    holder.Nest(new("Holder", new IrInterfaceType("Outside")));
    var one = new IrGlobal("one", IrType.Object(holder), null);
    holder.DefineMembers([], [], [new IrProperty("P", IrType.Object(cell)) { BackingField = holder.Fields[0] }, new IrProperty("Q", IrType.I32)], [one]);
    holder.DefineInstance(one);
    holder.DefineValue("same", [holder.Fields[0], holder.Fields[^1]], null);
    var made = field with { Type = IrType.Array(IrType.U64) };
    var module = JvmWords.Classes.Run(new("Words", []) { Types = [cell, part, inner, holder], Globals = [one] }, new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance) { [field] = made });
    var types = module.Types.Cast<IrClassType>().ToList();
    Assert.Multiple(() => {
      Assert.That((types[0].Fields[0], types[0].Visibility, types[0].HasMembers, types[0].HasHierarchy), Is.EqualTo((made, IrVisibility.Internal, false, false)));
      Assert.That(types[1].Nesting!.Outer, Is.SameAs(types[0]));
      Assert.That(types[2], Is.SameAs(inner));
      Assert.That(types[3].Fields.Select(member => member.Type), Is.EqualTo(Kinds(IrType.Object(types[0])).Concat(others)));
      Assert.That(types[3].Fields[^1], Is.SameAs(holder.Fields[^1]));
      Assert.That((types[3].IsShape, types[3].Properties[0].Type, types[3].Properties[1].BackingField), Is.EqualTo((true, IrType.Object(types[0]), (IrField?)null)));
      Assert.That(types[3].Properties[0].BackingField, Is.SameAs(types[3].Fields[0]));
      Assert.That(types[3].EqualityFields[0], Is.SameAs(types[3].Fields[0]));
      Assert.That(types[3].Instance, Is.SameAs(module.Globals[0]).And.SameAs(types[3].StaticFields[0]));
      Assert.That(module.Globals[0].Type, Is.EqualTo(IrType.Object(types[3])));
      Assert.That(holder.Fields[0].Type, Is.EqualTo(IrType.Object(cell)));
    });
  }

}
