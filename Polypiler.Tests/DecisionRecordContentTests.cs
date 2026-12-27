using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests;

/// <summary>
/// The content the issues of the decision records demand beyond their numbering: one worked example per
/// dependence kind in ADR 0016 (#2214), one example per fact status in ADR 0200 (#2219), and every
/// evidence class in the table of the verification chain (#2239). Test design 4 of each.
/// </summary>
[TestFixture]
public sealed class DecisionRecordContentTests {

  /// <summary>The bold labels of the examples of a section of a record.</summary>
  private static string[] Labels(string path, string heading) {
    var section = Regex.Match(Read(path), @"(?ms)^### " + Regex.Escape(heading) + @"\s*$(.*?)(?=^##|\z)");
    Assert.That(section.Success, Is.True, heading);
    return [.. Regex.Matches(section.Groups[1].Value, @"(?m)^\*\*([^*]+)\*\*").Select(match => match.Groups[1].Value)];
  }

  [TestCase("ReadAfterWrite")]
  [TestCase("WriteAfterRead")]
  [TestCase("WriteAfterWrite")]
  [TestCase("Order")]
  [TestCase("Control")]
  public void EffectDependencies_HaveAWorkedExamplePerKind(string kind)
    => Assert.That(Labels("docs/adr/0016-effect-dependencies.md", "6. Worked examples"), Has.Some.StartsWith($"`{kind}`:"));

  [Test]
  public void EffectDependencies_HaveTheDisjointStoresExample()
    => Assert.That(Labels("docs/adr/0016-effect-dependencies.md", "6. Worked examples"), Has.Some.StartsWith("Independent:"));

  [TestCase("Proven")]
  [TestCase("Guarded")]
  [TestCase("Assumed")]
  [TestCase("Observed")]
  [TestCase("Hypothesised")]
  public void FactConfidence_HasAnExamplePerStatus(string status)
    => Assert.That(Labels("docs/adr/0200-fact-confidence.md", "5. Examples"), Has.Some.StartsWith($"`{status}`"));

  [TestCase("tested")]
  [TestCase("bounded-checked")]
  [TestCase("proved")]
  public void VerificationChain_UsesEveryEvidenceClass(string evidenceClass)
    => Assert.That(VerificationChainRows(Read("docs/quality/VERIFICATION.md")).Select(row => row["Evidence class"]), Does.Contain(evidenceClass));

  [Test]
  public void VerificationChain_WithoutSection_HasNoRows()
    => Assert.That(VerificationChainRows("# Guide\n\n## Other\n\n| Boundary | Check | Evidence class |\n| --- | --- | --- |\n| a | b | tested |\n"), Is.Empty);

  [Test]
  public void VerificationChain_RowWithoutCheck_IsNamed()
    => Assert.That(
      VerificationChainErrors("## Verification chain\n\n| Boundary | Check | Evidence class |\n| --- | --- | --- |\n| a→b | — | proved |\n| c→d | x | weak |\n\nAfter.\n\n| Boundary | Check | Evidence class |\n| --- | --- | --- |\n| e→f | | |\n"),
      Is.EqualTo(new[] { "row 'a→b' names no check", "row 'c→d' names no evidence class" }));

  [Test]
  public void ParallelizationGuide_HasTheSixConditionsInOrder()
    => Assert.That(SectionHeadings(Read("docs/architecture/PARALLELIZATION.md")).Where(ParallelizationConditions.Contains), Is.EqualTo(ParallelizationConditions));

  [Test]
  public void TargetExecutionGuide_HasTheSixDecisionsInOrder()
    => Assert.That(SectionHeadings(Read("docs/architecture/TARGET-EXECUTION.md")).Where(TargetExecutionDecisions.Contains), Is.EqualTo(TargetExecutionDecisions));

  [TestCase("Integer representation")]
  [TestCase("Storage")]
  [TestCase("Invocation")]
  [TestCase("Exceptions")]
  [TestCase("Parallelism")]
  [TestCase("Memory access")]
  public void TargetExecutionGuide_StatesInputsAndCommandComForEveryDecision(string decision) {
    var section = Section(Read("docs/architecture/TARGET-EXECUTION.md"), decision);
    Assert.That(section, Does.Contain("**Inputs:**").And.Contain("**Decided by:**").And.Contain("**COMMAND.COM:**"), decision);
  }

  [Test]
  public void VectorizationGuide_HasTheSixStrategiesInOrder()
    => Assert.That(SectionHeadings(Read("docs/architecture/VECTORIZATION.md")).Where(VectorizationStrategies.Contains), Is.EqualTo(VectorizationStrategies));

  [Test]
  public void VectorizationGuide_StatesTheFiveConditionsForEveryStrategy() {
    var guide = Read("docs/architecture/VECTORIZATION.md");
    Assert.Multiple(() => {
      foreach (var strategy in VectorizationStrategies)
        Assert.That(MissingConditions(Section(guide, strategy), VectorizationConditions), Is.Empty, strategy);
    });
  }

  [Test]
  public void SectionHeadings_ReadAHeadingWrittenAsACodeSpanAsItsText()
    => Assert.That(SectionHeadings("## `Vector<T>`\n## `\n## Plain `code` inside\n"), Is.EqualTo(new[] { "Vector<T>", "`", "Plain `code` inside" }));

  [Test]
  public void Section_FindsAHeadingWrittenAsACodeSpan()
    => Assert.That(Section("## `Vector<T>`\nwide\n## B\nnarrow\n", "Vector<T>"), Does.Contain("wide").And.Not.Contain("narrow"));

  [Test]
  public void MissingConditions_NamesEachConditionNotStatedAsABoldItem()
    => Assert.That(MissingConditions("- **Independence:** yes\n- **Exceptions** no colon\nText **Reductions:** inline\n", ["Independence", "Exceptions", "Reductions"]),
      Is.EqualTo(new[] { "Exceptions", "Reductions" }));

  [Test]
  public void MissingHeadings_NamesEachMissingSection()
    => Assert.That(MissingHeadings("# Title\n\n## Independence\n\n### Reductions\n\nText ## Placement\n", ["Independence", "Reductions", "Placement"]),
      Is.EqualTo(new[] { "Reductions", "Placement" }));

  [Test]
  public void Section_EndsAtTheNextSection() {
    const string text = "## A\nfirst\n### A.1\nnested\n## B\nsecond\n";
    Assert.Multiple(() => {
      Assert.That(Section(text, "A"), Does.Contain("first").And.Contain("nested").And.Not.Contain("second"));
      Assert.That(Section(text, "B"), Does.Contain("second"));
      Assert.That(Section(text, "C"), Is.Empty);
    });
  }

}
