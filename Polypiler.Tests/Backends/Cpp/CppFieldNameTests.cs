using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A field that a frontend reads once into a variable of its own is read where the variable was (#4907), so that no text and
/// no shared pointer is copied for a test. The programs are built and run in <c>tests/features/lang/cpp/be-cpp-element-copies.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppFieldNameTests {

  private static readonly IrClassType _cell = Cell();
  private static readonly IrType _type = IrType.Object(_cell);
  private static readonly IrField _next = new("next", _type, false);
  private static readonly IrField _size = new("size", IrType.I32, false);
  private static readonly IrField _seen = new("seen", _type, false) { IsVolatile = true };
  private static readonly IrLocal _a = L("a", _type);
  private static readonly IrLocal _b = L("b", _type);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _t = L("$t0", _type);
  private static readonly IrLocal _u = L("$t1", _type);

  private static IrClassType Cell() {
    var type = new IrClassType("Cell");
    type.Define([new("next", IrType.Object(type), false), new("size", IrType.I32, false), new("seen", IrType.Object(type), false) { IsVolatile = true }]);
    type.Inherit(null, []);
    type.DefineMembers([], [], [], []);
    return type;
  }

  private static IrField Of(IrField field) => _cell.Fields.Single(own => own.Name == field.Name);

  private static IrFieldLoad Next(IrExpr target) => new(target, Of(_next));

  private static IrFieldLoad Size(IrExpr target) => new(target, Of(_size));

  private static IrExpr IsThere(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(value));

  private static IrExpr Bound(IrLocal? local = null, IrExpr? value = null) => new IrBind(local ?? _t, value ?? Next(R(_a)));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_a, _b, _n], body), Function("g", IrType.I32, [_a], new IrFieldStore(R(_a), Of(_next), new IrNull(_type)), new IrReturn(I(1)))]) { Types = [_cell] };

  private static IrStmt Declared(IrLocal local) => new IrDeclare(local, new IrNull(_type));

  private static IrFunction Named(params IrStmt[] body) {
    var module = Module(body);
    Assert.That(IrVerifier.Verify(module), Is.Empty, "before");
    var named = CppFieldNames.Run(module);
    Assert.That(IrVerifier.Verify(named), Is.Empty, "after");
    if (ReferenceEquals(named, module))
      Assert.That(named.Functions[0], Is.SameAs(module.Functions[0]));
    return named.Functions[0];
  }

  private static IrExpr Returned(IrExpr value) => ((IrReturn)Named(Declared(_t), new IrReturn(value)).Body.Statements[^1]).Value!;

  private static void Stays(string reason, params IrStmt[] body) {
    var module = Module(body);
    Assert.That(IrVerifier.Verify(module), Is.Empty, reason);
    Assert.That(CppFieldNames.Run(module), Is.SameAs(module), reason);
  }

  private static void Stays(string reason, IrExpr value) => Stays(reason, Declared(_t), new IrReturn(value));

  // Test design 1: the field in the place of the variable, which goes.
  [Test]
  public void AFieldNamedForOneExpression_IsReadWhereItIs() {
    var function = Named(Declared(_t), new IrReturn(new IrConditional(IsThere(Bound()), Size(R(_t)), I(7))));
    Assert.That(function.Body.Statements, Has.Count.EqualTo(1));
    Assert.That(((IrReturn)function.Body.Statements[0]).Value, Is.EqualTo(new IrConditional(IsThere(Next(R(_a))), Size(Next(R(_a))), I(7))));
    Assert.That(function.Locals, Does.Not.Contain(_t));
  }

  [Test]
  public void AVariableNothingReads_Goes() => Assert.That(Returned(new IrConditional(IsThere(Bound()), I(1), I(2))), Is.EqualTo(new IrConditional(IsThere(Next(R(_a))), I(1), I(2))));

  [Test]
  public void EachFieldOfAChain_IsReadWhereItIs_UpToTheSecond() {
    // (t = a.next) != null && (u = t.next) != null ? u.size : 0
    var both = Bin(IrBinaryOp.LogicalAnd, IsThere(Bound()), IsThere(Bound(_u, Next(R(_t)))));
    var function = Named(Declared(_t), Declared(_u), new IrReturn(new IrConditional(both, Size(R(_u)), I(0))));
    Assert.That(function.Locals, Does.Not.Contain(_t).And.Contain(_u), "a field of a field keeps its name");
    // (t = a.next) != null ? ((u = t.next) != null ? u.size : 1) : 0: the inner one first, then t is read twice
    var inner = new IrConditional(IsThere(Bound(_u, Next(R(_t)))), Size(R(_u)), I(1));
    function = Named(Declared(_t), Declared(_u), new IrReturn(new IrConditional(IsThere(Bound()), inner, I(0))));
    Assert.That(function.Locals, Does.Not.Contain(_t).And.Not.Contain(_u));
    Assert.That(IrTree.Nodes(function.Body).OfType<IrBind>(), Is.Empty);
  }

  // Test design 2: the assignment does not run ahead of every read.
  [Test]
  public void AReadTheAssignmentDoesNotReach_KeepsTheVariable() => Assert.Multiple(() => {
    Stays("a read in front of it", Bin(IrBinaryOp.Add, new IrConditional(IsThere(R(_t)), I(1), I(2)), new IrConditional(IsThere(Bound()), I(1), I(2))));
    Stays("on one branch", new IrConditional(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(_n), I(0)), IsThere(Bound())), I(1), new IrConditional(IsThere(R(_t)), I(2), I(3))));
    Stays("in a choice", new IrConditional(new IrConditional(Bin(IrBinaryOp.Greater, R(_n), I(0)), IsThere(Bound()), B(false)), I(1), new IrConditional(IsThere(R(_t)), I(2), I(3))));
    Stays("in the next statement", Declared(_t), new IrExprStmt(Bound()), new IrReturn(Size(R(_t))));
  });

  // Test design 3: something between may write the field or the variable with the object.
  [Test]
  public void AWriteBetween_KeepsTheVariable() => Assert.Multiple(() => {
    var call = new IrCall("g", IrType.I32, [R(_a)]);
    Stays("a call", new IrConditional(IsThere(Bound()), Bin(IrBinaryOp.Add, call, Size(R(_t))), I(0)));
    Stays("the object", new IrConditional(Bin(IrBinaryOp.LogicalAnd, IsThere(Bound()), IsThere(new IrBind(_a, R(_b)))), Size(R(_t)), I(0)));
    Assert.That(IrTree.Nodes(Named(Declared(_t), new IrReturn(Bin(IrBinaryOp.Add, call, new IrConditional(IsThere(Bound()), Size(R(_t)), I(0))))).Body).OfType<IrBind>(), Is.Empty, "a call ahead of both");
  });

  // Test design 4: variables and values that are left alone.
  [Test]
  public void AnyOtherVariableOrValue_StaysAsItIs() => Assert.Multiple(() => {
    IrExpr Tested(IrLocal local, IrExpr value) => new IrConditional(IsThere(new IrBind(local, value)), Size(R(local)), I(0));
    var own = L("t", _type);
    Stays("a name of the source", Declared(own), new IrReturn(Tested(own, Next(R(_a)))));
    var mixed = Named(Declared(own), Declared(_t), new IrReturn(Bin(IrBinaryOp.Add, Tested(own, Next(R(_a))), Tested(_t, Next(R(_a))))));
    Assert.That(IrTree.Nodes(mixed.Body).OfType<IrBind>().Select(bind => bind.Local), Is.EqualTo(new[] { own }), "beside one of the source");
    Stays("a volatile field", Tested(_t, new IrFieldLoad(R(_a), Of(_seen))));
    Stays("a field of a field", Tested(_t, Next(Next(R(_a)))));
    Stays("no field", Tested(_t, R(_a)));
    Stays("itself", new IrConditional(IsThere(new IrBind(_t, Next(R(_t)))), Size(R(_t)), I(0)));
    Stays("assigned again", Declared(_t), new IrAssign(_t, R(_b)), new IrReturn(Tested(_t, Next(R(_a)))));
    Stays("declared with a call", new IrDeclare(_t, Next(R(_b))), new IrReturn(Tested(_t, Next(R(_a)))));
    Stays("read by a closure", Declared(_t), new IrExprStmt(IrLambda.Of([], IrType.Bool, [], Block(new IrReturn(new IrIsNull(R(_t)))))), new IrReturn(Tested(_t, Next(R(_a)))));
  });

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  // Test design 5: from a source to C++.
  [Test]
  public void ATestOfAText_CopiesNone() {
    var module = JavaScriptFrontend.Import("m.js", "class A { constructor(name) { /** @type {string|null} */ this.name = name; } } /** @param {A} a */ function bad(a) { return !a.name; } export function f(n) { return bad(new A(n > 2 ? 'abc' : null)); }").Module!;
    Assert.That(Text(module), Does.Contain("->name.has_value() && !").And.Not.Match(@"\bt\d+ = "));
    Assert.That(Text(module, TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0010" } }), Does.Match(@"\bt\d+ = "));
    Assert.That(Text(module, TargetPassOptions.Default with { Level = OptimizationLevel.None }), Does.Match(@"\bt\d+ = "));
  }

  [Test]
  public void AMemberOfAnObjectThatMayBeMissing_CopiesNoPointer()
    => Assert.That(Text(ImportCSharp("public class Cell { public Cell Next; public int V; } public static class C { public static int F(Cell c) => c.Next?.V ?? 5; }")), Does.Contain("(ply_nonnull(c)->next == nullptr) ? std::optional<std::int32_t>{} : std::optional<std::int32_t>(c->next->v)"), "c and its field are tested once");

}
