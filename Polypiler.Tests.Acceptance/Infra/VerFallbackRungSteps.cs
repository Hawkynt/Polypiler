using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/ver-fallback-rung.feature</c> (#2241). The translations run
/// through <see cref="PolypilerRunner"/>, the first one of a scenario as the real executable, and the
/// manifest they write is read back by <see cref="ManifestReader"/>, which checks it against the schema.
/// </summary>
[Binding, Scope(Feature = "Fallback rung and evidence class in the manifest")]
public sealed class VerFallbackRungSteps(ScenarioWorkspace workspace, PolypilerRunner polypiler) {

  private const string Output = "out";

  /// <summary>A 64-bit rotation: ES5 has no 64-bit integer, so legalization binds the shifts of the runtime library.</summary>
  private const string Rotation = """
    using System.Numerics;

    public static class Rotation {
      public static ulong Rotl(ulong x, int n) => BitOperations.RotateLeft(x, n);
    }
    """;

  private string _source = "";
  private Manifest? _manifest;
  private JsonObject? _tree;
  private (string Pointer, string Reason)[] _errors = [];

  private void Translate(string file, params string[] target) {
    var result = polypiler.Run(["translate", file, "--from", "csharp", .. target, "--output", Output]);
    Assert.That(result.ExitCode, Is.EqualTo((int)ExitCode.Success), result.Stderr);
  }

  private Manifest ReadManifest() {
    var bag = new DiagnosticBag();
    var manifest = ManifestReader.Read(workspace.Resolve(Path.Combine(Output, Manifest.FileName)), bag);
    Assert.That(bag.Items.Select(item => item.Message), Is.Empty);
    return manifest!;
  }

  /// <summary>Copies a source of <c>tests/fixtures/prototype</c> into the workspace.</summary>
  [Given("^the prototype fixture (.+)$")]
  public void PrototypeFixture_(string name)
    => this._source = Path.GetFileName(workspace.Copy(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", name), name));

  /// <summary>Translates the source to C# for a profile and reads the manifest.</summary>
  [When("^it is translated to csharp (.+)$")]
  public void TranslatedToCSharp(string profile) {
    this.Translate(this._source, "--to", "csharp", "--profile", profile);
    this._manifest = this.ReadManifest();
  }

  /// <summary>Every function of the output, and there is at least one, stands on the rung.</summary>
  [Then("^the manifest gives every function fallbackRung " + StepText.Quoted + "$")]
  public void EveryFunctionHasTheRung(string rung)
    => Assert.That((this._manifest!.Functions.Count > 0, this._manifest.Functions.Select(function => EvidenceNames.Name(function.FallbackRung)).Distinct().ToArray()),
      Is.EqualTo((true, new[] { rung })));

  /// <summary>The chain holds the boundary with the class.</summary>
  [Then("^the end-to-end boundary has evidenceClass " + StepText.Quoted + "$")]
  public void EndToEndHasTheClass(string evidence)
    => Assert.That(this._manifest!.Chain.Where(boundary => boundary.Boundary == VerificationChain.EndToEnd).Select(boundary => EvidenceNames.Name(boundary.EvidenceClass)), Is.EqualTo(new[] { evidence }));

  /// <summary>
  /// Translates the rotation to JavaScript ES5; the output computes it with the 64-bit shifts of the
  /// runtime library that the passes inlined, which shows the helper was chosen.
  /// </summary>
  [Given("^a method using RotateLeft translated to javascript es5 where selection chose the helper$")]
  public void RotationOnEs5() {
    workspace.Write("Rotation.cs", Rotation);
    this.Translate("Rotation.cs", "--to", "javascript", "--profile", "es5");
    var written = Directory.GetFiles(workspace.Resolve(Output), "Rotation.*").Single();
    Assert.That(File.ReadAllText(written), Does.Contain("shiftLeft64").And.Contain("shiftRightLogical64"));
  }

  /// <summary>Reads the manifest the translation wrote.</summary>
  [When("^the manifest is written$")]
  public void TheManifestIsWritten() => this._manifest = this.ReadManifest();

  /// <summary>The one function of the output stands on the rung.</summary>
  [Then("^the function's fallbackRung is " + StepText.Quoted + "$")]
  public void TheFunctionHasTheRung(string rung)
    => Assert.That(this._manifest!.Functions.Select(function => (function.Name, EvidenceNames.Name(function.FallbackRung))), Is.EqualTo(new[] { ("Rotl", rung) }));

  /// <summary>The valid fixture <c>generated.json</c> with the rung of its function removed.</summary>
  [Given("^a manifest fixture without fallbackRung$")]
  public void FixtureWithoutRung() {
    this._tree = JsonNode.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "manifest", "generated.json")))!.AsObject();
    this._tree["functions"]![0]!.AsObject().Remove("fallbackRung");
  }

  /// <summary>Evaluates the schema of the repository on it.</summary>
  [When("^it is validated against the schema$")]
  public void Validated()
    => this._errors = [.. ManifestSchema.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas")).Evaluate(JsonSerializer.SerializeToElement(this._tree))];

  /// <summary>Exactly one error, and it names the property.</summary>
  [Then("^validation fails naming " + StepText.Quoted + "$")]
  public void FailsNaming(string property)
    => Assert.That(this._errors.Select(error => error.Reason).Single(), Does.Contain($"\"{property}\""));

}
