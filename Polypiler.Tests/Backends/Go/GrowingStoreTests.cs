using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Backends.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Stores into a list, each of which asks whether it is one at the length of the list, which appends (#4154). The packages are built, run
/// and compared with JavaScript in <c>tests/features/lang/go/be-go-known-lengths.feature</c>.
/// </summary>
[TestFixture]
public sealed class GrowingStoreTests {

  private static IrModule Import(string source) => JavaScriptFrontend.Import("m.js", source).Module!;

  /// <summary>How the stores of a source end: <c>=</c> for one that never appends, <c>+</c> for one that always does, <c>?</c> for one that asks.</summary>
  private static string Stores(string source) => Stores(Import(source));

  private static string Stores(IrModule module) {
    var written = GoKnownLengths.Run(module);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    return string.Concat(written.Functions.SelectMany(function => Statements(function.Body)).OfType<IrIf>().Where(test => test.Then.Statements is [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd } }])
      .Select(test => test.Condition switch { IrConst { Value: 0 } => '=', IrConst => '+', _ => '?' }));
  }

  private static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => (statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Statements).Prepend(statement));

  private static string Text(string source) => string.Join("\n", GoFixtures.Translate(Import(source)).Files!.Select(file => file.Content));

  // ---- Lists that never grow ----------------------------------------------------------------------

  [TestCase("w[n & 3] = 7;", "=")]
  [TestCase("for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; w[n & 3] = 7;", "==")]
  [TestCase("w[n & 3] = 7; w[3] = 8;", "==")]
  [TestCase("w[4] = 7;", "+")]
  [TestCase("w[5] = 7;", "=")]
  [TestCase("w[n & 7] = 7;", "?")]
  [TestCase("for (let i = 0; i < 5; i++) w[i] = (n * i) >>> 0;", "?")]
  public void AStoreBelowTheLength_DoesNotAsk(string stores, string expected)
    => Assert.That(Stores("export function f(n) { const w = new Array(4); " + stores + " return w[0] + w[3]; }"), Is.EqualTo(expected));

  /// <summary>One store that may append leaves the others of the list open behind it, and those in front of it in a loop.</summary>
  [Test]
  public void AStoreThatMayAppend_IsGivenUp() => Assert.Multiple(() => {
    Assert.That(Stores("export function f(n) { const w = new Array(4); w[3] = 1; w[n & 7] = 7; w[2] = 2; return w[0] + w[3]; }"), Is.EqualTo("=?="), "a list only gets longer by it");
    Assert.That(Stores("export function f(n, k) { const w = new Array(4); for (let i = 0; i < 9; i++) { w[k | 0] = 1; w[n & 3] = 2; } return w[0] + w[3]; }")[0], Is.EqualTo('?'));
  });

  // ---- Lists filled from their start --------------------------------------------------------------

  [TestCase("const w = []; for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; return w[3];", "+", TestName = "AFilledList(from its start)")]
  [TestCase("const w = [], v = []; for (let i = 0; i < 4; i++) { w[i] = (n * i) >>> 0; v[i] = (n + i) >>> 0; } return w[3] + v[1];", "++", TestName = "AFilledList(two in one loop)")]
  [TestCase("const w = [5]; for (let i = 1; i < 4; i++) w[i] = (n * i) >>> 0; return w[3];", "+", TestName = "AFilledList(from its second element)")]
  [TestCase("const w = []; for (let i = 0; i < 4; i++) { if (i === n) continue; w[i] = (n * i) >>> 0; } return w[0];", "?", TestName = "AFilledList(a pass left early)")]
  [TestCase("const w = []; for (let i = 0; i < 4; i++) { if (i !== n) w[i] = (n * i) >>> 0; } return w[0];", "?", TestName = "AFilledList(a store in a branch)")]
  [TestCase("const w = []; for (let i = 0; i < 4; i += 2) w[i] = (n * i) >>> 0; return w[0];", "?", TestName = "AFilledList(steps of two)")]
  [TestCase("const w = []; for (let i = 0; i < 4; i++) { w[i] = (n * i) >>> 0; if (n === 9) { w.push(1); w.push(2); } } return w[0];", "?", TestName = "AFilledList(another append)")]
  [TestCase("let w = []; for (let i = 0; i < 4; i++) { w = [1]; w[i] = (n * i) >>> 0; } return w[0];", "?", TestName = "AFilledList(another list in each pass)")]
  [TestCase("let s = 0; for (let r = 0; r < 3; r++) { const w = []; for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; s += w[3]; } return s;", "+", TestName = "AFilledList(once in each pass of another loop)")]
  public void AFilledList_IsAppendedTo(string body, string expected) => Assert.That(Stores("export function f(n) { " + body + " }"), Is.EqualTo(expected));

  /// <summary>Behind a loop that fills a list, what stands there is asked for in the round that knows it.</summary>
  [Test]
  public void BehindAFilledList_TheOthersAreShown()
    => Assert.That(Stores("export function f(n) { const w = []; for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; const v = new Array(4); v[n & 3] = 1; return w[0] + v[0]; }"), Is.EqualTo("+="));

  // ---- Lists of their own ---------------------------------------------------------------------------

  private const string Made = "function made(n) { const r = new Array(4); r[n & 3] = 5; return r; } ";

  /// <summary>A second list of the type, which something may make longer, is another one where neither has a second name.</summary>
  [TestCase("const v = [1]; v[k | 0] = 2; w[n & 3] = v[0];", "=?=", TestName = "AListOfItsOwn(another one grows)")]
  [TestCase("const v = made(1); v[k | 0] = 2; w[n & 3] = v[0];", "=?=", TestName = "AListOfItsOwn(another one a function gives grows)")]
  [TestCase("w[k | 0] = 2; w[n & 3] = 3;", "=?=", TestName = "AListOfItsOwn(it grows itself)")]
  public void AListOfItsOwn_IsNoOther(string body, string expected)
    => Assert.That(Stores(Made + "export function f(n, k) { const w = new Array(4); " + body + " return w[0]; }"), Is.EqualTo(expected));

  private static readonly IrType _ints = IrType.List(IrType.I32);
  private static readonly IrLocal _l = L("l", _ints);
  private static readonly IrLocal _m = L("m", _ints);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", IrType.Array(_ints));

  private static IrCollection On(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrCollection Three() => On(IrCollectionOp.ListOf, _ints, I(1), I(2), I(3));

  private static IrStmt Clear(IrLocal list) => new IrExprStmt(On(IrCollectionOp.ListClear, IrType.Void, R(list)));

  private static IrStmt Store(IrLocal list, IrExpr index) => new IrIf(Bin(IrBinaryOp.Equal, index, On(IrCollectionOp.ListCount, IrType.I32, R(list))), Block(new IrExprStmt(On(IrCollectionOp.ListAdd, IrType.Void, R(list), I(9)))),
    Block(new IrExprStmt(On(IrCollectionOp.ListSet, IrType.Void, R(list), index, I(9)))));

  private static IrFunction Private(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => Function(name, result, parameters, body) with { IsPublic = false };

  /// <summary>Whether a store below the first length of a list still asks behind some statements.</summary>
  private static bool Asks(IrStmt[] between, params IrFunction[] others)
    => Stores(new IrModule("M", [Function("f", IrType.Void, [_n, _a], [new IrDeclare(_l, Three()), .. between, Store(_l, I(2))]), .. others], [])).StartsWith('?');

  [Test]
  public void AListWithASecondName_MayBeAnyOther() => Assert.Multiple(() => {
    IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, _ints, arguments);
    var gives = Private("gives", _ints, [], new IrReturn(Three()));
    var same = Private("same", _ints, [_m], new IrReturn(R(_m)));
    Assert.That(Asks([new IrDeclare(_m, Three()), Clear(_m)]), Is.False, "two lists");
    Assert.That(Asks([new IrDeclare(_m, Call("gives")), Clear(_m)], gives), Is.False, "one a function makes");
    Assert.That(Asks([new IrDeclare(_m, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(1)), Three(), Call("gives"))), Clear(_m)], gives), Is.False, "one of two new ones");
    Assert.That(Asks([new IrDeclare(_m, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(1)), Three(), R(_l))), Clear(_m)]), Is.True, "a new one or this");
    Assert.That(Asks([new IrDeclare(_m, R(_l)), Clear(_m)]), Is.True, "another name");
    Assert.That(Asks([new IrDeclare(_m, Call("same", R(_l))), Clear(_m)], same), Is.True, "given back");
    Assert.That(Asks([new IrStore(R(_a), I(0), R(_l)), new IrDeclare(_m, new IrArrayLoad(R(_a), I(0))), Clear(_m)]), Is.True, "kept in an array");
    Assert.That(Asks([Clear(_l)]), Is.True, "changed itself");
    var value = Private("value", _ints, [_n], new IrExprStmt(new IrBlockValue(Block(new IrExprStmt(R(_n))), I(1))), new IrReturn(Three()));
    Assert.That(Asks([new IrDeclare(_m, new IrCall("value", _ints, [R(_n)])), new IrDeclare(L("k", _ints), R(_m)), Clear(_m)], value), Is.False, "beside one a function with a block value gives");
  });

  /// <summary>A list handed to a function is followed as what the function does with it says.</summary>
  [Test]
  public void AListHandedOn_ChangesWhereItIsChanged() => Assert.Multiple(() => {
    IrStmt Call(string name, params IrExpr[] arguments) => new IrExprStmt(new IrCall(name, IrType.Void, arguments));
    var reads = Private("reads", IrType.Void, [_m], new IrExprStmt(On(IrCollectionOp.ListGet, IrType.I32, R(_m), I(0))));
    var clears = Private("clears", IrType.Void, [_m], Clear(_m));
    var again = Private("again", IrType.Void, [_m], Call("again", R(_m)));
    Assert.That(Asks([Call("reads", R(_l))], reads), Is.False, "read");
    Assert.That(Asks([Call("clears", R(_l))], clears), Is.True, "changed");
    Assert.That(Asks([Call("clears", Three())], clears), Is.False, "another one changed");
    Assert.That(Asks([Call("again", R(_l)), Call("clears", Three())], again, clears), Is.True, "a function that calls itself may keep it");
  });

  /// <summary>Methods that make a list and look at one are followed as functions are.</summary>
  [TestCase("m.Clear();", false)]
  [TestCase("this.Look(l); m.Clear();", false)]
  [TestCase("this.Keep(l); m.Clear();", false)]
  [TestCase("this.Keep(l); this._kept.Clear();", true)]
  [TestCase("this.Cut(l);", true)]
  [TestCase("l.Clear();", true)]
  public void AListOfAMethod_IsItsOwn(string between, bool stays) {
    var module = PrototypeFixture.Import("S.cs", "using System.Collections.Generic; public class C { private List<int> _kept = new List<int>(); private List<int> Made() { return new List<int> { 1, 2, 3 }; } private int Look(List<int> l) { return l[0]; } "
      + "private void Keep(List<int> l) { this._kept = l; } private void Cut(List<int> l) { l.Clear(); } public int F() { var l = this.Made(); var m = this.Made(); " + between + " return l.Count > 2 ? 1 : 0; } }");
    Assert.That(string.Join("\n", GoFixtures.Translate(module).Files!.Select(file => file.Content)).Contains("> 2", StringComparison.Ordinal), Is.EqualTo(stays));
  }

  /// <summary>The length of a list a function gives is that of each of its returns.</summary>
  [TestCase(3, 3, false)]
  [TestCase(3, 2, true)]
  [TestCase(2, 2, null)]
  public void AListAFunctionGives_HasTheLengthOfEachReturn(int first, int second, bool? asks) {
    IrExpr Of(int count) => On(IrCollectionOp.ListOf, _ints, [.. Enumerable.Range(0, count).Select(value => I(value))]);
    var gives = Private("gives", _ints, [_n], new IrIf(Bin(IrBinaryOp.Less, R(_n), I(1)), Block(new IrReturn(Of(first))), null), new IrReturn(Of(second)));
    Assert.That(Stores(new IrModule("M", [Function("f", IrType.Void, [_n], new IrDeclare(_l, new IrCall("gives", _ints, [R(_n)])), Store(_l, I(2))), gives], [])), Is.EqualTo(asks switch { true => "?", false => "=", _ => "+" }));
  }

  /// <summary>Each store asks for the length of the list in front of it, so that one more is given up in each round.</summary>
  [TestCase(4)]
  [TestCase(11)]
  [TestCase(12)]
  [TestCase(20)]
  public void AChainOfStores_IsGivenUpOneByOne(int count) {
    var lists = Enumerable.Range(0, count).Select(index => L("l" + index, _ints)).ToList();
    IrExpr Last(IrLocal list) => Bin(IrBinaryOp.Subtract, On(IrCollectionOp.ListCount, IrType.I32, R(list)), I(1));
    var body = lists.Select(list => (IrStmt)new IrDeclare(list, Three())).Concat(lists.Select((list, index) => Store(list, index == 0 ? R(_n) : Last(lists[index - 1]))));
    Assert.That(Stores(new IrModule("M", [Function("f", IrType.Void, [_n], [.. body])], [])), Is.EqualTo(new string('?', count)));
  }

  /// <summary>A store of which a part stands in two places is asked for in neither.</summary>
  [Test]
  public void AStoreThatStandsTwice_StaysAsItIs() {
    var store = Store(_l, I(2));
    var module = new IrModule("M", [Function("f", IrType.Void, [], new IrDeclare(_l, Three()), store), Function("g", IrType.Void, [], new IrDeclare(_l, Three()), store)], []);
    Assert.That(Stores(module), Is.EqualTo("=="), "nothing is taken for granted, and both are shown alone");
  }

  // ---- The package ----------------------------------------------------------------------------------

  [Test]
  public void ThePackage_StoresAndReserves() => Assert.Multiple(() => {
    Assert.That(Text("export function f(n) { const w = new Array(4); for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; w[n & 3] = 7; return w[0] + w[3]; }"), Does.Not.Contain("append(").And.Not.Contain("len("));
    Assert.That(Text("export function f(n) { const w = []; for (let i = 0; i < 4; i++) w[i] = (n * i) >>> 0; return w[0] + w[3]; }"), Does.Contain("make([]uint32, 0, 4)").And.Contain("append(").And.Not.Contain("len("));
  });

}
