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

  // ---- Lists as long as something else -------------------------------------------------------------

  private const string Bytes = "/** @param {Uint8Array} a */ ";

  /// <summary>The length of a list follows from that of an array, which no loop up to it reaches.</summary>
  [TestCase("const w = new Array(a.length); for (let i = 0; i < a.length; i++) w[i] = a[i] ^ 1; return w;", "=", TestName = "AListAsLongAsAnArray(filled)")]
  [TestCase("const w = new Array(a.length); for (let i = 0; i <= a.length; i++) w[i] = 1; return w;", "?", TestName = "AListAsLongAsAnArray(one more)")]
  [TestCase("const w = new Array(a.length + 1); for (let i = 0; i < a.length; i++) w[i + 1] = 1; return w;", "?", TestName = "AListAsLongAsAnArray(a sum that may wrap)")]
  public void AListAsLongAsAnArray_IsNotLeft(string body, string expected) => Assert.That(Stores(Bytes + "export function f(a) { " + body + " }"), Is.EqualTo(expected));

  // ---- Lists that only get longer ------------------------------------------------------------------

  /// <summary>A store that may append makes a list longer, never shorter: what was inside stays inside.</summary>
  [TestCase("const w = new Array(8); for (let i = 0; i < 8; i++) w[n & 15] = i; for (let i = 0; i < 8; i++) w[i] = i;", "?=", TestName = "AListThatOnlyGrows(a loop behind it)")]
  [TestCase("const w = new Array(8); for (let i = 0; i < 8; i++) { w[i] = i; w[n & 15] = i; }", "=?", TestName = "AListThatOnlyGrows(in one loop)")]
  [TestCase("const w = new Array(8); w[n & 15] = 1; w[7] = 1;", "?=", TestName = "AListThatOnlyGrows(the last element)")]
  [TestCase("const w = new Array(8); w[n & 15] = 1; w[8] = 1;", "??", TestName = "AListThatOnlyGrows(one behind the last)")]
  [TestCase("const w = new Array(8); w[n & 15] = 1; w.push(1); w[7] = 1;", "?=", TestName = "AListThatOnlyGrows(an append)")]
  [TestCase("const w = new Array(8); w[n & 15] = 1; w.pop(); w[7] = 1;", "??", TestName = "AListThatOnlyGrows(a removal)")]
  [TestCase("let w = new Array(8); w[n & 15] = 1; w = new Array(4); w[n & 7] = 1; w[4] = 1;", "???", TestName = "AListThatOnlyGrows(another list)")]
  [TestCase("let w = new Array(4); w[n & 15] = 1; w = new Array(8); w[7] = 1;", "?=", TestName = "AListThatOnlyGrows(a longer list)")]
  [TestCase("let w = new Array(8); if (n > 1) { w = new Array(4); w[n & 15] = 1; } w[7] = 1;", "??", TestName = "AListThatOnlyGrows(another one in a branch)")]
  [TestCase("const w = []; w[n & 15] = 1; w[0] = 1;", "?=", TestName = "AListThatOnlyGrows(an empty one has an element behind the store)")]
  [TestCase("const w = []; w[n & 15] = 1; w[1] = 1;", "??", TestName = "AListThatOnlyGrows(an empty one)")]
  public void AListThatOnlyGrows_KeepsItsFirstLength(string body, string expected) => Assert.That(Stores("export function f(n) { " + body + " return w[0]; }"), Is.EqualTo(expected));

  /// <summary>What a function does with a list it is given decides whether the list keeps its first length.</summary>
  [Test]
  public void AListHandedOn_KeepsItsFirstLengthWhereItIsNotCut() => Assert.Multiple(() => {
    IrStmt Call(string name) => new IrExprStmt(new IrCall(name, IrType.Void, [R(_l)]));
    var adds = Private("adds", IrType.Void, [_m], new IrExprStmt(On(IrCollectionOp.ListAdd, IrType.Void, R(_m), I(0))));
    var inserts = Private("inserts", IrType.Void, [_m], new IrExprStmt(On(IrCollectionOp.ListInsert, IrType.Void, R(_m), I(0), I(0))));
    var cuts = Private("cuts", IrType.Void, [_m], new IrExprStmt(On(IrCollectionOp.ListRemoveAt, IrType.Void, R(_m), I(0))));
    Assert.That(Asks([Call("adds")], adds), Is.False, "appended to");
    Assert.That(Asks([Call("inserts")], inserts), Is.False, "inserted into");
    Assert.That(Asks([Call("cuts")], cuts), Is.True, "cut");
    Assert.That(Asks([Call("adds"), Call("cuts")], adds, cuts), Is.True, "both");
  });

  // ---- Lists a function makes as long as it is told ------------------------------------------------

  /// <summary>The empty places of <c>new Array(n)</c> of arrays are those of a list a loop fills.</summary>
  [TestCase("const w = new Array(8); for (let i = 0; i < 8; i++) w[i] = [i, n]; return w[1][0];", "=", TestName = "AListOfPlaces(a number)")]
  [TestCase("const m = n & 31, w = new Array(m); for (let i = 0; i < m; i++) w[i] = [i, n]; return w[1][0];", "=", TestName = "AListOfPlaces(a variable)")]
  [TestCase("const m = n & 31, w = new Array(m); for (let i = 0; i <= m; i++) w[i] = [i, n]; return w[1][0];", "?", TestName = "AListOfPlaces(one more)")]
  [TestCase("const m = n | 0, w = new Array(m); for (let i = 0; i < m; i++) w[i] = [i, n]; return w[1][0];", "=", TestName = "AListOfPlaces(a number that may be below 0)")]
  [TestCase("const m = n | 0, w = new Array(m); w[m] = [m, n]; return w[1][0];", "?", TestName = "AListOfPlaces(as many as such a number)")]
  public void AListOfPlaces_IsAsLongAsTold(string body, string expected) => Assert.That(Stores("export function f(n) { " + body + " }"), Is.EqualTo(expected));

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

  private static readonly IrLocal _k = L("k", IrType.I32);

  /// <summary>How the stores of <c>l = made(…)</c> and of what stands behind it end, <c>made</c> last.</summary>
  private static string Of(IrFunction made, IrExpr[] arguments, params IrStmt[] behind)
    => Stores(new IrModule("M", [Function("f", IrType.Void, [_n], [new IrDeclare(_l, new IrCall("made", _ints, arguments)), .. behind]), made], []));

  private static IrExpr New(IrExpr length) => On(IrCollectionOp.ListFromArray, _ints, new IrNewArray(IrType.Array(IrType.I32), length));

  /// <summary>A list a function makes is as long as each call tells it.</summary>
  [Test]
  public void AListMadeAsLongAsTold_IsFollowed() => Assert.Multiple(() => {
    var made = Private("made", _ints, [_k], new IrDeclare(_m, New(Bin(IrBinaryOp.Multiply, R(_k), I(2)))), new IrReturn(R(_m)));
    Assert.That(Of(made, [I(4)], Store(_l, I(7))), Is.EqualTo("="), "the last element");
    Assert.That(Of(made, [I(4)], Store(_l, I(8))), Is.EqualTo("+"), "one behind it");
    Assert.That(Of(made, [R(_n)], Store(_l, Bin(IrBinaryOp.Multiply, R(_n), I(2)))), Is.EqualTo("+"), "as many as a variable says");
    Assert.That(Of(made, [I(4)], new IrDeclare(_m, new IrCall("made", _ints, [I(3)])), Store(_l, I(7)), Store(_m, I(5)), Store(_m, I(6))), Is.EqualTo("==+"), "each call its own");
  });

  /// <summary>A function that may append returns a list of at least the length it is told.</summary>
  [Test]
  public void AListThatMayBeLonger_IsAtLeastThatLong() => Assert.Multiple(() => {
    var made = Private("made", _ints, [_k, _n], new IrDeclare(_m, New(R(_k))), Store(_m, R(_n)), new IrReturn(R(_m)));
    Assert.That(Of(made, [I(8), R(_n)], Store(_l, I(7))), Is.EqualTo("=?"), "the last element");
    Assert.That(Of(made, [I(8), R(_n)], Store(_l, I(8))), Is.EqualTo("??"), "one behind it");
    Assert.That(Of(made, [I(8), R(_n)], Store(_l, I(8)), Store(_l, I(7))), Is.EqualTo("?=?"), "the last element behind another store");
  });

  /// <summary>An array a function makes is as long as each call tells it, too.</summary>
  [TestCase("8", "a.length", "=")]
  [TestCase("9", "a.length", "?")]
  [TestCase("8", "a.length + 1", "?")]
  public void AnArrayMadeAsLongAsTold_IsFollowed(string count, string end, string expected)
    => Assert.That(Stores("function made(k) { const b = new Uint8Array(k | 0); b[0] = 1; return b; } export function f() { const a = made(" + count + "), w = new Array(8); for (let i = 0; i < " + end + "; i++) w[i] = a[i & 7]; return w[1]; }"), Is.EqualTo(expected));

  /// <summary>What a function returns has no length its call can say where the function does more than make it.</summary>
  [Test]
  public void AListOfNoToldLength_IsOpen() => Assert.Multiple(() => {
    IrLocal other = L("other", _ints), flags = L("flags", IrType.I32);
    void Open(string why, IrType result, IrLocal[] parameters, params IrStmt[] body)
      => Assert.That(Of(Private("made", result, parameters, body), [.. parameters.Select(IrExpr (parameter) => parameter.Type.IsList ? Three() : I(8))], Store(_l, I(7))), Does.StartWith("?"), why);
    Open("the parameter is written", _ints, [_k], new IrAssign(_k, Bin(IrBinaryOp.Multiply, R(_k), I(3))), new IrDeclare(_m, New(R(_k))), new IrReturn(R(_m)));
    Open("made of a variable", _ints, [_k], new IrDeclare(flags, R(_k)), new IrDeclare(_m, New(R(flags))), new IrReturn(R(_m)));
    Open("one of two", _ints, [_k], new IrDeclare(_m, New(R(_k))), new IrDeclare(other, New(I(2))), new IrIf(Bin(IrBinaryOp.Less, R(_k), I(3)), Block(new IrReturn(R(other))), null), new IrReturn(R(_m)));
    Open("given twice", _ints, [_k], new IrDeclare(_m, New(R(_k))), new IrAssign(_m, New(Bin(IrBinaryOp.Multiply, R(_k), I(3)))), new IrReturn(R(_m)));
    Open("made shorter", _ints, [_k], new IrDeclare(_m, New(R(_k))), Clear(_m), new IrReturn(R(_m)));
    Open("a parameter", _ints, [_m], new IrReturn(R(_m)));
    Open("filled otherwise", _ints, [_k], new IrDeclare(_m, On(IrCollectionOp.ListNew, _ints)), new IrIf(Bin(IrBinaryOp.Less, R(_k), I(3)), Block(new IrExprStmt(On(IrCollectionOp.ListAdd, IrType.Void, R(_m), I(1)))), null), new IrReturn(R(_m)));
    Open("made by another call", _ints, [_k], new IrDeclare(_m, new IrCall("made", _ints, [R(_k)])), new IrReturn(R(_m)));
    Open("as many as a count", _ints, [_k, other], new IrExprStmt(On(IrCollectionOp.ListAdd, IrType.Void, R(other), R(_k))), new IrDeclare(_m, New(On(IrCollectionOp.ListCount, IrType.I32, R(other)))), new IrReturn(R(_m)));
    Open("behind a block value", _ints, [_k], new IrExprStmt(new IrBlockValue(Block(new IrExprStmt(R(_k))), I(1))), new IrDeclare(_m, New(R(_k))), new IrReturn(R(_m)));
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
