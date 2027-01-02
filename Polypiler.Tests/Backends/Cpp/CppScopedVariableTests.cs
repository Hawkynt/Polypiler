using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Variables of numbers that share a name in scopes beside each other are looked at one by one (#4846). Every module is run by
/// the interpreter before and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppScopedVariableTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _own = L("i'2", IrType.F64);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrAssign Step(IrLocal local, double by = 1) => new(local, Add(R(local), F64(by)));

  /// <summary><c>s = s * 3 + trunc(value)</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), new IrConvert(IrType.I32, value, IrConversion.Trap)));

  /// <summary><c>{ let i = first; for (; i &lt; x; i += 1) body }</c></summary>
  private static IrBlock Loop(IrLocal counter, IrExpr first, params IrStmt[] body)
    => Block(new IrDeclare(counter, first), new IrFor(Less(R(counter), R(_x)), Block(body.Length == 0 ? [Sum(R(counter))] : body), Block(Step(counter))));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  private static IrModule WithLocals(IrModule module, params IrLocal[] locals) => module with { Functions = [module.Functions[0] with { Locals = locals }] };

  private static string Ran(IrModule module, double x) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, 3), IrValue.Of(x)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static IrModule Checked(IrModule module, IrModule changed) {
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(changed)), Is.Empty);
    foreach (var x in new[] { -1, 0, 0.5, 3, 6.25 })
      Assert.That(Ran(changed, x), Is.EqualTo(Ran(module, x)), $"f({x})");
    return changed;
  }

  private static string Names(IrModule module) => string.Join(", ", module.Functions[0].Locals.Distinct().Select(local => $"{local.Name}:{local.Type}"));

  private static IEnumerable<string> Declared(IrModule module) => IrBodies.Statements(module.Functions[0].Body).OfType<IrDeclare>().Select(declaration => declaration.Local.Name);

  // ---- Apart ----------------------------------------------------------------------------------

  [Test]
  public void TwoLoopsBesideEachOther_HaveAVariableEach() {
    var module = Module(Loop(_i, F64(0.5)), Loop(_i, F64(0)), Loop(_i, F64(1)));
    var split = Checked(module, CppScopedVariables.Split(module));
    Assert.Multiple(() => {
      Assert.That(Names(split), Is.EqualTo("s:i32, i:f64, i'2:f64, i'3:f64"));
      Assert.That(Declared(split), Is.EqualTo(new[] { "s", "i", "i'2", "i'3" }));
      Assert.That(CppScopedVariables.Split(split), Is.SameAs(split), "a second run finds nothing");
      Assert.That(Names(Checked(module, CppScopedVariables.Join(split))), Is.EqualTo("s:i32, i:f64"));
      Assert.That(CppScopedVariables.Join(module), Is.SameAs(module), "nothing to join");
    });
  }

  [Test]
  public void ALoopInsideOfAnother_IsInItsScope() {
    var j = L("j", IrType.F64);
    var module = Module(Loop(_i, F64(0), Loop(j, R(_i)), Loop(j, F64(0), Sum(Add(R(_i), R(j))))), Loop(_i, F64(2), Loop(j, R(_i))));
    Assert.That(Declared(Checked(module, CppScopedVariables.Split(module))), Is.EqualTo(new[] { "s", "i", "j", "j'2", "i'2", "j'3" }));
  }

  [Test]
  public void TheVariablesOfAPass_AreItsOwn() {
    static IrBlock Passes(double first) => Block(new IrDeclare(_i, F64(first)), new IrFor(Less(R(_i), R(_x)), Block(Sum(R(_i))), Block(Step(_i))) { PerIteration = [_i] });
    var module = Module(Passes(0.5), Passes(0));
    var split = Checked(module, CppScopedVariables.Split(module));
    Assert.Multiple(() => {
      Assert.That(IrBodies.Statements(split.Functions[0].Body).OfType<IrFor>().Select(loop => loop.PerIteration.Single().Name), Is.EqualTo(new[] { "i", "i'2" }));
      Assert.That(IrBodies.Statements(CppScopedVariables.Join(split).Functions[0].Body).OfType<IrFor>().Select(loop => loop.PerIteration.Single().Name), Is.EqualTo(new[] { "i", "i" }));
    });
  }

  [Test]
  public void AValueWithStatements_HasItsOwnToo() {
    IrBlockValue Value(double first) => new(Block(new IrDeclare(_i, F64(first)), Step(_i)), R(_i));
    var module = WithLocals(Module(Sum(Value(0.5)), Sum(Value(2))), _s, _i);
    Assert.That(Names(Checked(module, CppScopedVariables.Split(module))), Is.EqualTo("s:i32, i:f64, i'2:f64"));
  }

  [Test]
  public void OnlyNumbers_AreKeptApart() {
    string Of(IrType type, IrExpr value) {
      var local = L("v", type);
      var module = Module(Block(new IrDeclare(local, value)), Block(new IrDeclare(local, value)));
      return string.Join(",", Declared(Checked(module, CppScopedVariables.Split(module))).Skip(1));
    }

    var list = IrType.List(IrType.F64);
    Assert.Multiple(() => {
      Assert.That(Of(IrType.F64, F64(1)), Is.EqualTo("v,v'2"));
      Assert.That(Of(IrType.BigInt, new IrBigConst(1)), Is.EqualTo("v,v'2"));
      Assert.That(Of(list, new IrCollection(IrCollectionOp.ListNew, list, [])), Is.EqualTo("v,v'2"));
      Assert.That(Of(IrType.Array(IrType.F64), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.F64), [F64(1)])), Is.EqualTo("v,v'2"));
      Assert.That(Of(IrType.I32, I(1)), Is.EqualTo("v,v"));
      Assert.That(Of(IrType.Array(IrType.I32), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I(1)])), Is.EqualTo("v,v"));
    });
  }

  [Test]
  public void WhatSomethingElseNames_StaysAsItIs() {
    var list = IrType.List(IrType.F64);
    var numbers = new IrCollection(IrCollectionOp.ListOf, list, [F64(1), F64(2)]);
    var called = Block(new IrDeclare(_i, F64(2)), Sum(new IrInvoke(IrType.F64, new IrLambda(IrType.Function(IrType.F64), [_i], [], [], Block(new IrReturn(R(_i)))), [])));
    var each = new IrForEachCollection(numbers, EnumerationMode.Live, _i, null, Block(Sum(R(_i))));
    var numbered = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.F64), [F64(1), F64(2)]);
    var inOrder = new IrForEachSequence(_i, new IrSequence(IrSequenceOp.FromArray, IrType.Sequence(IrType.F64, true), [numbered]), Block(Sum(R(_i))));
    var place = new IrLocal("p", IrType.F64) { Mode = IrLocalMode.Ref };
    var read = Block(new IrDeclare(place, new IrRef(R(_x))), Sum(new IrRefLoad(place)));
    Assert.Multiple(() => {
      foreach (var (module, name) in new[] {
        (Module(called, called), "a closure"),
        (WithLocals(Module(Loop(_i, F64(0)), Loop(_i, F64(1)), each), _s, _i), "a loop over a list"),
        (WithLocals(Module(Loop(_i, F64(0)), Loop(_i, F64(1)), inOrder), _s, _i), "a loop over a sequence"),
        (Module(read, read), "a reference")
      }) {
        Assert.That(IrVerifier.Verify(module), Is.Empty, name);
        Assert.That(CppScopedVariables.Split(module), Is.SameAs(module), name);
      }
    });
  }

  // ---- Together again -------------------------------------------------------------------------

  [Test]
  public void AnotherType_TakesTheNameToo() {
    var whole = L("i'2", IrType.I64);
    var module = WithLocals(Module(Loop(_i, F64(0)), Block(new IrDeclare(whole, I64(2)), Sum(R(whole)))), _s, _i, whole);
    Assert.That(Names(Checked(module, CppScopedVariables.Join(module))), Is.EqualTo("s:i32, i:f64, i:i64"));
  }

  [Test]
  public void TwoInScopeTogether_KeepTwoNames() {
    var inner = Loop(_own, R(_i), Sum(R(_own)));
    var around = WithLocals(Module(Loop(_i, F64(0), inner)), _s, _i, _own);
    var behind = WithLocals(Module(Block(new IrDeclare(_own, F64(1)), new IrDeclare(_i, F64(2)), Sum(Add(R(_own), R(_i))))), _s, _i, _own);
    var value = WithLocals(Module(Block(new IrDeclare(_i, F64(1)), Sum(new IrBlockValue(Block(new IrDeclare(_own, R(_i))), R(_own))), Sum(R(_i)))), _s, _i, _own);
    var parameter = L("x'2", IrType.F64);
    var given = WithLocals(Module(Block(new IrDeclare(parameter, R(_x)), Sum(R(parameter)))), _s, parameter);
    Assert.Multiple(() => {
      Assert.That(Names(Checked(around, CppScopedVariables.Join(around))), Is.EqualTo("s:i32, i:f64, i$2:f64"), "around it");
      Assert.That(Names(Checked(behind, CppScopedVariables.Join(behind))), Is.EqualTo("s:i32, i:f64, i$2:f64"), "behind it");
      Assert.That(Names(Checked(value, CppScopedVariables.Join(value))), Is.EqualTo("s:i32, i:f64, i$2:f64"), "in a value");
      Assert.That(Names(Checked(given, CppScopedVariables.Join(given))), Is.EqualTo("s:i32, x$2:f64"), "a parameter");
    });
  }

  // ---- What it is for -------------------------------------------------------------------------

  private static IrModule Legalized(IrModule module, TargetPassOptions? passes = null) => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  [Test]
  public void ACounter_IsAnIntegerBesideOneThatIsNone() {
    var module = Module(Loop(_i, Bin(IrBinaryOp.Divide, new IrConvert(IrType.F64, R(_n)), F64(2))), Loop(_i, F64(0)));
    var lowered = Checked(module, Legalized(module));
    Assert.Multiple(() => {
      Assert.That(Names(lowered), Is.EqualTo("s:i32, i:f64, i:i64"));
      Assert.That(Names(Legalized(module, new() { Disabled = new HashSet<string> { "O0030" } })), Does.Not.Contain("i64"), "switched off");
    });
  }

  [Test]
  public void Counters_ThatBothAreNone_ShareTheirName() {
    var module = Module(Loop(_i, F64(0.5)), Loop(_i, F64(1.5)));
    Assert.That(Names(Checked(module, Legalized(module))), Is.EqualTo("s:i32, i:f64"));
  }

}
