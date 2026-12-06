using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.JavaScript;

/// <summary>
/// #1943: the IR's line write in JavaScript is the text and then <c>\n</c>, each written to the process's
/// standard output as the host's write writes it, which writes nothing of a null text; a profile without
/// node's process refuses it as it refuses that write.
/// </summary>
[TestFixture]
public sealed class JavaScriptWriteLineTests {

  private static IrModule Lines(IrExpr text)
    => new("Lines", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([new IrWriteLine(text), new IrReturn(null)]))]);

  [Test]
  public void OnNode_TheTextThenTheLineEnd_GoToStandardOutput() {
    var text = JavaScriptEmitter.Emit(Lines(new IrStrConst("a")), JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("$hostWrite(process.stdout, \"a\");").And.Contain("$hostWrite(process.stdout, \"\\n\");"));
  }

  [Test]
  public void ANullText_IsWrittenAsTheHostWritesIt() {
    var text = JavaScriptEmitter.Emit(Lines(new IrNull(IrType.String)), JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("$hostWrite(process.stdout, null);").And.Contain("$hostWrite(process.stdout, \"\\n\");"));
  }

  [Test]
  public void InABrowser_TheWriteIsRefusedOnce()
    => Assert.That(JavaScriptEmitter.Check(Lines(new IrStrConst("a")), JavaScriptProfile.Parse("es2022", "iife", "Lib")).Select(problem => problem.Message),
      Is.EqualTo(new[] { "host operation 'HostWrite' cannot be expressed in profile 'es2022': it has no process" }));

  /// <summary>A frontend whose program writes lines translates to JavaScript: VBScript's <c>WScript.Echo</c> is the IR's line write.</summary>
  [Test]
  public void VBScriptsEcho_TranslatesToJavaScript() {
    var directory = Directory.CreateTempSubdirectory("polypiler-js-line-").FullName;
    try {
      var source = Path.Combine(directory, "echo.vbs");
      File.WriteAllText(source, "WScript.Echo 1\n");
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "vbscript", "--to", "javascript", "--output", Path.Combine(directory, "js")], printed, error),
        Is.Zero, error.ToString());
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
