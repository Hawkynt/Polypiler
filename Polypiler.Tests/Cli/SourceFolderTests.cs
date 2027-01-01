using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Cli;

/// <summary>What <c>translate</c> takes a folder for (#4569): its source files, without what a build put there.</summary>
[TestFixture]
public sealed class SourceFolderTests {

  private string _root = "";

  [SetUp]
  public void CreateRoot() {
    this._root = Directory.CreateTempSubdirectory("polypiler-source-folder-").FullName;
    Directory.CreateDirectory(this.At("p"));
  }

  [TearDown]
  public void DeleteRoot() => Directory.Delete(this._root, true);

  private string At(string path) => Path.Combine(this._root, path);

  private void Touch(params string[] paths) {
    foreach (var path in paths) {
      Directory.CreateDirectory(Path.GetDirectoryName(this.At(path))!);
      File.WriteAllText(this.At(path), path);
    }
  }

  private string[] Files(params string[] excluded)
    => [.. SourceFolder.Files(this.At("p"), [".cs"], excluded, this.At("p/out") + Path.DirectorySeparatorChar).Select(file => Path.GetRelativePath(this.At("p"), file).Replace('\\', '/')).Order(StringComparer.Ordinal)];

  [Test]
  public void SourcesAreFoundAtAnyDepth_WithoutTheFoldersOfABuild() {
    this.Touch("p/A.cs", "p/x/y/B.CS", "p/readme.txt", "p/A.cs.bak", "p/bin/C.cs", "p/x/obj/D.cs", "p/node_modules/E.cs", "p/.git/F.cs", "p/.G.cs", "p/out/H.cs", "p/x/out/I.cs", "p/binary/J.cs");
    Assert.That(this.Files(), Is.EqualTo(new[] { "A.cs", "binary/J.cs", "x/out/I.cs", "x/y/B.CS" }));
  }

  [Test]
  public void ExcludedFilesAndFolders_AreLeftOut() {
    this.Touch("p/A.cs", "p/ATests.cs", "p/x/BTests.cs", "p/x/B.cs", "p/y/C.cs");
    Assert.That(this.Files("*Tests.cs", "/y"), Is.EqualTo(new[] { "A.cs", "x/B.cs" }));
  }

  [TestCase("Tests", "Tests", true)]
  [TestCase("Tests", "a/Tests", true)]
  [TestCase("Tests/", "a/Tests", true)]
  [TestCase("Tests", "a/MyTests", false)]
  [TestCase("*.g.cs", "a/b/X.g.cs", true)]
  [TestCase("*.g.cs", "Xg.cs", false)]
  [TestCase("a/*.cs", "a/X.cs", true)]
  [TestCase("a/*.cs", "a/b/X.cs", false)]
  [TestCase("a/*.cs", "b/a/X.cs", false)]
  [TestCase("/X.cs", "X.cs", true)]
  [TestCase("/X.cs", "a/X.cs", false)]
  [TestCase("a/**/X.cs", "a/X.cs", true)]
  [TestCase("a/**/X.cs", "a/b/c/X.cs", true)]
  [TestCase("**/b/X.cs", "a/b/X.cs", true)]
  [TestCase("a/**", "a/b/X.cs", true)]
  [TestCase("a/**", "ab/X.cs", false)]
  [TestCase("X?.cs", "X1.cs", true)]
  [TestCase("X?.cs", "X.cs", false)]
  [TestCase("a+(b).cs", "a+(b).cs", true)]
  public void AGlob_MatchesANameOrAPath(string glob, string path, bool expected) => Assert.That(SourceFolder.Matches(glob, path), Is.EqualTo(expected));

  /// <summary>A link that leads out is not followed; one that stays inside is the file it leads to, once.</summary>
  [Test, Platform(Exclude = "Win")]
  public void Links_AreFollowedOnlyWithinTheFolder() {
    this.Touch("p/A.cs", "p/b.txt", "secret/S.cs", "pp/T.cs");
    File.CreateSymbolicLink(this.At("p/Out.cs"), this.At("secret/S.cs"));
    File.CreateSymbolicLink(this.At("p/Beside.cs"), "../pp/T.cs");
    File.CreateSymbolicLink(this.At("p/Again.cs"), "A.cs");
    File.CreateSymbolicLink(this.At("p/Text.cs"), "b.txt");
    File.CreateSymbolicLink(this.At("p/Text2.cs"), "Text.cs");
    File.CreateSymbolicLink(this.At("p/Circle.cs"), "Circle.cs");
    Directory.CreateSymbolicLink(this.At("p/folder"), this.At("secret"));
    Directory.CreateSymbolicLink(this.At("p/up"), "..");
    File.CreateSymbolicLink(this.At("p/Through.cs"), "folder/S.cs");
    Assert.That(this.Files(), Is.EqualTo(new[] { "A.cs", "Circle.cs", "Text.cs" }));
  }

  /// <summary>The folder itself may be a link: its files are in it.</summary>
  [Test, Platform(Exclude = "Win")]
  public void ALinkedFolder_IsRead() {
    this.Touch("p/A.cs");
    File.CreateSymbolicLink(this.At("p/B.cs"), "A.cs");
    Directory.CreateSymbolicLink(this.At("q"), this.At("p"));
    Assert.That(SourceFolder.Files(this.At("q"), [".cs"], [], this.At("out")).Select(file => Path.GetRelativePath(this._root, file)), Is.EqualTo(new[] { "q/A.cs" }));
  }

}
