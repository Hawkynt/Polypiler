using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-recovery-levels.feature</c>: the guide of the six recovery
/// levels has a heading per level, is linked from the documentation index and links nothing missing; a
/// copy without one level is named by the check.
/// </summary>
[Binding, Scope(Feature = "The recovery-levels guide")]
public sealed class SpecRecoveryLevelsSteps {

  /// <summary>The guide, relative to the repository.</summary>
  public const string Guide = "docs/architecture/RECOVERY-LEVELS.md";

  private string _text = "";
  private List<string> _missing = [];

  /// <summary>Reads the guide of the repository.</summary>
  [Given("^docs/architecture/RECOVERY-LEVELS.md$")]
  public void TheGuide() => this._text = Read(Guide);

  /// <summary>The guide with the heading of one level taken out.</summary>
  [Given("^a fixture copy without the heading " + StepText.Quoted + "$")]
  public void CopyWithout(string heading) {
    var text = Read(Guide);
    this._text = Regex.Replace(text, $"(?m)^## {Regex.Escape(heading)}\\b.*$", "");
    Assert.That(this._text, Is.Not.EqualTo(text));
  }

  /// <summary>Collects the levels without a heading.</summary>
  [When("^its headings are read$")]
  public void ReadHeadings() => this._missing = MissingLevelHeadings(this._text, RecoveryLevels);

  /// <summary>Every level from the first to the last has its heading.</summary>
  [Then("^it has the headings " + StepText.Quoted + " to " + StepText.Quoted + "$")]
  public void HasHeadings(string first, string last) {
    Assert.That((RecoveryLevels[0], RecoveryLevels[^1]), Is.EqualTo((first, last)));
    Assert.That(this._missing, Is.Empty);
  }

  /// <summary>The index links the guide, and neither has a missing link target.</summary>
  [Then("^docs/README.md links it and DocumentationChecks.LinkErrors returns no missing target$")]
  public void Indexed() {
    Assert.That(Read("docs/README.md"), Does.Contain("(architecture/RECOVERY-LEVELS.md)"));
    Assert.That(new[] { Guide, "docs/README.md", "docs/architecture/MACHINE-IR.md" }.SelectMany(path => LinkErrors(path, Read(path))), Is.Empty);
  }

  /// <summary>Exactly the missing level is named.</summary>
  [Then("^the check names " + StepText.Quoted + "$")]
  public void Names(string heading) => Assert.That(this._missing, Is.EqualTo(new[] { heading }));

}
