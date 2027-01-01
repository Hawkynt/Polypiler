using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Ci;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary><see cref="FocusSelection"/>: the tests and layers a set of changed paths selects.</summary>
[TestFixture]
public sealed class FocusSelectionTests {

  private const string Tail = "&TestCategory!=Sweep&TestCategory!=UnderLoad";

  private const string FocusedCore = "schema: 1\nlayer: core\ntoolchains: [dotnet-sdk]\nos: [ubuntu-latest]\npaths: [\"**\"]\nalways: true\npush: focus\nfocus: [\"FullyQualifiedName~Polypiler.Tests.Architecture.\"]\n";

  /// <summary>A tree with test folders, projects, a feature and fixtures, and the layers core (focused) and rust.</summary>
  private static CiTree Tree() {
    var tree = new CiTree();
    tree.Write("tooling/ci/layers/core.yaml", FocusedCore)
      .Write("Polypiler.Tests/Frontends/Kotlin/KotlinTests.cs", "")
      .Write("Polypiler.Tests/Backends/Rust/RustTests.cs", "")
      .Write("Polypiler.Tests/Backends/Kotlin/KotlinTests.cs", "")
      .Write("Polypiler.Tests/bin/Release/Kotlin/x.dll", "")
      .Write("Polypiler.Tests.Acceptance/Kotlin/KotlinCorpusTests.cs", "")
      .Write("Polypiler.Tests.Acceptance/Infra/Ci/infra-ci-x.feature", "")
      .Write("Polypiler.Core.Frontends.Kotlin/Polypiler.Core.Frontends.Kotlin.csproj", "")
      .Write("Polypiler.Core.Backends.Rust/Polypiler.Core.Backends.Rust.csproj", "")
      .Write("Polypiler.Core/Polypiler.Core.csproj", "")
      .Write("Polypiler.Tests/Polypiler.Tests.csproj", "")
      .Write("tests/features/infra/infra-ci-core.feature", "@Layer.core\nFeature: Core CI layer\n\n  Scenario: x\n");
    return tree;
  }

  private static FocusResult Select(CiTree tree, string? layer, Func<string, bool> available, params string[] changed)
    => FocusSelection.Select(tree.Root, changed, CiLayer.LoadAll(tree.Root).Layers, layer, available);

  private static FocusResult Select(CiTree tree, params string[] changed) => Select(tree, null, _ => true, changed);

  private static string[] Fqn(params string[] names) => [.. names.Select(name => "FullyQualifiedName~" + name)];

  /// <summary>Test design 1: a source project selects its test folder in each test project, by its path or by its last name; a frontend also every backend folder.</summary>
  [Test]
  public void SourceProject_SelectsItsTestFolders_AndTheStructuralTerms() {
    using var tree = Tree();
    var result = Select(tree, "Polypiler.Core.Frontends.Kotlin/Lowering/KotlinLowerer.cs");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Frontends.Kotlin.", "Polypiler.Tests.Acceptance.Kotlin.", "Polypiler.Tests.Backends.", "Polypiler.Tests.Architecture.")));
    Assert.That(result.Filter, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Frontends.Kotlin.|FullyQualifiedName~Polypiler.Tests.Acceptance.Kotlin.|FullyQualifiedName~Polypiler.Tests.Backends.|FullyQualifiedName~Polypiler.Tests.Architecture.)" + Tail));
    Assert.That(result.Notices, Is.Empty);
    Assert.That(() => TestFilter.Parse(result.Filter), Throws.Nothing);
    Assert.That(result.Filter, Does.Not.Contain("Slow"), "the slow tests of the area run");
  }

  /// <summary>A tree of the JavaScript frontend, whose tests live beside its own folder, the IR and a backend (#3641).</summary>
  private static CiTree ImportTree() {
    var tree = new CiTree();
    tree.Write("tooling/ci/layers/core.yaml", FocusedCore)
      .Write("Polypiler.Core.Frontends.JavaScript/Polypiler.Core.Frontends.JavaScript.csproj", "")
      .Write("Polypiler.Core.IR/Polypiler.Core.IR.csproj", "")
      .Write("Polypiler.Core.Backends.Rust/Polypiler.Core.Backends.Rust.csproj", "")
      .Write("Polypiler.Tests/Polypiler.Tests.csproj", "")
      .Write("Polypiler.Tests/Frontends/JavaScript/JavaScriptTests.cs", "using Polypiler.Core.Frontends.JavaScript;\n")
      .Write("Polypiler.Tests/Objects/JavaScriptAccessorOverFieldTests.cs", "using System;\nusing Polypiler.Core.Frontends.JavaScript;\nusing Polypiler.Core.IR;\n")
      .Write("Polypiler.Tests/Optional/JavaScriptOptionalTests.cs", "using static Polypiler.Core.Frontends.JavaScript.Inference.JsTypes;\n")
      .Write("Polypiler.Tests/Collections/Aliased.cs", "using Js = Polypiler.Core.Frontends.JavaScript.JavaScriptFrontend;\n")
      .Write("Polypiler.Tests/Objects/Deep/Nested.cs", "  using   Polypiler.Core.Frontends.JavaScript.Objects ;\n")
      .Write("Polypiler.Tests/Frontends/Python/PythonTests.cs", "using Polypiler.Core.Frontends.JavaScriptish;\nnamespace X { class C { void M() { using var x = new System.IO.MemoryStream(); } } }\n")
      .Write("Polypiler.Tests/Strings/Statement.cs", "class C { void M() { using (var y = new System.IO.MemoryStream()) { } } }\n// using Polypiler.Core.Frontends.JavaScript;\n")
      .Write("Polypiler.Tests/IR/IrTests.cs", "using Polypiler.Core.IR;\n")
      .Write("Polypiler.Tests/Integer/IntegerTests.cs", "using Polypiler.Core.IR;\n")
      .Write("Polypiler.Tests/Backends/Rust/RustTests.cs", "using Polypiler.Core.Backends.Rust;\nusing Polypiler.Core.Frontends.JavaScript;\n")
      .Write("Polypiler.Tests/Backends/Cpp/CppTests.cs", "")
      .Write("Polypiler.Tests/RootTests.cs", "using Polypiler.Core.Frontends.JavaScript;\n")
      .Write("Polypiler.Tests/obj/Generated.cs", "using Polypiler.Core.Frontends.JavaScript;\n")
      .Write("Polypiler.Tests.Acceptance/Rust/RustLayerTests.cs", "using Polypiler.Core.Backends.Rust.Syntax;\n");
    return tree;
  }

  /// <summary>
  /// #3641, the #3448 case: a change of the JavaScript frontend selects every test folder that imports it, in any form, besides its own
  /// folder and every backend folder; a lookalike namespace, a using statement, a comment, a root file and build output do not count.
  /// </summary>
  [Test]
  public void Frontend_SelectsTheFoldersThatImportIt_AndEveryBackendFolder() {
    using var tree = ImportTree();
    var result = Select(tree, "Polypiler.Core.Frontends.JavaScript/Objects/Classes.cs");
    Assert.That(result.Terms, Is.EqualTo(Fqn(
      "Polypiler.Tests.Frontends.JavaScript.", "Polypiler.Tests.Collections.", "Polypiler.Tests.Objects.", "Polypiler.Tests.Optional.",
      "Polypiler.Tests.Backends.", "Polypiler.Tests.Architecture.")));
    Assert.That(() => TestFilter.Parse(result.Filter), Throws.Nothing);
    Assert.That(result.Notices, Is.Empty);
  }

  /// <summary>#3641: the IR selects its own folder and every backend folder, not the many folders that import it.</summary>
  [Test]
  public void Ir_SelectsItsFolder_AndEveryBackendFolder_NotItsImporters() {
    using var tree = ImportTree();
    Assert.That(Select(tree, "Polypiler.Core.IR/Nodes/IrNode.cs").Terms, Is.EqualTo(Fqn("Polypiler.Tests.IR.", "Polypiler.Tests.Backends.", "Polypiler.Tests.Architecture.")));
  }

  /// <summary>
  /// #4303, a train red in <c>be-vbs-in-place.feature</c> after a change of the IR: a frontend and the IR also select the features of
  /// every language, which run what the backends emit; a backend and any other project do not.
  /// </summary>
  [TestCase("Polypiler.Core.IR/BlockValues/IrBlockValues.cs", true)]
  [TestCase("Polypiler.Core.Frontends.JavaScript/Lowering.cs", true)]
  [TestCase("Polypiler.Core.Backends.Rust/RustEmitter.cs", false)]
  [TestCase("Polypiler.Tests/IR/IrTests.cs", false)]
  public void FrontendAndIr_SelectTheLanguageFeatures(string path, bool selected) {
    using var tree = ImportTree();
    tree.Write("tests/features/lang/vbs/be-vbs-in-place.feature", "@Layer.core\nFeature: x\n");
    var result = Select(tree, path);
    Assert.That(result.Terms.Contains("FullyQualifiedName~Polypiler.Tests.Acceptance.Features.Lang."), Is.EqualTo(selected));
    Assert.That(() => TestFilter.Parse(result.Filter), Throws.Nothing);
  }

  /// <summary>#3641: a backend selects its folders and the folders that import it, but not every backend folder.</summary>
  [Test]
  public void Backend_SelectsItsFoldersAndItsImporters_NotEveryBackendFolder() {
    using var tree = ImportTree();
    Assert.That(Select(tree, "Polypiler.Core.Backends.Rust/RustEmitter.cs").Terms,
      Is.EqualTo(new[] { "FullyQualifiedName~Polypiler.Tests.Backends.Rust.", "FullyQualifiedName~Polypiler.Tests.Acceptance.Rust.", "TestCategory=Layer.rust", "FullyQualifiedName~Polypiler.Tests.Architecture." }));
  }

  /// <summary>#3641, boundary: without a backend folder in the unit tests a frontend selects no backend term.</summary>
  [Test]
  public void Frontend_WithoutABackendFolder_SelectsNoBackendTerm() {
    using var tree = new CiTree();
    tree.Write("tooling/ci/layers/core.yaml", FocusedCore)
      .Write("Polypiler.Core.Frontends.Python/Polypiler.Core.Frontends.Python.csproj", "")
      .Write("Polypiler.Tests/Frontends/Python/PythonTests.cs", "");
    Assert.That(Select(tree, "Polypiler.Core.Frontends.Python/Parser.cs").Terms, Is.EqualTo(Fqn("Polypiler.Tests.Frontends.Python.", "Polypiler.Tests.Architecture.")));
  }

  /// <summary>Test design 2 and 5: a path of a layer selects its category when its toolchains are here.</summary>
  [Test]
  public void LayerPath_ToolchainsHere_SelectsTheLayerCategory() {
    using var tree = Tree();
    var result = Select(tree, @"Polypiler.Core.Backends.Rust\Emitter.cs");
    Assert.That(result.Terms, Is.EqualTo(new[] { "FullyQualifiedName~Polypiler.Tests.Backends.Rust.", "TestCategory=Layer.rust", "FullyQualifiedName~Polypiler.Tests.Architecture." }));
    Assert.That(result.Notices, Is.Empty);
  }

  /// <summary>Test design 5: a missing toolchain leaves the layer out, by category, and says so.</summary>
  [Test]
  public void LayerPath_ToolchainMissing_ExcludesTheLayer_WithANotice() {
    using var tree = Tree();
    var asked = new System.Collections.Generic.List<string>();
    var result = Select(tree, null, key => { asked.Add(key); return false; }, "Polypiler.Core.Backends.Rust/Emitter.cs");
    Assert.That(asked, Is.EqualTo(new[] { "rust" }), "dotnet-sdk is never probed, and only the selected layer is");
    Assert.That(result.Terms, Does.Not.Contain("TestCategory=Layer.rust"));
    Assert.That(result.Filter, Does.EndWith(Tail + "&TestCategory!=Layer.rust"));
    Assert.That(result.Notices, Is.EqualTo(new[] { "layer 'rust' skipped: toolchain 'rust' not found here at its pinned version; the push tier runs it" }));
    Assert.That(() => TestFilter.Parse(result.Filter), Throws.Nothing);
  }

  /// <summary>Test design 2: the files of a test project.</summary>
  [TestCase("Polypiler.Tests/Backends/Rust/RustTests.cs", "Polypiler.Tests.Backends.Rust.")]
  [TestCase("Polypiler.Tests/Backends/Rust/Data/table.txt", "Polypiler.Tests.Backends.Rust.Data.")]
  [TestCase("Polypiler.Tests.Acceptance/Infra/Ci/infra-ci-x.feature", "Polypiler.Tests.Acceptance.Infra.Ci.")]
  [TestCase("Polypiler.Tests/ToolingTests.cs", "Polypiler.Tests.ToolingTests")]
  public void TestProjectFile_SelectsItsNamespaceOrClass(string path, string name) {
    using var tree = Tree();
    Assert.That(Select(tree, path).Terms[0], Is.EqualTo("FullyQualifiedName~" + name));
  }

  /// <summary>Test design 4: the project file, build output and the project folder itself select nothing of their own.</summary>
  [TestCase("Polypiler.Tests/Polypiler.Tests.csproj")]
  [TestCase("Polypiler.Tests/bin/Release/net10.0/Polypiler.Tests.dll")]
  [TestCase("Polypiler.Tests/obj/project.assets.json")]
  [TestCase("Polypiler.Tests")]
  [TestCase("README.md")]
  [TestCase("docs/adr/0001-x.md")]
  [TestCase("Polypiler.slnx")]
  [TestCase("Polypiler.Unknown/Thing.cs")]
  public void OtherPath_SelectsTheStructuralTermsOnly(string path) {
    using var tree = Tree();
    var result = Select(tree, path);
    Assert.That((result.Terms, result.Notices), Is.EqualTo((Fqn("Polypiler.Tests.Architecture."), new string[0])));
  }

  /// <summary>Test design 2: a feature file selects the class Reqnroll generates; a deleted one its folder.</summary>
  [TestCase("tests/features/infra/infra-ci-core.feature", "Polypiler.Tests.Acceptance.Features.Infra.CoreCILayerFeature")]
  [TestCase("tests/features/lang/cs/deleted.feature", "Polypiler.Tests.Acceptance.Features.Lang.Cs.")]
  [TestCase("tests/features/top.feature", "Polypiler.Tests.Acceptance.Features.")]
  public void FeatureFile_SelectsItsGeneratedClass(string path, string name) {
    using var tree = Tree();
    Assert.That(Select(tree, path).Terms[0], Is.EqualTo("FullyQualifiedName~" + name));
  }

  /// <summary>Test design 2: a fixture folder selects every test folder of its name, case ignored.</summary>
  [Test]
  public void FixtureFolder_SelectsTheTestFoldersOfItsName() {
    using var tree = Tree();
    var result = Select(tree, "tests/fixtures/kotlin/corpus/Ewa.kt");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Backends.Kotlin.", "Polypiler.Tests.Frontends.Kotlin.", "Polypiler.Tests.Acceptance.Kotlin.", "Polypiler.Tests.Architecture.")));
  }

  [Test]
  public void FixtureFolder_WithoutATestFolder_SelectsNothing_WithANotice() {
    using var tree = Tree();
    var result = Select(tree, "tests/fixtures/runner-ruby/a.rb", "tests/fixtures/golden.changes.md");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Architecture.")));
    Assert.That(result.Notices, Is.EqualTo(new[] { "no test folder is named like the fixtures 'tests/fixtures/runner-ruby'" }));
  }

  /// <summary>Test design 2: a project with no test folder of its own, Polypiler.Core.</summary>
  [Test]
  public void SameNotice_IsGivenOnce() {
    using var tree = Tree();
    var result = Select(tree, "tests/fixtures/runner-ruby/a.rb", "tests/fixtures/runner-ruby/b.rb", "Polypiler.Core/A.cs", "Polypiler.Core/B.cs");
    Assert.That(result.Notices, Has.Count.EqualTo(2));
  }

  [Test]
  public void ProjectWithoutTestFolder_SelectsNothing_WithANotice() {
    using var tree = Tree();
    var result = Select(tree, "Polypiler.Core/Diagnostic.cs");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Architecture.")));
    Assert.That(result.Notices, Is.EqualTo(new[] { "no test folder belongs to the project 'Polypiler.Core'; the push tier and the train run its tests" }));
  }

  /// <summary>Test design 4: many paths of one area give each term once.</summary>
  [Test]
  public void ManyPaths_GiveEachTermOnce() {
    using var tree = Tree();
    var result = Select(tree, "Polypiler.Core.Frontends.Kotlin/A.cs", "Polypiler.Core.Frontends.Kotlin/B.cs", " Polypiler.Core.Frontends.Kotlin/A.cs ", "", "Polypiler.Tests/Architecture/X.cs");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Frontends.Kotlin.", "Polypiler.Tests.Acceptance.Kotlin.", "Polypiler.Tests.Backends.", "Polypiler.Tests.Architecture.")));
  }

  /// <summary>Test design 4: a term below the namespace of another one is left out, wherever it came from.</summary>
  [Test]
  public void TermBelowAnotherNamespace_IsLeftOut() {
    using var tree = Tree();
    var result = Select(tree, "Polypiler.Tests/Architecture/Rules/X.cs", "Polypiler.Tests/Backends/Rust/Data/x.txt", "Polypiler.Tests/Backends/Rust/RustTests.cs");
    Assert.That(result.Terms, Is.EqualTo(Fqn("Polypiler.Tests.Backends.Rust.", "Polypiler.Tests.Architecture.")));
  }

  /// <summary>Test design 4: no changed path at all.</summary>
  [Test]
  public void NoChangedPath_SelectsTheStructuralTerms_WithANotice() {
    using var tree = Tree();
    var result = Select(tree, "", "  ");
    Assert.That((result.Filter, result.Notices), Is.EqualTo(("(FullyQualifiedName~Polypiler.Tests.Architecture.)" + Tail, new[] { "no changed paths: the structural tests only" })));
  }

  [Test]
  public void NoTermAtAll_SelectsNoTest() {
    using var tree = new CiTree();
    var result = FocusSelection.Select(tree.Root, [], CiLayer.LoadAll(tree.Root).Layers, null, _ => true);
    Assert.That(result.Filter, Is.EqualTo("FullyQualifiedName=none" + Tail));
    Assert.That(TestFilter.Parse(result.Filter).Selects([]), Is.False);
  }

  /// <summary>Test design 3: the core layer as its push-tier job runs it, without the other layers and without a probe.</summary>
  [Test]
  public void CoreLayer_RestrictsToItsTests_AndProbesNothing() {
    using var tree = Tree();
    var result = Select(tree, FocusSelection.CoreLayer, _ => throw new AssertionException("probed"), "Polypiler.Core.Backends.Rust/Emitter.cs");
    Assert.That(result.Filter, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Backends.Rust.|FullyQualifiedName~Polypiler.Tests.Architecture.)&(TestCategory!~Layer.|TestCategory=Layer.core)" + Tail));
    Assert.That(() => TestFilter.Parse(result.Filter), Throws.Nothing);
  }

  [Test]
  public void OtherLayer_RestrictsToItsCategory_WithoutTheStructuralTerms() {
    using var tree = Tree();
    var result = Select(tree, "rust", _ => throw new AssertionException("probed"), "Polypiler.Core.Backends.Rust/Emitter.cs");
    Assert.That(result.Filter, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Backends.Rust.)&TestCategory=Layer.rust" + Tail));
  }

  [Test]
  public void NoAcceptanceProject_SelectsTheUnitTestsOnly() {
    using var tree = Tree();
    Directory.Delete(Path.Combine(tree.Root, "Polypiler.Tests.Acceptance"), true);
    Assert.That(Select(tree, "Polypiler.Core.Frontends.Kotlin/A.cs").Terms, Is.EqualTo(Fqn("Polypiler.Tests.Frontends.Kotlin.", "Polypiler.Tests.Backends.", "Polypiler.Tests.Architecture.")));
  }

  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => FocusSelection.Select(null!, [], [], null, _ => true), Throws.ArgumentNullException);
    Assert.That(() => FocusSelection.Select(".", null!, [], null, _ => true), Throws.ArgumentNullException);
    Assert.That(() => FocusSelection.Select(".", [], null!, null, _ => true), Throws.ArgumentNullException);
    Assert.That(() => FocusSelection.Select(".", [], [], null, null!), Throws.ArgumentNullException);
    Assert.That(() => FocusSelection.FeatureClass(null!), Throws.ArgumentNullException);
  }

  /// <summary>The class names Reqnroll generated for real titles of the repository: each separator and dropped character.</summary>
  [TestCase("Core CI layer", "CoreCILayerFeature")]
  [TestCase("File-level licence audit of the NCNN adapter's native inputs", "File_LevelLicenceAuditOfTheNCNNAdaptersNativeInputsFeature")]
  [TestCase("Schema and validator for spec/binary/", "SchemaAndValidatorForSpecBinaryFeature")]
  [TestCase(".NET decimal", "_NETDecimalFeature")]
  [TestCase("Emit MS-DOS 6.22 scalar Batch", "EmitMS_DOS6_22ScalarBatchFeature")]
  [TestCase("PowerBASIC 3.5 programs translate to C#", "PowerBASIC3_5ProgramsTranslateToCFeature")]
  [TestCase("Rust frontend: String, &str and char", "RustFrontendStringStrAndCharFeature")]
  [TestCase("MOS 6502 instruction semantics (core set)", "MOS6502InstructionSemanticsCoreSetFeature")]
  [TestCase("snake_case title", "Snake_caseTitleFeature")]
  [TestCase("", "Feature")]
  public void FeatureClass_IsTheClassReqnrollGenerates(string title, string expected)
    => Assert.That(FocusSelection.FeatureClass(title), Is.EqualTo(expected));

  /// <summary>
  /// The structural terms of the repository's core layer name what exists: a folder of a test project
  /// for a term that ends with a dot, a file for a class, a feature file for a generated feature class.
  /// A rename that leaves a term behind fails here instead of silently selecting nothing.
  /// </summary>
  [Test]
  public void RepositoryCoreFocusTerms_NameExistingTests() {
    var root = PrototypeFixture.RepositoryRoot;
    var core = CiLayer.LoadAll(root).Layers.Single(layer => layer.Name == FocusSelection.CoreLayer);
    var features = Directory.GetFiles(Path.Combine(root, "tests", "features"), "*.feature", SearchOption.AllDirectories)
      .Select(file => FocusSelection.Select(root, [Path.GetRelativePath(root, file)], [], null, _ => true).Terms.Single())
      .ToHashSet(StringComparer.Ordinal);
    Assert.That(core.Focus, Is.Not.Empty);
    foreach (var term in core.Focus) {
      Assert.That(term, Does.StartWith("FullyQualifiedName~"));
      var name = term["FullyQualifiedName~".Length..];
      if (name.Contains(".Features.", StringComparison.Ordinal)) {
        Assert.That(features, Does.Contain(term), term);
        continue;
      }

      var project = name.StartsWith(FocusSelection.AcceptanceProject + ".", StringComparison.Ordinal) ? FocusSelection.AcceptanceProject : FocusSelection.UnitProject;
      var relative = name[(project.Length + 1)..].TrimEnd('.').Replace('.', Path.DirectorySeparatorChar);
      var exists = name.EndsWith('.') ? Directory.Exists(Path.Combine(root, project, relative)) : File.Exists(Path.Combine(root, project, relative + ".cs"));
      Assert.That(exists, Is.True, term);
    }
  }

}
