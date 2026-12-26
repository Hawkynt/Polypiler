using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Backends.VisualBasic;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VisualBasic;

/// <summary>
/// The steps of <c>be-vb-counted-loops.feature</c> (#3536), <c>be-vb-steps.feature</c> (#3537),
/// <c>be-vb-elements.feature</c> (#3551), <c>be-vb-text-constants.feature</c> (#3631) and <c>be-vb-bindings.feature</c> (#3632)
/// in <c>tests/features/lang/vb</c>: a C# function through the Visual Basic .NET backend, compiled by Roslyn's Visual Basic
/// compiler and called with an array.
/// </summary>
[Binding, Scope(Feature = "Counted loops in Visual Basic .NET"), Scope(Feature = "Steps inside a statement in Visual Basic .NET"), Scope(Feature = "Elements and comparisons in Visual Basic .NET"),
  Scope(Feature = "Text constants in Visual Basic .NET"), Scope(Feature = "Assignments inside a statement in Visual Basic .NET")]
public sealed class VisualBasicLoopSteps {

  private string _function = "";
  private string _source = "";

  [Given("^the C# function \"(.*)\"$")]
  public void TheFunction(string function) => this._function = "public " + function;

  [When("^it is translated to Visual Basic \"(.*)\"$")]
  public void Translated(string profile) {
    var translation = VbNetFixtures.Translate(PrototypeFixture.Import("Loops.cs", $"public static class Loops {{ {this._function} }}"), VisualBasicProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    this._source = translation.Source!;
  }

  [Then("^the file contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this._source, Does.Contain(text));

  [Then("^the file contains no \"(.*)\"$")]
  public void ContainsNo(string text) => Assert.That(this._source, Does.Not.Contain(text));

  [Then("^called with (-?\\d+(?:, -?\\d+)*) it returns (-?\\d+)$")]
  public void Returns(string elements, int expected) {
    var array = elements.Split(", ").Select(element => int.Parse(element, CultureInfo.InvariantCulture)).ToArray();
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(this._source), "F").Invoke(null, [array]), Is.EqualTo(expected), this._source);
  }

}
