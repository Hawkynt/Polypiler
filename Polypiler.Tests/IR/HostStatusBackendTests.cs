using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The status of a path of #2720 in the backends: C# writes it through <c>HostFile</c> on every profile,
/// in C# its compiler accepts; JavaScript refuses each operation once.
/// </summary>
[TestFixture]
public sealed class HostStatusBackendTests {

  private static IrStrConst S(string text) => new(text);

  /// <summary>A module of the four operations.</summary>
  private static IrModule Every() {
    var flag = new IrLocal("flag", IrType.Bool);
    var time = new IrLocal("time", IrType.I64);
    var here = new IrLocal("here", IrType.String);
    return new IrModule("HostStatus", [new IrFunction("Run", true, IrType.Void, [], [flag, time, here], new IrBlock([
      new IrDeclare(flag, IrHost.Of(IrHostOp.IsDirectory, S("d"))),
      new IrDeclare(time, IrHost.Of(IrHostOp.Modified, S("d"))),
      new IrExprStmt(IrHost.Of(IrHostOp.Rename, S("a"), S("b"))),
      new IrDeclare(here, IrHost.Of(IrHostOp.WorkingDirectory)),
      new IrReturn(null)
    ]))]);
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All;

  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheStatusItsCompilerAccepts(CSharpProfile profile) {
    Assert.That(CSharpEmitter.Check(Every(), profile), Is.Empty);
    var text = CSharpEmitter.Emit(Every(), profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  [Test]
  public void CSharp_WritesTheStatusThroughHostFile()
    => Assert.That(CSharpEmitter.Emit(Every(), CSharpProfile.Net100).Single().Content, Does.Contain("HostFile.IsDirectory(\"d\")").And.Contain("HostFile.Modified(\"d\")")
      .And.Contain("HostFile.Rename(\"a\", \"b\")").And.Contain("HostFile.WorkingDirectory()").And.Contain("global::System.IO.Directory.GetCurrentDirectory()"));

  [Test]
  public void CSharp_WithoutTheRow_RefusesEachOperationOnce() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Files));
    Assert.That(CSharpEmitter.Check(Every(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Is.EquivalentTo(new[] { "HostIsDirectory", "HostModified", "HostRename", "HostWorkingDirectory" }.Select(name => $"host operation '{name}' cannot be expressed in profile 'net10.0': it has no file system")));
  }

  [Test]
  public void JavaScript_RefusesEachOperationOnce()
    => Assert.That(JavaScriptEmitter.Check(Every(), JavaScriptProfile.Default).Select(problem => problem.Message),
      Is.EquivalentTo(new[] { "HostIsDirectory", "HostModified", "HostRename", "HostWorkingDirectory" }.Select(name => $"host operation '{name}' is not written by the JavaScript backend: the status of a path (#2720)")));

}
