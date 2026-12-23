using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Integrity;

namespace Polypiler.Tests.Tooling.Integrity;

/// <summary>
/// <see cref="GoldenLock"/>, <see cref="ProvenanceMarker"/> and <see cref="GoldenCoverage"/>: the
/// lock file's canonical form and every malformed one, the markers, and which files are golden (test design
/// 4 and 5).
/// </summary>
[TestFixture]
public sealed class GoldenLockTests {

  private const string Hash = "0000000000000000000000000000000000000000000000000000000000000000";

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-golden-lock-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  [Test]
  public void Text_ParsesBack_AndTheLockIsSorted() {
    var entry = GoldenLockEntry.For("tests/fixtures/a", [1, 2, 3]);
    Assert.That(GoldenLock.Text(entry), Is.EqualTo("039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81 3\n"));
    Assert.That(GoldenLock.Parse("tests/fixtures/a", GoldenLock.Text(entry)), Is.EqualTo(entry));
    Assert.That(GoldenLock.PathOf("tests/fixtures/a"), Is.EqualTo("tests/fixtures/golden.lock/tests/fixtures/a.sha256"));
    var lockFile = new GoldenLock([new("b", Hash, 2), entry]);
    Assert.That(lockFile.Entries.Select(item => item.Path), Is.EqualTo(new[] { "b", "tests/fixtures/a" }));
    Assert.That(lockFile.Find("b")!.Bytes, Is.EqualTo(2));
    Assert.That(lockFile.Find("c"), Is.Null);
  }

  [TestCase(Hash + " 0\n", 0L)]
  [TestCase(Hash + " 9223372036854775807\n", long.MaxValue)]
  public void Parse_TakesEveryLength(string text, long bytes) => Assert.That(GoldenLock.Parse("g", text).Bytes, Is.EqualTo(bytes));

  [TestCase("")]
  [TestCase(Hash + " 1")]
  [TestCase(Hash + " 1\r\n")]
  [TestCase(Hash + " 1\n\n")]
  [TestCase(Hash + "  1\n")]
  [TestCase(Hash + " -1\n")]
  [TestCase(Hash + " 01\n")]
  [TestCase(Hash + " 1.5\n")]
  [TestCase(Hash + " 9223372036854775808\n")]
  [TestCase(Hash + " 12345678901234567890\n")]
  [TestCase("AB 1\n")]
  [TestCase("0000000000000000000000000000000000000000000000000000000000000000A 1\n")]
  [TestCase("{\"schema\":1,\"files\":[]}\n")]
  public void Parse_RefusesAMalformedLockFile(string text)
    => Assert.That(Assert.Throws<IntegrityException>(() => GoldenLock.Parse("tests/fixtures/g", text))!.Diagnostics.Single().Message,
      Is.EqualTo("golden file 'tests/fixtures/golden.lock/tests/fixtures/g.sha256' was modified: not a valid golden lock file: not '<sha256> <bytes>' and a line break"));

  [Test]
  public void Load_WithoutTheFolder_IsEmpty() => Assert.That(GoldenLock.Load(this._root).Entries, Is.Empty);

  [Test]
  public void Load_ReadsEveryLockFile_Sorted() {
    new GoldenTree(this._root).Write(GoldenLock.PathOf("tests/fixtures/b/golden/x"), Hash + " 2\n").Write(GoldenLock.PathOf("tests/fixtures/a.vectors.json"), Hash + " 1\n");
    Assert.That(GoldenLock.Load(this._root).Entries, Is.EqualTo(new GoldenLockEntry[] { new("tests/fixtures/a.vectors.json", Hash, 1), new("tests/fixtures/b/golden/x", Hash, 2) }));
  }

  [Test]
  public void Load_NamesEveryBadFile() {
    new GoldenTree(this._root).Write(GoldenLock.PathOf("tests/fixtures/good"), Hash + " 2\n")
      .Write(GoldenLock.PathOf("tests/fixtures/bad"), "x")
      .Write(GoldenLock.Folder + "/tests/fixtures/stray.txt", Hash + " 1\n")
      .Write(GoldenLock.Folder + "/" + GoldenLock.Extension, Hash + " 1\n");
    var exception = Assert.Throws<IntegrityException>(() => GoldenLock.Load(this._root))!;
    Assert.That(exception.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] {
      "golden file 'tests/fixtures/golden.lock/.sha256' was modified: not a valid golden lock file: not named '<golden file>.sha256'",
      "golden file 'tests/fixtures/golden.lock/tests/fixtures/bad.sha256' was modified: not a valid golden lock file: not '<sha256> <bytes>' and a line break",
      "golden file 'tests/fixtures/golden.lock/tests/fixtures/stray.txt' was modified: not a valid golden lock file: not named '<golden file>.sha256'"
    }));
  }

  [Test]
  public void Load_OfAnUnreadableFile_SaysWhy() {
    var tree = new GoldenTree(this._root).Write(GoldenLock.PathOf("tests/fixtures/held"), Hash + " 1\n");
    var held = tree.Resolve(GoldenLock.PathOf("tests/fixtures/held"));
    using var holder = OperatingSystem.IsWindows() ? new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
    if (!OperatingSystem.IsWindows())
      File.SetUnixFileMode(held, UnixFileMode.None);
    try {
      if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
        Assert.Ignore("root reads a file of any mode");
      var exception = Assert.Throws<IntegrityException>(() => GoldenLock.Load(this._root))!;
      Assert.That(exception.Diagnostics.Single().Message, Does.StartWith("golden file 'tests/fixtures/golden.lock/tests/fixtures/held.sha256' was modified: not a valid golden lock file: cannot be read: "));
    } finally {
      if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(held, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
  }

  [Test]
  public void Write_ChangesOnlyTheNamedLockFiles_AndRemovesFoldersItEmpties() {
    var tree = new GoldenTree(this._root);
    GoldenLock.Write(this._root, new Dictionary<string, GoldenLockEntry?> { ["tests/fixtures/a"] = new("tests/fixtures/a", Hash, 1), ["tests/fixtures/x/y/b"] = new("tests/fixtures/x/y/b", Hash, 2), ["tests/fixtures/c"] = new("tests/fixtures/c", Hash, 3) });
    GoldenLock.Write(this._root, new Dictionary<string, GoldenLockEntry?> { ["tests/fixtures/a"] = new("tests/fixtures/a", Hash, 10), ["tests/fixtures/x/y/b"] = null, ["tests/fixtures/gone"] = null });
    Assert.That(GoldenLock.Load(this._root).Entries.Select(entry => (entry.Path, entry.Bytes)), Is.EqualTo(new[] { ("tests/fixtures/a", 10L), ("tests/fixtures/c", 3L) }));
    Assert.That(Directory.Exists(tree.Resolve(GoldenLock.Folder + "/tests/fixtures/x")), Is.False);
    Assert.That(Directory.Exists(tree.Resolve(GoldenLock.Folder + "/tests/fixtures")), Is.True);
    GoldenLock.Write(this._root, new Dictionary<string, GoldenLockEntry?> { ["tests/fixtures/a"] = null, ["tests/fixtures/c"] = null });
    Assert.That((GoldenLock.Load(this._root).Entries.Count, Directory.Exists(tree.Resolve(GoldenLock.Folder))), Is.EqualTo((0, true)));
  }

  [Test]
  public void Marker_CoversItsFolderButWhatItExcludes() {
    var marker = ProvenanceMarker.Parse("""
      {"schema":1,"provenance":{"kind":"reference-run","source":"node","detail":"d","generatedBy":"node"},"exclude":["**/*.types.txt"]}
      """, "tests/fixtures/r/golden.provenance.json");
    Assert.That((marker.Path, marker.Folder, marker.Problems.Length, marker.Provenance!.Source), Is.EqualTo(("tests/fixtures/r/golden.provenance.json", "tests/fixtures/r", 0, "node")));
    Assert.That(marker.Exclude.Select(pattern => pattern.Text), Is.EqualTo(new[] { "**/*.types.txt" }));
    Assert.That(marker.Covers("tests/fixtures/r/a.txt"), Is.True);
    Assert.That(marker.Covers("tests/fixtures/r/x/a.txt"), Is.True);
    Assert.That(marker.Covers("tests/fixtures/r/x/a.types.txt"), Is.False);
    Assert.That(marker.Covers("tests/fixtures/rr/a.txt"), Is.False);
    Assert.That(ProvenanceMarker.Parse("{\"schema\":1,\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "golden.provenance.json").Folder, Is.Empty);
  }

  [TestCase("{", "not JSON: ")]
  [TestCase("1", "a provenance marker must be a JSON object")]
  [TestCase("{\"schema\":1}", "no provenance")]
  [TestCase("{\"schema\":1,\"provenance\":{\"kind\":\"guess\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "provenance kind 'guess' is unknown")]
  [TestCase("{\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "'schema' must be 1")]
  [TestCase("{\"schema\":1,\"x\":1,\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "unknown property 'x'")]
  [TestCase("{\"schema\":1,\"exclude\":\"*\",\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "'exclude' must be an array of non-empty patterns")]
  [TestCase("{\"schema\":1,\"exclude\":[\"\"],\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "'exclude' must be an array of non-empty patterns")]
  [TestCase("{\"schema\":1,\"exclude\":[1],\"provenance\":{\"kind\":\"published\",\"source\":\"s\",\"detail\":\"d\",\"generatedBy\":\"hand\"}}", "'exclude' must be an array of non-empty patterns")]
  public void Marker_Malformed_HasNoProvenance(string text, string reason) {
    var marker = ProvenanceMarker.Parse(text, "tests/fixtures/golden.provenance.json");
    Assert.That(marker.Provenance, Is.Null);
    Assert.That(marker.Problems, Has.Some.StartsWith(reason));
  }

  [Test]
  public void Marker_ThatCannotBeRead_HasTheReason()
    => Assert.That(ProvenanceMarker.Load(this._root, "tests/fixtures/golden.provenance.json").Problems.Single(), Does.StartWith("cannot be read: "));

  [Test]
  public void Coverage_ByName_ByFolder_ByMarker_AndNotOtherwise() {
    var tree = new GoldenTree(this._root);
    tree.Write("tests/fixtures/x/input.txt", "x")
      .Write("tests/fixtures/x/a.vectors.json", "{}")
      .Write("tests/fixtures/x/golden/out.bin", "o")
      .Write("tests/fixtures/x/golden/deeper/out.bin", "o")
      .Write(GoldenLock.PathOf("tests/fixtures/x/golden/out.bin"), Hash + " 1\n")
      .Write("tests/fixtures/golden.changes.md", "")
      .Write("tests/fixtures/golden.changes/1-x.md", "")
      .Write("tests/fixtures/x/.git/HEAD", "ref")
      .Write("tests/vectors/f/golden.provenance.json", "{\"schema\":1,\"provenance\":{\"kind\":\"reference-run\",\"source\":\"mpfr\",\"detail\":\"d\",\"generatedBy\":\"mpfr\"},\"exclude\":[\"*.log\"]}")
      .Write("tests/vectors/f/sin.txt", "s")
      .Write("tests/vectors/f/run.log", "l")
      .Write("tests/vectors/f/inner/golden.provenance.json", "{")
      .Write("tests/vectors/f/inner/x.txt", "x")
      .Write("tests/vectors/loose.txt", "l")
      .Write("docs/golden/out.bin", "o");
    var coverage = GoldenCoverage.Of(this._root);
    Assert.That(coverage.Files, Is.EqualTo(new[] {
      "tests/fixtures/x/a.vectors.json", "tests/fixtures/x/golden/deeper/out.bin", "tests/fixtures/x/golden/out.bin",
      "tests/vectors/f/golden.provenance.json", "tests/vectors/f/inner/golden.provenance.json", "tests/vectors/f/inner/x.txt", "tests/vectors/f/sin.txt"
    }));
    Assert.That(coverage.Markers.Select(marker => marker.Path), Is.EqualTo(new[] { "tests/vectors/f/golden.provenance.json", "tests/vectors/f/inner/golden.provenance.json" }));
    Assert.That(coverage.MarkerOf("tests/vectors/f/inner/x.txt")!.Path, Is.EqualTo("tests/vectors/f/inner/golden.provenance.json"));
    Assert.That(coverage.MarkerOf("tests/vectors/f/sin.txt")!.Path, Is.EqualTo("tests/vectors/f/golden.provenance.json"));
    Assert.That(coverage.Covers("tests/vectors/f/deleted.txt"), Is.True);
    Assert.That(coverage.Covers("tests/fixtures/x/input.txt"), Is.False);
    Assert.That(coverage.Covers(GoldenLock.PathOf("tests/fixtures/x/golden/out.bin")), Is.False);
    Assert.That(coverage.Covers("Polypiler.Core.IR/Module.cs"), Is.False);
  }

  [Test]
  public void Coverage_OfATreeWithoutTestFolders_IsEmpty()
    => Assert.That((GoldenCoverage.Of(this._root).Files.Count, GoldenCoverage.Of(this._root).Markers.Count), Is.EqualTo((0, 0)));

}
