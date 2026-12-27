using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Commands;

namespace Polypiler.Tests.Catalog.Model;

/// <summary><c>polypiler-tooling catalog check</c> (#291).</summary>
[TestFixture]
public sealed class CheckVerbTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private static (int Code, string Output, string Error) Run(Func<string?> locate, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var code = new CheckVerb(_root, locate).Run(args, output, error);
    return (code, output.ToString(), error.ToString());
  }

  private static (int Code, string Output, string Error) Run(params string[] args) => Run(() => null, args);

  [Test]
  public void TheGoodCatalogue_Passes() {
    var (code, output, error) = Run("--catalog", "tests/fixtures/catalog/model/good");
    Assert.That((code, error), Is.EqualTo((0, "")));
    Assert.That(output, Does.StartWith("3 entries checked in ").And.Contain(Path.Combine("catalog", "model", "good")));
  }

  [Test]
  public void OneEntry_IsSingular() {
    using var shorter = new TempCatalog().Edit(root => {
      root["entries"]!.AsArray().RemoveAt(0);
      root["entries"]!.AsArray().RemoveAt(1);
    });
    Assert.That(Run("--catalog", shorter.Directory).Output, Does.StartWith("1 entry checked"));
  }

  [Test]
  public void AProblem_IsPLY0900WithExitCode1() {
    var (code, _, error) = Run("--catalog", "tests/fixtures/catalog/model/reference-not-blocked");
    Assert.That(code, Is.EqualTo(1));
    Assert.That(error, Does.Contain("PLY0900: catalogue entry 'checksum.adler32' violates rule 'use-requires-blocked'"));
  }

  [Test]
  public void AProblemWithoutAnEntry_NamesTheCatalogue() {
    var (code, _, error) = Run("--catalog", "tests/fixtures/catalog/model/schema-2");
    Assert.That(code, Is.EqualTo(1));
    Assert.That(error, Does.Contain($"PLY0900: catalogue '{Path.Combine(_root, "tests", "fixtures", "catalog", "model", "schema-2")}' violates rule 'index-format'"));
  }

  [Test]
  public void WithoutCatalog_TheLocatorDecides() {
    Assert.That(Run(() => Path.Combine(_root, "tests", "fixtures", "catalog", "model", "good")).Code, Is.Zero);
    var (code, _, error) = Run(() => null);
    Assert.That((code, error.Contains("no catalogue found", StringComparison.Ordinal)), Is.EqualTo((Program.UsageError, true)));
  }

  [TestCase(new[] { "--frobnicate" }, "unknown option '--frobnicate'")]
  [TestCase(new[] { "--catalog" }, "option '--catalog' requires a value")]
  [TestCase(new[] { "--catalog", "a", "--catalog", "b" }, "option '--catalog' is given more than once")]
  public void Usage(string[] args, string message) {
    var (code, _, error) = Run(args);
    Assert.That((code, error.Contains(message, StringComparison.Ordinal)), Is.EqualTo((Program.UsageError, true)), error);
  }

  [Test]
  public void AnUnreadablePolicy_IsReported() {
    var tree = Directory.CreateTempSubdirectory("polypiler-policy-").FullName;
    try {
      Directory.CreateDirectory(Path.Combine(tree, "tooling", "licensing"));
      File.WriteAllText(Path.Combine(tree, "tooling", "licensing", "policy.yaml"), "schema: [");
      Directory.CreateDirectory(Path.Combine(tree, "cat"));
      using var output = new StringWriter();
      using var error = new StringWriter();
      var code = new CheckVerb(tree, () => null).Run(["--catalog", "cat"], output, error);
      Assert.That(code, Is.EqualTo(1));
      Assert.That(error.ToString(), Does.Contain("not YAML"));

      var bare = Directory.CreateTempSubdirectory("polypiler-bare-").FullName;
      try {
        using var none = new StringWriter();
        Assert.That(new CheckVerb(bare, () => null).Run(["--catalog", "/"], output, none), Is.EqualTo(1));
      } finally {
        Directory.Delete(bare, true);
      }
    } finally {
      Directory.Delete(tree, true);
    }
  }

  [Test]
  public void TheCatalogCommand_DispatchesCheck() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(new CatalogCommand(_root).Run(["check", "--catalog", "tests/fixtures/catalog/model/good"], output, error), Is.Zero);
    Assert.That(new CatalogCommand(_root).Run([], output, error), Is.EqualTo(Program.UsageError));
    Assert.That(error.ToString(), Does.Contain("catalog needs 'audit-adapter', 'build', 'check', 'import' or 'list'"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var verb = new CheckVerb();
    Assert.That(() => verb.Run(null!, TextWriter.Null, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => verb.Run([], null!, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => verb.Run([], TextWriter.Null, null!), Throws.ArgumentNullException);
  }

}
