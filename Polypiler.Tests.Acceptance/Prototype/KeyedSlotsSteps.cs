using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>The steps of <c>tests/features/lang/cs/be-cs-keyed-slots.feature</c>.</summary>
[Binding, Scope(Feature = "Insertion-ordered maps in public C# signatures")]
public sealed class KeyedSlotsSteps {

  private IrModule? _module;
  private string _profile = "net10.0";
  private string _text = "";

  /// <summary>A fixture of the Perl frontend, imported without a diagnostic.</summary>
  [Given("^the Perl fixture \"(.*)\"$")]
  public void PerlFixture(string name) {
    var result = PerlFrontend.Import(name, File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "perl", "frontend", name)));
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    this._module = result.Module;
  }

  /// <summary>A C# method that fills a set of doubles, which a profile of .NET Framework keeps with the comparer of float keys.</summary>
  [Given("^a module with a set of f64 for (\\S+)$")]
  public void SetOfDoubles(string profile) {
    var source = PrototypeFixture.Wrap("public static int F() { var s = new System.Collections.Generic.HashSet<double>(); s.Add(0.5); return s.Count; }");
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    (this._module, this._profile) = (result.Module, profile);
  }

  /// <summary>The C# of the module for the profile.</summary>
  [When("^it is translated to csharp$")]
  public void Translated() => this._text = LegalizedCSharp.Emit(this._module!, CSharpProfile.Parse(this._profile))[0].Content;

  /// <summary>Roslyn compiles the file with warnings as errors.</summary>
  [Then("^the C# compiler reports nothing$")]
  public void Compiles() {
    var profile = CSharpProfile.Parse(this._profile);
    Assert.That(GeneratedCSharp.ComplaintsFor(this._text, this._profile, profile.LanguageVersionName), Is.Empty);
  }

  /// <summary>The slots are a public nested class.</summary>
  [Then("^KeyedSlots is a public nested class$")]
  public void SlotsArePublic() => Assert.That(this._text, Does.Contain("public sealed class KeyedSlots<TKey, TValue>"));

  /// <summary>The comparer of float keys is a private nested class.</summary>
  [Then("^FloatKeys is a private nested class$")]
  public void ComparerIsPrivate() => Assert.That(this._text, Does.Contain("private sealed class FloatKeys"));

}
