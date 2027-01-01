using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

/// <summary>The steps of <c>tests/features/lang/cs/fe-cs-source-sets.feature</c> (#4568): the frontend takes the files as they are given.</summary>
[Binding, Scope(Feature = "Several C# source files are one import")]
public sealed class CSharpSourceSetSteps {

  private readonly List<CSharpSource> _files = [];
  private ImportResult? _result;

  /// <summary>A file of the set.</summary>
  [Given(@"^the C# file ""([^""]+)"" with ""(.*)""$")]
  public void AFile(string path, string text) => this._files.Add(new(path, text));

  /// <summary>The files are imported as one program, each with the usings it writes.</summary>
  [When(@"^the C# files are imported together$")]
  public void Imported() => this._result = CSharpFrontend.Import(this._files, new CSharpImportOptions());

  /// <summary>The files are imported as one program with the usings of the SDK.</summary>
  [When(@"^the C# files are imported together with implicit usings$")]
  public void ImportedWithUsings() => this._result = CSharpFrontend.Import(this._files, new CSharpImportOptions { ImplicitUsings = true });

  /// <summary>The module computes a value.</summary>
  [Then(@"^the interpreter gives (\d+) for ""(\w+)""$")]
  public void Computes(int value, string function) {
    Assert.That(this._result!.Diagnostics, Is.Empty);
    Assert.That(IrInterpreter.Call(this._result.Module!, function, []), Is.EqualTo(value));
  }

  /// <summary>The import ends with one diagnostic of a code at a file.</summary>
  [Then(@"^the import is refused with ""(PLY\d{4})"" at ""([^""]+)""$")]
  public void Refused(string code, string path) {
    Assert.That(this._result!.Module, Is.Null);
    Assert.That(this._result.Diagnostics, Has.Count.EqualTo(1));
    Assert.That((this._result.Diagnostics[0].Code, this._result.Diagnostics[0].File), Is.EqualTo((code, path)));
  }

}
