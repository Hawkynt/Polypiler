using System;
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
/// The internal fields in which a word of BigInt is gathered (#3607), as the state of a generator is from the bytes of its
/// seed. The oracles are the interpreter on the module before the pass, <c>BinaryPrimitives</c> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordGatheredFieldsTests {

  private const string Mask = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }
    /** @param {bigint} v @returns {bigint} */
    function wide(v) { let whole = v; whole = whole | (1n << 90n); return whole; }

    """;

  private const string Byte = "this._s = (this._s << 8n) | BigInt(b[i]);";
  private const string Eight = "for (let i = 0; i < Math.min(b.length, 8); ++i) ";

  /// <summary>A class whose method gathers its bytes in <c>_s</c>, and an exported function that gives it a number of them.</summary>
  private static IrModule Gatherer(string body, string members = "", string functions = "") => Script($$"""
    {{Mask}}
    {{functions}}
    class G {
      constructor() { this._s = 0n; this._n = 0; }
      /** @param {uint8[]} b */
      seed(b) { this._s = 0n; {{body}} }
      {{members}}
    }
    export function f(n) {
      /** @type {uint8[]} */ const b = [];
      for (let i = 0; i < n % 40; i++) b.push((i * 37 + 129) & 255);
      const g = new G();
      g.seed(b);
      return (g._s * 3n).toString();
    }
    """);

  private static bool IsHeld(IrModule module) {
    var fields = new JvmWordFields(module);
    return module.Types.SelectMany(type => type.Fields).Where(field => field.Name == "_s").All(fields.IsHeld);
  }

  /// <summary>Test design 1: java against .NET, which reads the same bytes.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AStateGatheredInItsField_IsALong(string profile) {
    static string Expected(int length) {
      var bytes = Enumerable.Range(0, Math.Min(length, 8)).Select(index => (byte)((index * 37) + 129)).ToArray();
      return ((UInt128)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian([.. new byte[8 - bytes.Length], .. bytes]) * 3).ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Gatherer(Eight + Byte);
    Assert.That(IsHeld(Same(module)), Is.True);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target), """
      public class Harness { public static void main(String[] args) throws Exception {
        for (int n = 0; n <= 12; n++) System.out.println(Words.f(n));
        System.out.println(G.class.getField("_s").getType());
      } }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 13).Select(Expected).Append("long")));
  }

  /// <summary>Test design 2 to 6: which numbers a field gathers are words, and that the values are those of the interpreter.</summary>
  [TestCase(Eight + Byte, true, TestName = "Gathered_FromEightBytes")]
  [TestCase("for (let i = 0; i < Math.min(b.length, 9); ++i) " + Byte, false, TestName = "Gathered_FromNineBytes")]
  [TestCase("for (let i = 0; i < b.length; ++i) " + Byte, false, TestName = "Gathered_WithoutABound")]
  [TestCase("for (let i = 0; i < 8; ++i) this._s = (this._s << 8n) | BigInt(i);", true, TestName = "Gathered_ACountedLoop")]
  [TestCase("this._s = 0xFFFFFFFFn; this._s = this._s << 32n;", true, TestName = "Shifted_ByTheRestOfTheWord")]
  [TestCase("this._s = 0xFFFFFFFFn; this._s = this._s << 33n;", false, TestName = "Shifted_ByOneMore")]
  [TestCase("if (b.length > 3) this._s = 255n; else this._s = 65535n; this._s = this._s << 48n;", true, TestName = "Joined_OfTwoBranches")]
  [TestCase("if (b.length > 3) this._s = 255n; else this._s = 65536n; this._s = this._s << 48n;", false, TestName = "Joined_OfAWiderBranch")]
  [TestCase("if (b.length > 3) this._s = cut(this._s + 5n); this._s = this._s << 8n;", true, TestName = "Joined_OfAKnownNumber")]
  [TestCase("const o = new G(); this._s = 5n; o._s = 1n << 63n; this._s = this._s << 8n;", false, TestName = "Written_ThroughAnotherObject")]
  [TestCase("const o = this; this._s = 5n; o._s = 1n << 63n; this._s = this._s << 8n;", false, TestName = "Written_ThroughAnAlias")]
  [TestCase("let o = new G(); o._s = 5n; o = this; o._s = o._s << 8n;", false, TestName = "Read_OfAnotherObjectInTheVariable")]
  [TestCase("this._s = 5n; this.put(); this._s = this._s << 8n;", false, TestName = "Written_ByAMethod")]
  [TestCase("this._s = 5n; put(this); this._s = this._s << 8n;", false, TestName = "Written_ByAFunction")]
  [TestCase("this._s = 5n; const k = add(b.length, 3); this._s = this._s << BigInt(k & 7);", true, TestName = "NotWritten_ByAFunction")]
  [TestCase("this._n = b.length; const c = [1, 2, 3]; c.push(b.length); this._s = 5n; this._s = this._s << BigInt(c[1] & 7);", true, TestName = "NotWritten_ByAReadOfAList")]
  [TestCase("if (b.length > 50) { this._s = 5n; this._s = never(this); } this._s = 7n;", true, TestName = "Written_WhatNeverComes")]
  [TestCase("if (b.length > 50) { try { this._s = 5n; } finally { never(this); } } this._s = 7n;", true, TestName = "Written_InFrontOfAFinallyWithoutAnEnd")]
  [TestCase("this._s = 5n; try { this._s = 7n; if (b.length < 50) return; throw new Error('long'); } finally { this._s = this._s << 56n; }", false, TestName = "Written_InAFinallyBehindAReturn")]
  [TestCase("const later = () => { this._s = 1n << 63n; }; this._s = 5n; later(); this._s = this._s << 8n;", false, TestName = "Written_ByAClosure")]
  [TestCase("this._s = 5n; try { this._s = 1n << 63n; if (b.length > 3) throw new Error('x'); this._s = 5n; } catch (e) { this._s = this._s << 8n; }", false, TestName = "Written_InFrontOfAThrow")]
  [TestCase("this._s = 5n; try { this._s = 7n; } finally { this._s = 1n << 63n; } this._s = this._s << 8n;", false, TestName = "Written_InAFinally")]
  [TestCase("for (let i = 0; i < 2; ++i) { this._s = 5n; try { if (b.length > 3) break; } finally { this._s = 1n << 63n; } } this._s = this._s << 8n;", false, TestName = "Written_InAFinallyABreakPasses")]
  [TestCase("this._s = 5n; for (const x of [1, 2, 3]) { this._s = this._s << 8n; if (x > b.length) break; }", false, TestName = "Gathered_OverACollection")]
  public void AField_IsAWordWhileItsNumberIsFollowed(string body, bool isWord) => Assert.That(IsHeld(Same(Gatherer(body, "put() { this._s = 1n << 63n; }", """
    /** @param {G} g */
    function put(g) { g._s = 1n << 63n; }
    /** @param {G} g @returns {bigint} */
    function never(g) { g._s = 1n; let n = 0n; while (true) n = (n + 1n) & M; return n; }
    /** @param {number} a @param {number} b @returns {number} */
    function add(a, b) { let sum = a; for (let i = 0; i < b; i++) sum += i; return sum; }
    """))), Is.EqualTo(isWord));

  /// <summary>A class with the field <c>_s</c>, whose constructor does nothing.</summary>
  private static IrClassType Box(string name, IrInterfaceType? contract = null, IrMethod? method = null) {
    var type = new IrClassType(name) { IsSealed = true };
    type.Define([new IrField("_s", IrType.BigInt, false)]);
    type.Inherit(null, contract is null ? [] : [contract]);
    type.DefineMembers([new IrConstructor(name + "$new")], method is null ? [] : [method], [], []);
    return type;
  }

  private static IrFunction Constructor(IrClassType type) => Function(type.Name + "$new", false, IrType.Void, [L("self", IrType.Object(type))]);

  private static IrDeclare New(IrLocal local, IrClassType type) => new(local, new IrNew(IrType.Object(type), type.Constructors[0], []));

  private static IrFieldLoad State(IrLocal box) => new(R(box), box.Type.ClassType!.Fields[0]);

  private static IrFieldStore Put(IrLocal box, IrExpr value) => new(R(box), box.Type.ClassType!.Fields[0], value);

  private static IrBinary ShiftedState(IrLocal box) => Bin(IrBinaryOp.ShiftLeft, State(box), I(8));

  private static IrBigConst Power(int exponent) => new(BigInteger.One << exponent);

  /// <summary>Holds that a field that may have been written unseen is no word where it is shifted, and what <c>f</c> gives.</summary>
  private static void StaysWhole(IrModule module, BigInteger expected) {
    var text = expected.ToString(CultureInfo.InvariantCulture);
    var words = Run(module);
    Assert.That((Called(module, "f"), Called(words, "f"), IsHeld(words)), Is.EqualTo((text, text, false)));
  }

  /// <summary>Test design 5: two variables of one name, one inside the scope of the other, hold objects of two classes: each has a field of its own.</summary>
  [Test]
  public void TwoVariablesOfOneName_HoldFieldsOfTheirOwn() {
    var (outer, inner) = (Box("Outer"), Box("Inner"));
    var (a, b) = (L("box", IrType.Object(outer)), L("box", IrType.Object(inner)));
    StaysWhole(new("Words", [
      Constructor(outer), Constructor(inner),
      Function("f", IrType.BigInt, [], New(a, outer), New(b, inner), Put(a, Power(60)), Put(b, Power(0)), Put(a, ShiftedState(a)), new IrReturn(State(a)))
    ]) { Types = [outer, inner] }, BigInteger.One << 68);
  }

  /// <summary>Test design 5: a write through a reference to a field is none the walk sees, so such a field is not followed.</summary>
  [Test]
  public void AFieldAReferenceIsBoundTo_IsNotFollowed() {
    var type = Box("Box");
    var (box, place) = (L("box", IrType.Object(type)), new IrLocal("place", IrType.BigInt) { Mode = IrLocalMode.Ref });
    StaysWhole(new("Words", [
      Constructor(type),
      Function("f", IrType.BigInt, [], New(box, type), Put(box, Power(0)), new IrDeclare(place, new IrRef(State(box))), new IrRefStore(place, Power(60)), Put(box, ShiftedState(box)), new IrReturn(State(box)))
    ]) { Types = [type] }, BigInteger.One << 68);
  }

  /// <summary>Test design 8: nothing is known of a field around the elements of a list, though this one is empty.</summary>
  [Test]
  public void AFieldInALoopOverAList_IsForgotten() {
    var type = Box("Box");
    var (box, list, element) = (L("box", IrType.Object(type)), L("list", IrType.List(IrType.I32)), L("element", IrType.I32));
    StaysWhole(new("Words", [
      Constructor(type),
      Function("f", IrType.BigInt, [], New(box, type), Put(box, Power(0)),
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, list.Type, [I(1), I(2)])),
        new IrForEachCollection(R(list), EnumerationMode.Checked, element, null, Block(Put(box, Power(1)))),
        Put(box, ShiftedState(box)), new IrReturn(State(box)))
    ]) { Types = [type] }, 512);
  }

  /// <summary>Test design 7: what gives a resource back is code of the module, which may write the field.</summary>
  [Test]
  public void AFieldBehindAResource_IsForgotten() {
    var (contract, dispose, signature) = IrDisposable.Declare();
    var type = Box("Box", contract, new IrMethod("Dispose", "Box$Dispose", false) { Implements = [dispose] });
    var (box, resource, self) = (L("box", IrType.Object(type)), L("resource", IrType.Object(type)), L("self", IrType.Object(type)));
    StaysWhole(new("Words", [
      signature, Constructor(type),
      Function("Box$Dispose", false, IrType.Void, [self], Put(self, Power(60)), new IrReturn(null)),
      Function("f", IrType.BigInt, [], New(box, type),
        new IrUsing(resource, R(box), dispose, Block(Put(box, Power(0)))),
        Put(box, ShiftedState(box)), new IrReturn(State(box)))
    ]) { Types = [contract, type] }, BigInteger.One << 68);
  }

}
