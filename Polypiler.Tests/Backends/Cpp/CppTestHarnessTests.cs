using System;
using System.IO;
using NUnit.Framework;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The clean-up of a C++ test has no say in its result (#4651): the folders held here are held by the operating system.</summary>
[TestFixture]
public sealed class CppTestHarnessTests {

  private string _parent = "";
  private string _folder = "";

  [SetUp]
  public void CreateFolder() {
    this._parent = Directory.CreateTempSubdirectory("polypiler-cpp-harness-").FullName;
    this._folder = Path.Combine(this._parent, "test");
    Directory.CreateDirectory(Path.Combine(this._folder, "src"));
    File.WriteAllText(Path.Combine(this._folder, "runner.exe"), "program");
    File.WriteAllText(Path.Combine(this._folder, "src", "driver.cpp"), "int main() {}");
  }

  [TearDown]
  public void DeleteParent() => Directory.Delete(this._parent, true);

  /// <summary>Keeps the folder from being deleted: by an open file on Windows, by the permission of its parent elsewhere.</summary>
  private IDisposable Hold() => OperatingSystem.IsWindows()
    ? new FileStream(Path.Combine(this._folder, "runner.exe"), FileMode.Open, FileAccess.Read, FileShare.None)
    : new LockedFolder(this._parent);

  private sealed class LockedFolder : IDisposable {

    private readonly string _path;

    public LockedFolder(string path) {
      this._path = path;
      this.Allow(UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    public void Dispose() => this.Allow(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    private void Allow(UnixFileMode mode) {
      if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(this._path, mode);
    }

  }

  [Test]
  public void AFolder_IsDeletedWithEverythingInIt() {
    var log = new StringWriter();
    DeleteFolder(this._folder, log);
    Assert.That((Directory.Exists(this._folder), log.ToString()), Is.EqualTo((false, "")));
  }

  [Test]
  public void AFolderThatWasNeverMade_IsNoError() {
    var log = new StringWriter();
    Assert.That(() => DeleteFolder(Path.Combine(this._parent, "never"), log), Throws.Nothing);
    Assert.That(log.ToString(), Is.Empty);
  }

  [Test]
  public void AFolderThatStaysHeld_IsNamedAndFailsNothing() {
    var log = new StringWriter();
    using (this.Hold())
      Assert.That(() => DeleteFolder(this._folder, log), Throws.Nothing);

    Assert.That(Directory.Exists(this._folder), Is.True, "the folder was not held");
    Assert.That(log.ToString(), Does.Contain(this._folder));
  }

  [Test]
  public void TheExceptionOfAFailedTest_IsKept() {
    using (this.Hold())
      Assert.That(this.FailAndCleanUp, Throws.InvalidOperationException.With.Message.EqualTo("the program printed 41"));
  }

  private void FailAndCleanUp() {
    try {
      throw new InvalidOperationException("the program printed 41");
    } finally {
      DeleteFolder(this._folder);
    }
  }

}
