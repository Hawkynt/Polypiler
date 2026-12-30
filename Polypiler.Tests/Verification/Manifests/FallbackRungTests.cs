using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Verification.Manifests;

/// <summary>
/// The fallback rung of each function and the evidence class of each boundary of the verification
/// chain in the manifest (#2241): the names, the rungs read from a legalized module, the boundaries a
/// translation crosses, the schema and the round trip through the writer and the reader.
/// </summary>
[TestFixture]
public sealed class FallbackRungTests {

  private static readonly IrType _int = IrType.I32;

  private static IrFunction Function(string name, params string[] callees)
    => new(name, true, _int, [], [], new IrBlock([.. callees.Select(callee => (IrStmt)new IrExprStmt(new IrCall(callee, _int, []))), new IrReturn(new IrConst(_int, 0))]));

  private static IrModule Module(IReadOnlyList<IrFunction> functions, params string[] bound)
    => new("M", functions) { Implementations = [.. bound.Select(name => (name, "Library." + name))] };

  private static bool Refuses<TException>(Action call) where TException : Exception {
    try {
      call();
      return false;
    } catch (TException) {
      return true;
    }
  }

  [TestCase(FallbackRung.Native, "native")]
  [TestCase(FallbackRung.Recovered, "recovered")]
  [TestCase(FallbackRung.Synthesized, "synthesized")]
  [TestCase(FallbackRung.Emulated, "emulated")]
  [TestCase(FallbackRung.Interpreted, "interpreted")]
  public void ARung_IsNamedAndReadBack(FallbackRung rung, string name)
    => Assert.That((EvidenceNames.Name(rung), EvidenceNames.TryParse(name, out FallbackRung read), read), Is.EqualTo((name, true, rung)));

  [TestCase(EvidenceClass.Tested, "tested")]
  [TestCase(EvidenceClass.BoundedChecked, "bounded-checked")]
  [TestCase(EvidenceClass.Proved, "proved")]
  public void AClass_IsNamedAndReadBack(EvidenceClass evidence, string name)
    => Assert.That((EvidenceNames.Name(evidence), EvidenceNames.TryParse(name, out EvidenceClass read), read), Is.EqualTo((name, true, evidence)));

  [TestCase("Native")]
  [TestCase("")]
  [TestCase(null)]
  public void AnUnknownName_IsNoRungAndNoClass(string? name)
    => Assert.That((EvidenceNames.TryParse(name, out FallbackRung _), EvidenceNames.TryParse(name, out EvidenceClass _)), Is.EqualTo((false, false)));

  [Test]
  public void AValueOutsideTheEnums_HasNoName()
    => Assert.That(new Action[] { () => EvidenceNames.Name((FallbackRung)99), () => EvidenceNames.Name((EvidenceClass)99) }.Select(Refuses<ArgumentOutOfRangeException>),
      Is.All.True);

  [Test]
  public void TheWeakestRung_IsTheOneFurthestDownTheLadder()
    => Assert.That((EvidenceNames.Weakest([FallbackRung.Native, FallbackRung.Emulated, FallbackRung.Synthesized]), EvidenceNames.Weakest(Array.Empty<FallbackRung>())),
      Is.EqualTo(((FallbackRung?)FallbackRung.Emulated, (FallbackRung?)null)));

  [Test]
  public void TheWeakestClass_IsTheWeakestBoundary()
    => Assert.That((EvidenceNames.Weakest([EvidenceClass.Proved, EvidenceClass.BoundedChecked]), EvidenceNames.Weakest(Array.Empty<EvidenceClass>())),
      Is.EqualTo(((EvidenceClass?)EvidenceClass.BoundedChecked, (EvidenceClass?)null)));

  [Test]
  public void AFunction_CallingABoundImplementation_IsSynthesized_AndTheImplementationIsNoFunctionOfItsOwn() {
    var rungs = FallbackRungs.Of(Module([Function("Rotl", "rotl64"), Function("Add"), Function("rotl64")], "rotl64"), false);
    Assert.That(rungs, Is.EquivalentTo(new Dictionary<string, FallbackRung> { ["Rotl"] = FallbackRung.Synthesized, ["Add"] = FallbackRung.Native }));
  }

  [Test]
  public void AFunction_ReachingAnImplementationThroughAnother_IsSynthesized_ACycleEndsTheSearch() {
    var rungs = FallbackRungs.Of(Module([Function("Outer", "Inner", "Outer"), Function("Inner", "Inner", "helper"), Function("Loop", "Loop", "Missing"), Function("helper")], "helper"), false);
    Assert.That((rungs["Outer"], rungs["Inner"], rungs["Loop"]), Is.EqualTo((FallbackRung.Synthesized, FallbackRung.Synthesized, FallbackRung.Native)));
  }

  [Test]
  public void AFunctionValue_OfAnImplementation_CountsAsAUse() {
    var taker = new IrFunction("Taker", true, _int, [], [], new IrBlock([new IrExprStmt(new IrFunctionRef(_int, "helper")), new IrReturn(new IrConst(_int, 0))]));
    Assert.That(FallbackRungs.Of(Module([taker, Function("helper")], "helper"), false)["Taker"], Is.EqualTo(FallbackRung.Synthesized));
  }

  [Test]
  public void LiftedCode_IsRecovered_UnlessItUsesTheLibrary() {
    var rungs = FallbackRungs.Of(Module([Function("Lifted"), Function("Wide", "mul64"), Function("mul64")], "mul64"), true);
    Assert.That((rungs["Lifted"], rungs["Wide"]), Is.EqualTo((FallbackRung.Recovered, FallbackRung.Synthesized)));
  }

  [Test]
  public void AnEmptyModule_HasNoFunctions()
    => Assert.That(FallbackRungs.Functions(new IrModule("M", []), FallbackRungs.Of(new IrModule("M", []), false), false), Is.Empty);

  [Test]
  public void TheWrittenFunctions_KeepTheRungsReadBeforeTheImplementationsWereInlined() {
    var before = FallbackRungs.Of(Module([Function("Rotl", "rotl64"), Function("Add"), Function("rotl64")], "rotl64"), false);
    var written = Module([Function("Rotl"), Function("Add")], "rotl64");
    Assert.That(FallbackRungs.Functions(written, before, false), Is.EqualTo(new[] { new ManifestFunction("Rotl", FallbackRung.Synthesized), new ManifestFunction("Add", FallbackRung.Native) }));
  }

  [Test]
  public void AFunctionThePassesMade_TakesTheRungOfItsOrigin_OrItsOwn() {
    var before = FallbackRungs.Of(Module([Function("Map", "rotl64"), Function("Plain"), Function("rotl64")], "rotl64"), false);
    var written = Module([
      Function("Map"), Function("Plain"),
      Function("Map_int") with { SpecialisedFrom = "Map" },
      Function("Plain_clone"),
      Function("Plain_fresh", "rotl64"),
      Function("Orphan") with { SpecialisedFrom = "Gone" },
      Function("rotl64")
    ], "rotl64") with { Clones = [new IrClone("Plain_clone", "Plain", "k", 1)] };
    var rungs = FallbackRungs.Functions(written, before, false).ToDictionary(function => function.Name, function => function.FallbackRung);
    Assert.That(rungs, Is.EquivalentTo(new Dictionary<string, FallbackRung> {
      ["Map"] = FallbackRung.Synthesized, ["Plain"] = FallbackRung.Native, ["Map_int"] = FallbackRung.Synthesized,
      ["Plain_clone"] = FallbackRung.Native, ["Plain_fresh"] = FallbackRung.Synthesized, ["Orphan"] = FallbackRung.Native
    }));
  }

  [Test]
  public void ACopyOfANativeFunction_ThatNowUsesTheLibrary_IsSynthesized() {
    var before = FallbackRungs.Of(Module([Function("Plain")]), false);
    var written = Module([Function("Plain"), Function("Plain_int", "helper") with { SpecialisedFrom = "Plain" }, Function("helper")], "helper");
    Assert.That(FallbackRungs.Functions(written, before, false).Single(function => function.Name == "Plain_int").FallbackRung, Is.EqualTo(FallbackRung.Synthesized));
  }

  [Test]
  public void ASourceTranslation_CrossesEveryBoundaryButTheRecovery_AndTheOptimizerOnlyWhereItChangedSomething()
    => Assert.That((VerificationChain.Crossed(false, true).Select(boundary => boundary.Boundary), VerificationChain.Crossed(false, false).Select(boundary => boundary.Boundary)),
      Is.EqualTo((new[] { "input-imported", "recovered-optimized", "optimized-legalized", "legalized-artefact", "end-to-end" },
        new[] { "input-imported", "optimized-legalized", "legalized-artefact", "end-to-end" })));

  [Test]
  public void LiftedCode_CrossesTheRecovery()
    => Assert.That(VerificationChain.Crossed(true, true).Select(boundary => boundary.Boundary), Is.EqualTo(VerificationChain.Boundaries.Select(boundary => boundary.Boundary)));

  [Test]
  public void OnlyABoundedCheck_StatesABound()
    => Assert.That(VerificationChain.Boundaries.Select(boundary => (boundary.EvidenceClass == EvidenceClass.BoundedChecked) == (boundary.Bound is not null)), Is.All.True);

  [Test]
  public void ABoundary_IsFoundByItsName_AndAnUnknownNameIsRefused()
    => Assert.That((VerificationChain.Of("end-to-end").EvidenceClass, Refuses<ArgumentException>(() => VerificationChain.Of("source-target"))),
      Is.EqualTo((EvidenceClass.Tested, true)));

  /// <summary>The table of the code is the table of VERIFICATION.md: the same boundaries in the same order, each with the same class.</summary>
  [Test]
  public void TheChain_IsTheTableOfTheVerificationGuide() {
    var rows = DocumentationChecks.VerificationChainRows(DocumentationChecks.ReadLf(PrototypeFixture.RepositoryRoot + "/docs/quality/VERIFICATION.md"));
    Assert.That(VerificationChain.Boundaries.Select(boundary => (boundary.Boundary, EvidenceNames.Name(boundary.EvidenceClass))),
      Is.EqualTo(rows.Select(row => (row["Boundary"].Replace("→", "-", StringComparison.Ordinal).Replace(' ', '-'), row["Evidence class"]))));
  }

  [Test]
  public void AManifestWithoutAFallbackRung_IsRefusedByTheSchema_NamingIt() {
    var tree = ManifestFixtures.Tree("generated.json");
    tree["functions"]![0]!.AsObject().Remove("fallbackRung");
    var errors = ManifestSchema.Default.Evaluate(JsonSerializer.SerializeToElement(tree));
    Assert.That(errors.Single(), Is.EqualTo(("/functions/0", "Required properties [\"fallbackRung\"] are not present")));
  }

  [TestCase("functions")]
  [TestCase("chain")]
  public void AManifestWithoutTheList_IsRefused(string property) {
    var tree = ManifestFixtures.Tree("generated.json");
    tree.Remove(property);
    Assert.That(ManifestSchema.Default.Evaluate(JsonSerializer.SerializeToElement(tree)).Single().Reason, Does.Contain($"\"{property}\""));
  }

  [TestCase("native", true)]
  [TestCase("emulated", true)]
  [TestCase("compiled", false)]
  public void TheSchema_KnowsTheRungs(string rung, bool valid) {
    var tree = ManifestFixtures.Tree("generated.json");
    tree["functions"]![0]!["fallbackRung"] = rung;
    Assert.That(ManifestSchema.Default.Evaluate(JsonSerializer.SerializeToElement(tree)), valid ? Is.Empty : Is.Not.Empty);
  }

  [TestCase("tested", null, true)]
  [TestCase("proved", null, true)]
  [TestCase("bounded-checked", "every input of 8 bits", true)]
  [TestCase("bounded-checked", null, false)]
  [TestCase("tested", "every input of 8 bits", false)]
  [TestCase("checked", null, false)]
  public void ABoundedCheck_AndOnlyIt_StatesItsBound(string evidence, string? bound, bool valid) {
    var tree = ManifestFixtures.Tree("generated.json");
    tree["chain"]![0]!["evidenceClass"] = evidence;
    tree["chain"]![0]!["bound"] = bound;
    Assert.That(ManifestSchema.Default.Evaluate(JsonSerializer.SerializeToElement(tree)), valid ? Is.Empty : Is.Not.Empty);
  }

  [Test]
  public void AModuleWithNoFunctions_GivesAValidManifest() {
    var tree = ManifestFixtures.Tree("generated.json");
    tree["api"] = new JsonArray();
    tree["functions"] = new JsonArray();
    Assert.That(ManifestSchema.Default.Evaluate(JsonSerializer.SerializeToElement(tree)), Is.Empty);
  }

  /// <summary>A hand-built manifest of lifted code (test design #3), until a lifted 6502 routine is translated (#2222).</summary>
  [Test]
  public void EveryRungAndClass_SurvivesTheWriterAndTheReader() {
    var manifest = ManifestFixtures.Minimal with {
      Functions = [.. Enum.GetValues<FallbackRung>().Select(rung => new ManifestFunction("F" + (int)rung, rung))],
      Chain = VerificationChain.Crossed(true, true)
    };
    var text = ManifestWriter.Serialize(manifest);
    var (read, diagnostics) = ManifestFixtures.Parse(text);
    Assert.That((diagnostics, read!.Functions, read.Chain, ManifestWriter.Serialize(read)),
      Is.EqualTo((Array.Empty<Polypiler.Core.Diagnostic>(), manifest.Functions, manifest.Chain, text)));
  }

  [Test]
  public void TheWriter_PutsTheFunctionsAfterTheApi_AndTheChainAfterTheToolchains() {
    var names = JsonNode.Parse(ManifestWriter.Serialize(ManifestFixtures.Minimal))!.AsObject().Select(property => property.Key).ToList();
    Assert.That((names.IndexOf("functions") - names.IndexOf("api"), names.IndexOf("chain") - names.IndexOf("toolchains")), Is.EqualTo((1, 1)));
  }

}
