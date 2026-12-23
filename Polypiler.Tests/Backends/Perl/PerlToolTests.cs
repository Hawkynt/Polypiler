using System.IO;
using NUnit.Framework;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>The perl the Perl backend's unit tests run is found on PATH, and its absence fails them.</summary>
[TestFixture]
public sealed class PerlToolTests {

  private string _directory = "";

  [SetUp]
  public void CreateDirectories() => this._directory = Directory.CreateTempSubdirectory("polypiler-perl-tool-").FullName;

  [TearDown]
  public void DeleteDirectories() => Directory.Delete(this._directory, true);

  private string Folder(string name, string? perl = null) {
    var folder = Directory.CreateDirectory(Path.Combine(this._directory, name)).FullName;
    if (perl is not null)
      File.WriteAllText(Path.Combine(folder, perl), "");
    return folder;
  }

  [Test]
  public void Find_TakesTheFirstDirectoryThatHoldsPerl() {
    var empty = this.Folder("empty");
    var first = this.Folder("first", "perl");
    var second = this.Folder("second", "perl");
    var path = string.Join(Path.PathSeparator, empty, "", first, second);
    Assert.That(PerlTool.Find(path, false), Is.EqualTo(Path.Combine(first, "perl")));
  }

  [Test]
  public void Find_TakesPerlInTheLastDirectory() {
    var last = this.Folder("last", "perl");
    Assert.That(PerlTool.Find(this.Folder("none") + Path.PathSeparator + last, false), Is.EqualTo(Path.Combine(last, "perl")));
  }

  [Test]
  public void Find_OnWindows_LooksForPerlExe() {
    var plain = this.Folder("plain", "perl");
    var windows = this.Folder("windows", "perl.exe");
    Assert.That(PerlTool.Find(plain + Path.PathSeparator + windows, true), Is.EqualTo(Path.Combine(windows, "perl.exe")));
  }

  [TestCase(null)]
  [TestCase("")]
  public void Find_WithoutAPath_FindsNothing(string? path)
    => Assert.That(PerlTool.Find(path, false), Is.Null);

  [Test]
  public void Find_WithoutPerl_FindsNothing()
    => Assert.That(PerlTool.Find(this.Folder("none"), false), Is.Null);

  [Test]
  public void Require_WithoutPerl_FailsAndNamesPath() {
    var failure = Assert.Throws<AssertionException>(() => PerlTool.Require(null))!;
    Assert.That(failure.Message, Does.Contain("no perl on PATH"));
  }

  [Test]
  public void Require_WithPerl_IsThatPerl()
    => Assert.That(PerlTool.Require("/opt/perl/bin/perl"), Is.EqualTo("/opt/perl/bin/perl"));

  [Test]
  public void Executable_IsAPerlOnThisMachine()
    => Assert.That(File.Exists(PerlTool.Executable), Is.True);

}
