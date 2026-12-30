using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize.Capabilities;
using Polypiler.Core.Recognize;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/leg-capability-query.feature</c> (#2200): the capability query
/// <c>translate</c> builds for a backend and a profile, and its agreement with the probe of
/// <see cref="RuleTarget.Legalized"/>.
/// </summary>
[Binding, Scope(Feature = "The capability query of a target profile")]
public sealed class CapabilityQuerySteps {

  private static readonly IrType[] _types = [IrType.U8, IrType.U16, IrType.U32, IrType.U64, IrType.I32, IrType.I64];

  private Dictionary<string, string> _options = [];
  private BackendCapabilityQuery? _query;
  private IrExpr? _operation;
  private List<IrExpr> _operations = [];
  private List<string> _differences = [];

  private static IrType TypeNamed(string name) => _types.Single(type => type.ToString() == name);

  [Given("^the backend (\\S+) with profile (\\S+)$")]
  [Given("^the (\\S+) backend with profile (\\S+)$")]
  public void Backend(string target, string profile) {
    this._options = new() { ["--to"] = target, ["--profile"] = profile };
    this._query = TranslateCommand.CapabilityQuery(this._options);
  }

  [When("^the capability query is asked for RotateLeft of (\\S+)$")]
  public void Rotate(string type) {
    var parsed = TypeNamed(type);
    this._operation = new IrIntrinsic(IrIntrinsicOp.RotateLeft, parsed, [new IrLocalRef(new("x", parsed)), new IrConst(IrType.I32, 8)]);
  }

  [When("^the capability query is asked for a volatile store of (\\S+)$")]
  public void VolatileStore(string type) {
    var parsed = TypeNamed(type);
    var pointer = new IrLocal("p", IrType.Pointer(parsed).Volatile());
    this._operation = new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [new IrLocalRef(pointer), new IrLocalRef(new("v", parsed))]);
  }

  [Then("^Native is (true|false)$")]
  public void Native(bool native) => Assert.That(this._query!.Native(this._operation!), Is.EqualTo(native));

  [Then("^Legalizable names (\\S+)$")]
  public void Legalizable(string helper) => Assert.That(this._query!.Legalizable(this._operation!), Is.EqualTo(helper == "none" ? null : helper));

  [Then("^Representable is (true|false)$")]
  public void Representable(bool representable) => Assert.That(this._query!.Representable(this._operation!), Is.EqualTo(representable));

  [Given("^every intrinsic and binary operator over u8, u16, u32, u64, i32 and i64$")]
  public void EveryOperator() {
    foreach (var type in _types) {
      IrExpr Operand(int index) => new IrLocalRef(new($"a{index}", type));
      foreach (var op in Enum.GetValues<IrBinaryOp>())
        this._operations.Add(new IrBinary(op, Operand(0), Operand(1)));

      foreach (var op in Enum.GetValues<IrIntrinsicOp>())
        this._operations.AddRange([
          new IrIntrinsic(op, type, [Operand(0)]),
          new IrIntrinsic(op, type, [Operand(0), Operand(1)]),
          new IrIntrinsic(op, type, [Operand(0), new IrConst(IrType.I32, 3)]),
          new IrIntrinsic(op, type, [Operand(0), Operand(1), Operand(2)])
        ]);
    }
  }

  [When("^the query and RuleTarget\\.Legalized are asked for csharp net10\\.0 and javascript es5$")]
  public void AskBoth() {
    foreach (var (target, profile) in new[] { ("csharp", "net10.0"), ("javascript", "es5") }) {
      var options = new Dictionary<string, string> { ["--to"] = target, ["--profile"] = profile };
      var query = TranslateCommand.CapabilityQuery(options);
      var (lower, accepts) = TranslateCommand.Probing(options);
      var oracle = RuleTarget.Neutral.Legalized(lower, accepts).Native!;
      this._differences.AddRange(this._operations
        .Where(operation => Answer(() => query.Native(operation)) != Answer(() => oracle(operation)))
        .Select(operation => $"{target} {profile}: {RuleTarget.Describe(operation)}"));
    }
  }

  [Then("^their Native answers are equal for every pair$")]
  public void Equal() {
    Assert.That(this._operations, Is.Not.Empty);
    Assert.That(this._differences, Is.Empty);
  }

  private static string Answer(Func<bool> ask) {
    try {
      return ask() ? "native" : "missing";
    } catch (Exception exception) {
      return exception.GetType().Name;
    }
  }

}
