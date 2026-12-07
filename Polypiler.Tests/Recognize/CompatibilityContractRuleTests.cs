using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// The rules that change the width of a memory access consult the compatibility contract (ADR 0014,
/// #1999): the byte stores of O0141 and the byte loads of O0140 merge under <c>semantic</c> and stay as
/// written under <c>hardware</c>, which says so in a note.
/// </summary>
[TestFixture]
public sealed class CompatibilityContractRuleTests {

  private const string Store = "public static byte[] F(byte[] b, int i, uint v) { b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); return b; }";
  private const string Load = "public static uint F(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);";
  private const string Rotate = "public static uint F(uint x) => (x << 8) | (x >> 24);";

  private static OptimizationResult Optimized(string methods, CompatibilityContract? contract) {
    var options = RecognitionFixtures.Options;
    return Optimizer.Run(PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods)), contract is null ? options : options with { Contract = contract });
  }

  [TestCase(Store, "O0141")]
  [TestCase(Load, "O0140")]
  public void ByDefault_TheAccessesMerge(string methods, string id) {
    var result = Optimized(methods, null);
    Assert.That(result.Applications.Select(application => application.Id), Has.Member(id));
    Assert.That(result.Notes, Has.None.Contains("contract"));
  }

  [TestCase(Store, "O0141")]
  [TestCase(Load, "O0140")]
  public void Semantic_MergesTheAccesses(string methods, string id)
    => Assert.That(Optimized(methods, CompatibilityContract.Semantic).Applications.Select(application => application.Id), Has.Member(id));

  [TestCase(Store, "O0141", CompatibilityLevel.Hardware)]
  [TestCase(Load, "O0140", CompatibilityLevel.Hardware)]
  [TestCase(Store, "O0141", CompatibilityLevel.Timing)]
  [TestCase(Load, "O0140", CompatibilityLevel.Timing)]
  public void AContractThatKeepsAccessWidths_KeepsTheAccessesAndSaysWhy(string methods, string id, CompatibilityLevel level) {
    var contract = CompatibilityContract.Of(level);
    var result = Optimized(methods, contract);
    Assert.That(result.Applications.Select(application => application.Id), Has.No.Member(id));
    Assert.That(result.Notes.Where(note => note.Contains("contract", System.StringComparison.Ordinal)), Is.EqualTo(new[] { $"{id} not applied: the {contract.Name} compatibility contract keeps the width of every memory access ('F')" }));
  }

  /// <summary>A rule that leaves the accesses as they are is not the contract's business.</summary>
  [Test]
  public void Hardware_LeavesTheOtherRulesAlone() {
    var result = Optimized(Rotate, CompatibilityContract.Hardware);
    Assert.That(result.Applications.Select(application => application.Id), Has.Member("O0100"));
    Assert.That(result.Notes, Has.None.Contains("contract"));
  }

  [Test]
  public void TheContract_IsSemanticUnlessSaid() {
    Assert.That(new OptimizerOptions().Contract, Is.SameAs(CompatibilityContract.Semantic));
    var function = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(Rotate)).Functions.Single();
    Assert.That(new RuleContext(function, RuleTarget.Neutral).Contract, Is.SameAs(CompatibilityContract.Semantic));
  }

  /// <summary>A context without a note still refuses: the contract decides, the note only reports it.</summary>
  [TestCase(CompatibilityLevel.Semantic, false)]
  [TestCase(CompatibilityLevel.Hardware, true)]
  public void Forbids_WithoutANote_FollowsTheContract(CompatibilityLevel level, bool forbidden) {
    var function = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(Rotate)).Functions.Single();
    var context = new RuleContext(function, RuleTarget.Neutral) { Contract = CompatibilityContract.Of(level) };
    Assert.That(context.Forbids("O0141", CompatibilityDimension.AccessWidths), Is.EqualTo(forbidden));
    Assert.That(context.Forbids("O0141", CompatibilityDimension.Results), Is.True);
  }

}
