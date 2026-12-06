using System.IO;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;

namespace Polypiler.Tests.Acceptance.Perl;

/// <summary>
/// #1900: a Perl script translated to JavaScript by the <c>polypiler</c> CLI, its <c>main</c> run by
/// node, writes what perl 5 writes for the same script.
/// </summary>
[TestFixture, Layer("core")]
[Category("EndToEnd")]
public sealed class PerlScriptAcceptanceTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-pl-script-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  [TestCase("print \"Door $_ is open\\n\" for 1 .. 3;\n", "Door 1 is open\nDoor 2 is open\nDoor 3 is open\n")]
  [TestCase("sub sq { my ($n) = @_; return $n * $n; }\nmy $x = sq(3);\nprint \"x=$x\\n\";\nprint sq(4), \"\\n\";\n", "x=9\n16\n")]
  [TestCase("print \"a\";\nprint \"b\", \"\\n\";\nprint 1/3, \" \", 1e21, \" \", 0.1 + 0.2, \"\\n\";\n", "ab\n0.333333333333333 1e+21 0.3\n")]
  [RequiresToolchain("node")]
  public void AScriptInNode_WritesWhatPerlWrites(string script, string expected) {
    var source = Path.Combine(this._directory, "script.pl");
    File.WriteAllText(source, script);
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["translate", source, "--from", "perl", "--to", "javascript", "--module", "cjs", "--output", Path.Combine(this._directory, "js")], output, error), Is.Zero, error.ToString());

    var driver = Path.Combine(this._directory, "run.cjs");
    File.WriteAllText(driver, $"require({JsonSerializer.Serialize(output.ToString().Trim())}).main();\n");
    var (exitCode, written) = Toolchain.RunNode(this._directory, driver);
    Assert.That((exitCode, written), Is.EqualTo((0, expected)));
  }

}
