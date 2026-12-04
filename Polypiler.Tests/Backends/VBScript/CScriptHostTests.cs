using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// The one starter of every cscript run in the tests (#1801): each run names its locale, and under Wine
/// each locale has a prefix of its own, so runs in two locales never change each other's number text.
/// </summary>
[TestFixture]
public sealed class CScriptHostTests {

  [Test]
  public void AWineRun_NamesItsLocaleAndThePrefixOfThatLocale() {
    var start = CScriptHost.Configure("s.vbs", "de_DE.UTF-8", windows: false);
    Assert.Multiple(() => {
      Assert.That(start.FileName, Is.EqualTo("wine"));
      Assert.That(start.Arguments, Is.EqualTo("cscript //Nologo \"s.vbs\""));
      Assert.That(start.Environment["LC_ALL"], Is.EqualTo("de_DE.UTF-8"));
      Assert.That(start.Environment["WINEPREFIX"], Is.EqualTo(CScriptHost.PrefixOf("de_DE.UTF-8")));
      Assert.That(start.Environment["WINEDEBUG"], Is.EqualTo("-all"));
      Assert.That(start.Environment["WINEDLLOVERRIDES"], Is.EqualTo("winedbg.exe=d"));
      Assert.That(start.RedirectStandardOutput && start.RedirectStandardError && !start.UseShellExecute, Is.True);
    });
  }

  [Test]
  public void AWindowsRun_IsCScriptAsItIs() {
    var start = CScriptHost.Configure("s.vbs", CScriptHost.DefaultLocale, windows: true);
    Assert.Multiple(() => {
      Assert.That(start.FileName, Is.EqualTo("cscript.exe"));
      Assert.That(start.Arguments, Is.EqualTo("//Nologo \"s.vbs\""));
      Assert.That(start.Environment.ContainsKey("WINEPREFIX"), Is.False);
      Assert.That(start.Environment.ContainsKey("WINEDLLOVERRIDES"), Is.False);
    });
  }

  [Test]
  public void EveryLocale_HasAPrefixOfItsOwn_UnderTheTemporaryFolder() {
    var english = CScriptHost.PrefixOf("en_US.UTF-8");
    var german = CScriptHost.PrefixOf("de_DE.UTF-8");
    Assert.Multiple(() => {
      Assert.That(english, Is.Not.EqualTo(german));
      Assert.That(english, Is.EqualTo(CScriptHost.PrefixOf("en_US.UTF-8")));
      Assert.That(english, Does.StartWith(Path.GetTempPath()));
      Assert.That(Path.GetFileName(english), Is.EqualTo("en_US-UTF-8"));
      Assert.That(Path.GetFileName(CScriptHost.PrefixOf("x/../y")), Is.EqualTo("x----y"));
    });
  }

  [TestCase("")]
  [TestCase(" ")]
  public void ABlankLocale_IsRefused(string locale)
    => Assert.That(() => CScriptHost.PrefixOf(locale), Throws.InstanceOf<ArgumentException>());

  [TestCase("wine: Unhandled page fault on execute access", "Wine crashed and its debugger held the run")]
  [TestCase("", "cscript did not end")]
  public void ATimeout_NamesItsCauseAndWhatTheRunWrote(string stderr, string cause) {
    var message = CScriptHost.TimeoutMessage(new CScriptRun(-1, "partial", stderr, true), "Do : Loop");
    Assert.That(message, Does.StartWith(cause).And.Contain("partial").And.Contain("Do : Loop"));
  }

  [TestCase("", "wine: Unhandled page fault on execute access to 00007FF67FAB69F0", true)]
  [TestCase("wine: Unhandled exception 0xc0000005", "", true)]
  [TestCase("10|2", "", false)]
  [TestCase("Unhandled", "", false)]
  public void ACrashOfWine_IsToldFromWhatTheScriptPrints(string stdout, string stderr, bool crashed)
    => Assert.That(CScriptHost.Crashed(new CScriptRun(0, stdout, stderr, false)), Is.EqualTo(crashed));

  [Test]
  [Category("EndToEnd")]
  public void ARunInAnotherLocale_LeavesTheDefaultLocaleAlone() {
    if (!VBScriptTestHost.HasHost)
      Assert.Ignore("No VBScript host (cscript or wine) is available on this runner.");
    if (OperatingSystem.IsWindows())
      Assert.Ignore("cscript.exe runs in the session's locale; the locale of a run is Wine's.");

    var german = Run("WScript.Echo CStr(1.5)", "de_DE.UTF-8");
    var english = Run("WScript.Echo CStr(1.5)", null);
    Assert.Multiple(() => {
      Assert.That(german.Stdout.Trim(), Is.EqualTo("1,5"));
      Assert.That(english.Stdout.Trim(), Is.EqualTo("1.5"));
    });
  }

  /// <summary>A script Wine's cscript always crashes at (#1775): the run ends at once with the crash, no debugger holding it.</summary>
  [Test]
  [Category("EndToEnd")]
  public void ARunWineCrashes_EndsWithTheCrash() {
    if (!VBScriptTestHost.HasHost)
      Assert.Ignore("No VBScript host (cscript or wine) is available on this runner.");
    if (OperatingSystem.IsWindows())
      Assert.Ignore("Microsoft's cscript does not crash at this script.");

    var run = Run("Dim b()\r\nOn Error Resume Next\r\nReDim b(-2)", null, TimeSpan.FromSeconds(20));
    Assert.Multiple(() => {
      Assert.That(run.TimedOut, Is.False);
      Assert.That(CScriptHost.Crashed(run), Is.True);
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void ARunThatDoesNotEnd_IsReportedAsATimeout() {
    if (!VBScriptTestHost.HasHost)
      Assert.Ignore("No VBScript host (cscript or wine) is available on this runner.");

    var run = Run("Do : Loop", null, TimeSpan.FromSeconds(1));
    Assert.Multiple(() => {
      Assert.That(run.TimedOut, Is.True);
      Assert.That(run.ExitCode, Is.EqualTo(-1));
    });
  }

  private static CScriptRun Run(string source, string? locale, TimeSpan? timeout = null) {
    var path = Path.Combine(Path.GetTempPath(), $"vbs-host-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, source + "\r\n");
    try {
      return CScriptHost.Run(path, locale, timeout);
    } finally {
      File.Delete(path);
    }
  }
}
