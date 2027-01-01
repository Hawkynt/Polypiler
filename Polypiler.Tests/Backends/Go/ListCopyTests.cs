using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Copies of whole lists (#4308). <c>be-go-append-loops.feature</c> builds and runs them against the values of node.
/// </summary>
[TestFixture]
public sealed class ListCopyTests {

  private const string Made = "const a = []; for (let i = 0; i < n; i++) a.push(i * 3 + 1); ";

  private const int Last = int.MaxValue;

  private static readonly IrType _list = IrType.List(IrType.I32);

  private static readonly (IrLocal List, IrLocal Start, IrLocal End, IrLocal Count, IrLocal Copy, IrLocal At, IrLocal Behind) _part
    = (L("l", _list), L("s", IrType.I32), L("e", IrType.I32), L("n", IrType.I32), L("r", _list), L("i", IrType.I32), L("j", IrType.I32));

  private static IrModule Script(string body) {
    var imported = JavaScriptFrontend.Import("Copies.mjs", $"/** @param {{int32}} n */ export function f(n) {{ {Made}{body} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module!;
  }

  /// <summary>The module without its whole copies, with the results of before.</summary>
  private static IrModule Same(IrModule module) {
    var copies = GoListCopies.Of(module);
    var written = module with { Functions = [.. module.Functions.Select(function => function with { Body = Rewritten(function.Body, copies) })] };
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    foreach (var number in new[] { 0, 1, 2, 5 })
      Assert.That(IrInterpreter.Call(written, "f", [number]), Is.EqualTo(IrInterpreter.Call(module, "f", [number])), $"f({number})");
    return written;
  }

  private static IrBlock Rewritten(IrBlock block, GoListCopies copies) => new([.. block.Statements.Select(statement => statement is IrBlock inner
    ? Rewritten(inner, copies)
    : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Rewritten(expression, copies))], [.. IrTree.Blocks(statement).Select(body => Rewritten(body, copies))]))]);

  private static IrExpr Rewritten(IrExpr expression, GoListCopies copies) {
    var operands = IrTree.Operands(expression);
    var written = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => Rewritten(operand, copies))]);
    if (written is IrBlockValue value)
      written = value with { Body = Rewritten(value.Body, copies) };
    return copies.Rewrite(written) ?? written;
  }

  private static int Copies(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Count(node => node is IrCollection { Op: IrCollectionOp.ListCopyToArray });

  [TestCase("a.slice()", true)]
  [TestCase("a.slice(0)", true)]
  [TestCase("a.slice(0, 2147483647)", true)]
  [TestCase("a.slice(0, 2147483646)", false)]
  [TestCase("a.slice(1)", false)]
  [TestCase("a.slice(-1)", false)]
  [TestCase("a.slice(0, n)", false)]
  [TestCase("a.slice(n)", false)]
  [TestCase("a.slice(0, -1)", false)]
  public void ACopyOfTheWholeList_IsOne(string copy, bool isWhole)
    => Assert.That(Copies(Same(Script($"const b = {copy}; b.push(9); let s = a.length; for (let i = 0; i < b.length; i++) s = (s * 7 + b[i]) | 0; return s;"))), Is.EqualTo(isWhole ? 1 : 0));

  [Test]
  public void TheElementsOfACopy_AreTheSameObjects()
    => Assert.That(Copies(Same(Script("const rows = [a]; rows.push(a); const c = rows.slice(); c[1].push(4); return a.length * 10 + c.length;"))), Is.EqualTo(1));

  [Test]
  public void TheText_IsGosOwnCopy() {
    var module = Script("const b = a.slice(); b[0] = 9; b.push(n); return a.length + b[0] + b.length;");
    string Text(string profile) => GoEmitter.Emit(GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Parse(profile), FloatMode.Accurate), GoProfile.Parse(profile)).Single(file => file.Path == "copies.go").Content;
    Assert.That(Text("go1.27"), Does.Contain("b := slices.Clone(a)").And.Not.Contain("2147483647"));
    Assert.That(Text("go1.18"), Does.Contain("b := append([]").And.Not.Contain("2147483647"));
  }

  // ---- What the function does is read off its body --------------------------------------------------

  private static IrExpr Clamped(IrLocal position) => new IrConditional(Bin(IrBinaryOp.Less, R(position), I(0)),
    new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [Bin(IrBinaryOp.Add, new IrConvert(IrType.I64, R(_part.Count)), new IrConvert(IrType.I64, R(position))), C(IrType.I64, 0)])),
    new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [R(position), R(_part.Count)]));

  private static IrStmt Counted() => new IrDeclare(_part.Count, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(_part.List)]));

  private static IrStmt New() => new IrDeclare(_part.Copy, new IrCollection(IrCollectionOp.ListNew, _list, []));

  private static IrStmt Added(IrExpr? index = null, IrExpr? value = null, IrLocal? to = null)
    => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(to ?? _part.Copy), value ?? new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(_part.List), index ?? R(_part.At)])]));

  private static IrStmt Next(int step = 1) => new IrAssign(_part.At, Bin(IrBinaryOp.Add, R(_part.At), I(step)));

  private static IrStmt Walk(params IrStmt[] body) => new IrWhile(Bin(IrBinaryOp.Less, R(_part.At), R(_part.Behind)), Block(body));

  private static IrStmt[] Body(IrStmt loop, IrExpr? first = null, IrExpr? last = null, IrLocal? given = null)
    => [Counted(), New(), new IrDeclare(_part.At, first ?? Clamped(_part.Start)), new IrDeclare(_part.Behind, last ?? Clamped(_part.End)), loop, new IrReturn(R(given ?? _part.Copy))];

  private static bool IsCopy(IrStmt[] body, IrExpr? start = null, IrExpr? end = null, IrLocal[]? parameters = null, IrType? result = null) {
    parameters ??= [_part.List, _part.Start, _part.End];
    var function = Function("part", result ?? _list, parameters, body) with { IsPublic = false };
    var call = new IrCall("part", result ?? _list, [R(L("a", _list)), .. new[] { start ?? I(0), end ?? I(Last) }.Take(parameters.Length - 1)]);
    return GoListCopies.Of(new IrModule("M", [function])).Rewrite(call) is not null;
  }

  [Test]
  public void AFunctionThatAddsEachElement_IsTheCopy() {
    Assert.That(IsCopy(Body(Walk(Added(), Next()))), Is.True);
    Assert.That(IsCopy(Body(Walk(Added(), Next()), I(0), R(_part.Count))), Is.True, "without the clamps");
    Assert.That(IsCopy(Body(Walk(Added(), Next()), I(0), new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [R(_part.Count), R(_part.End)]))), Is.True, "the length first");
  }

  [Test]
  public void AFunctionThatDoesAnythingElse_IsNone() {
    var other = L("o", _list);
    var cases = new Dictionary<string, IrStmt[]> {
      ["a step of 2"] = Body(Walk(Added(), Next(2))),
      ["from the second element on"] = Body(Walk(Added(), Next()), I(1)),
      ["one less than all"] = Body(Walk(Added(), Next()), null, Bin(IrBinaryOp.Subtract, R(_part.Count), I(1))),
      ["another element"] = Body(Walk(Added(I(0)), Next())),
      ["another value"] = Body(Walk(Added(value: R(_part.At)), Next())),
      ["to the list itself"] = Body(Walk(Added(to: _part.List), Next())),
      ["twice"] = Body(Walk(Added(), Added(), Next())),
      ["nothing"] = Body(Walk(Next())),
      ["the list itself is given"] = Body(Walk(Added(), Next()), given: _part.List),
      ["the counter goes first"] = Body(Walk(Next(), Added())),
      ["another loop condition"] = Body(new IrWhile(Bin(IrBinaryOp.LessOrEqual, R(_part.At), R(_part.Behind)), Block(Added(), Next()))),
      ["no loop"] = [Counted(), New(), new IrReturn(R(_part.Copy))],
      ["one more element"] = [.. Body(Walk(Added(), Next())).SkipLast(1), Added(I(0)), new IrReturn(R(_part.Copy))],
      ["no result"] = [.. Body(Walk(Added(), Next())).SkipLast(1), new IrReturn(null)],
      ["a variable without a value"] = [new IrDeclare(other, null), .. Body(Walk(Added(), Next()))]
    };
    foreach (var (name, body) in cases)
      Assert.That(IsCopy(body), Is.False, name);
  }

  [Test]
  public void OnlyWholeCallsOfSuchAFunction_AreTheCopy() {
    var body = Body(Walk(Added(), Next()));
    Assert.That(IsCopy(body, I(1)), Is.False);
    Assert.That(IsCopy(body, I(-1)), Is.False);
    Assert.That(IsCopy(body, end: I(Last - 1)), Is.False);
    Assert.That(IsCopy(body, R(L("k", IrType.I32))), Is.False);
    Assert.That(IsCopy(body, end: R(L("k", IrType.I32))), Is.False);
    Assert.That(IsCopy([Counted(), New(), new IrDeclare(_part.At, I(0)), new IrDeclare(_part.Behind, R(_part.Count)), Walk(Added(), Next()), new IrReturn(R(_part.Copy))], parameters: [_part.List, _part.Start]), Is.False, "other parameters");
    Assert.That(GoListCopies.Of(new IrModule("M", [])).Rewrite(new IrCall("part", _list, [R(L("a", _list)), I(0), I(Last)])), Is.Null, "a function nobody knows");
    Assert.That(GoListCopies.Of(new IrModule("M", [])).Rewrite(I(1)), Is.Null);
  }

}
