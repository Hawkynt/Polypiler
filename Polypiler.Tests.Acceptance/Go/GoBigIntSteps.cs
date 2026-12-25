using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.BigInt;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-bigint.feature</c> (#3010): every operation on integers of
/// any size, the places nothing was stored into and <c>BigInt</c> of JavaScript, vetted, built and run by
/// the pinned go and compared with the interpreter, with zero and with what node gives.
/// </summary>
[Binding, Scope(Feature = "Go backend: integers of any size")]
public sealed class GoBigIntSteps {

  private IrModule? _module;
  private IReadOnlyList<PrototypeCall> _calls = [];
  private GoTranslation? _translation;

  [Given("^the module of every operation on integers of any size$")]
  public void TheOperations() {
    this._module = BigIntCases.Module();
    this._calls = [.. BigIntCases.Calls().Select(call => new PrototypeCall(call.Function, call.Arguments))];
  }

  [Given("^the module of the places of integers of any size$")]
  public void ThePlaces() {
    var big = IrType.BigInt;
    var (a, n, local, items) = (new IrLocal("a", big), new IrLocal("n", IrType.I32), new IrLocal("v", big), new IrLocal("items", IrType.Array(big)));
    var global = new IrGlobal("total", big, null);
    static IrLocalRef R(IrLocal local) => new(local);
    static IrBlock Block(params IrStmt[] statements) => new(statements);
    static IrBinary Sum(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
    this._module = new("Places", [
      new("Local", true, big, [a], [local], Block(new IrDeclare(local, null), new IrReturn(Sum(R(a), R(local))))),
      new("Global", true, big, [a], [], Block(new IrReturn(Sum(R(a), new IrGlobalRef(global))))),
      new("Elements", true, IrType.Array(big), [n], [items], Block(
        new IrDeclare(items, new IrNewArray(IrType.Array(big), R(n))),
        new IrStore(R(items), new IrConst(IrType.I32, 1), new IrBigConst(BigInteger.One << 70)),
        new IrReturn(R(items))))
    ]) { Globals = [global] };
  }

  [Given("^the JavaScript functions that compute with BigInt$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("bigints.js", GoBigIntCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what the interpreter gives$")]
  public void GivesTheInterpreters() {
    var expected = this._calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}").ToList();
    var mismatches = this.Outcomes(this._calls).Zip(this._calls, (outcome, call) => $"{call}: {outcome}").Zip(expected).Where(row => row.First != row.Second)
      .Select(row => $"{row.First}, the interpreter {row.Second}").ToList();
    TestContext.Out.WriteLine($"{expected.Count} calls, {mismatches.Count} mismatches");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {expected.Count} calls differ");
  }

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    string[] values = [.. GoBigIntCases.Calls.Select(entry => $"{entry.Call}: {entry.Value}")];
    var calls = GoBigIntCases.Calls.Select(entry => entry.Call).ToList();
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    Assert.That(this.Outcomes(calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values));
  }

  [Then("^each place holds zero until something is stored into it$")]
  public void HoldsZero() {
    var large = BigInteger.One << 70;
    (PrototypeCall Call, string Value)[] rows = [
      (new("Local", [large]), $"{large}"), (new("Global", [large]), $"{large}"), (new("Elements", [2]), $"[0,{large}]"), (new("Elements", [3]), $"[0,{large},0]"),
      (new("Elements", [1]), "trap: index out of range"), (new("Elements", [-1]), "trap: integer overflow")
    ];
    Assert.That(this.Outcomes([.. rows.Select(row => row.Call)]), Is.EqualTo(rows.Select(row => row.Value)));
  }

  [Then("^\"(.*)\" of (\\d+) and (\\d+) gives \"(.*)\"$")]
  public void Gives(string function, int left, int right, string outcome)
    => Assert.That(this.Outcomes([new(function, [(BigInteger)left, (BigInteger)right])]), Is.EqualTo(new[] { outcome }));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls);
  }

}
