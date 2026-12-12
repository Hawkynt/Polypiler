using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Intrinsics;
using Polypiler.Core.Legalize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Spec;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Intrinsics;

/// <summary>
/// The steps of <c>tests/features/intrinsics/int-permute-interleave.feature</c> (#102): one line of IR
/// in the notation of the issue - <c>%r = Interleave.u8[g=1] %a, %b</c>, <c>%a, %b = Deinterleave.u16[g=1] %x</c> -
/// made a function of its operands, interpreted, expanded and checked against the contracts of
/// <c>spec/intrinsics/shuffle/</c>. A deinterleave gives its two halves packed, the even groups below.
/// </summary>
[Binding, Scope(Feature = "Interleave and deinterleave")]
public sealed class InterleaveSteps {

  private static readonly Regex _line = new(@"^(?:%r|%a, %b) = (\w+)\.([ui]\d+)(?:\[g=(\d+)\])? (%a, %b|%x)$", RegexOptions.CultureInvariant);

  private static readonly Lazy<IIntrinsicRegistry> _registry = new(() => IntrinsicCatalog.Build(
    new[] { "interleave", "deinterleave", "pairwiseinterleave", "pairwisedeinterleave", "parallelbitdeposit", "parallelbitextract" }.Select(Contract)));

  private IrModule? _module;
  private IrModule? _expanded;
  private IrType _operand = IrType.U8;
  private ulong _result;
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  /// <summary>The line as a function <c>F</c> of its operands that returns the node.</summary>
  [Given("^the IR " + StepText.Quoted + "$")]
  public void Ir(string line) {
    var match = _line.Match(line);
    Assert.That(match.Success, Is.True, line);
    var op = Enum.Parse<IrIntrinsicOp>(match.Groups[1].Value);
    this._operand = TypeOf(match.Groups[2].Value);
    var interleaves = match.Groups[4].Value == "%a, %b";
    var parameters = (interleaves ? new[] { "a", "b" } : ["x"]).Select(name => new IrLocal(name, this._operand)).ToList();
    var result = interleaves ? Doubled(this._operand) : this._operand;
    IrExpr[] attributes = match.Groups[3].Success ? [new IrConst(IrType.I32, long.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))] : [];
    var node = new IrIntrinsic(op, result, [.. parameters.Select(parameter => (IrExpr)new IrLocalRef(parameter)), .. attributes]);
    this._module = new IrModule("M", [new IrFunction("F", true, result, parameters, [], new IrBlock([new IrReturn(node)]))]);
  }

  [When("^it is interpreted with a = (0x[0-9A-F]+) and b = (0x[0-9A-F]+)$")]
  public void InterpretPair(string a, string b) => this._result = Call(this._module!, Hex(a), Hex(b));

  [When("^it is interpreted with x = (0x[0-9A-F]+)$")]
  public void InterpretOne(string x) => this._result = Call(this._module!, Hex(x));

  [When("^ExpandIntrinsics runs for the family " + StepText.Quoted + " only$")]
  public void Expand(string family)
    => this._expanded = ExpandIntrinsics.Run(this._module!, _registry.Value, node => node.Op.ToString() == family);

  [When("^the verifier runs$")]
  public void Verify() => this._diagnostics = IntrinsicVerifier.Verify(this._module!, _registry.Value);

  [Then("^%r is (0x[0-9A-F]+)$")]
  public void Result(string expected) => Assert.That(this._result, Is.EqualTo(Hex(expected)));

  /// <summary>The projections of a deinterleave: <c>Even</c> the lower half, <c>Odd</c> the upper one.</summary>
  [Then("^%a is (0x[0-9A-F]+) and %b is (0x[0-9A-F]+)$")]
  public void Halves(string a, string b) {
    var half = this._operand.Bits / 2;
    Assert.That((this._result & ((1UL << half) - 1), this._result >> half), Is.EqualTo((Hex(a), Hex(b))));
  }

  [Then("^the IR contains ParallelBitDeposit\\.(u\\d+) with mask (0x[0-9A-F]+) and ParallelBitDeposit\\.(u\\d+) with mask (0x[0-9A-F]+)$")]
  public void Deposits(string first, string firstMask, string second, string secondMask) {
    Assert.That(IrVerifier.Verify(this._expanded!), Is.Empty);
    var nodes = this._expanded!.Functions.Single(function => function.Name == "F").Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIntrinsic>().ToList();
    Assert.That(nodes.Any(node => node.Op == IrIntrinsicOp.Interleave), Is.False);
    Assert.That(nodes.Where(node => node.Op == IrIntrinsicOp.ParallelBitDeposit).Select(node => (node.Type.ToString(), (ulong)((IrConst)node.Arguments[1]).Value)),
      Is.EquivalentTo(new[] { (first, Hex(firstMask)), (second, Hex(secondMask)) }));
  }

  [Then("^interpreting both versions for all (\\d+) pairs of a and b gives (\\d+) mismatches$")]
  public void BothVersions(int pairs, int mismatches) {
    var found = 0;
    var tried = 0;
    for (var a = 0UL; a < 256; ++a)
      for (var b = 0UL; b < 256; ++b, ++tried)
        if (Call(this._module!, a, b) != Call(this._expanded!, a, b))
          ++found;

    Assert.That((tried, found), Is.EqualTo((pairs, mismatches)));
  }

  [Then("^it reports (PLY\\d{4}) for attribute 'g' = (\\d+)$")]
  public void ReportsAttribute(string code, int group) {
    Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
    Assert.That(this._diagnostics[0].Message, Does.Contain($"attribute 'g' = {group} is outside"));
  }

  [Then("^it reports (PLY\\d{4}) " + StepText.Quoted + "$")]
  public void Reports(string code, string message)
    => Assert.That(this._diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { (code, message) }));

  private ulong Call(IrModule module, params ulong[] values) {
    var result = IrInterpreter.Call(module, "F", [.. values.Select(value => Host(this._operand, value))]);
    return Convert.ToUInt64(result, CultureInfo.InvariantCulture);
  }

  private static object Host(IrType type, ulong value) => type.Kind switch {
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I8 => unchecked((sbyte)value),
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.U32 => (uint)value,
    _ => value
  };

  private static IrType TypeOf(string name) => new[] { IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64 }.Single(type => type.ToString() == name);

  private static IrType Doubled(IrType type) => type.Bits switch { 8 => IrType.U16, 16 => IrType.U32, _ => IrType.U64 };

  private static ulong Hex(string text) => ulong.Parse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static IntrinsicContract Contract(string name) {
    var relative = $"intrinsics/shuffle/{name}.yaml";
    return ContractLoader.Load(name + ".yaml", SpecDocument.Parse(relative, File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", relative))).Root);
  }

}
