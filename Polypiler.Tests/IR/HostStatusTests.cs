using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The status of a path in the IR (#2720): <c>HostIsDirectory</c>, <c>HostModified</c>, <c>HostRename</c>
/// and <c>HostWorkingDirectory</c> run by the interpreter against the fixed host, their types, operands,
/// effects and refusals.
/// </summary>
[TestFixture]
public sealed class HostStatusTests {

  private static readonly Dictionary<string, string> _none = [];

  private static IrStrConst S(string text) => new(text);

  private static object? Run(FixedHost host, IrType type, IrExpr value)
    => IrInterpreter.InstantiateHosted(new IrModule("HostStatus", [new IrFunction("Run", true, type, [], [], new IrBlock([new IrReturn(value)]))]), host).Call("Run", []);

  private static void Rename(FixedHost host, string from, string to)
    => IrInterpreter.InstantiateHosted(new IrModule("HostStatus", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(IrHost.Of(IrHostOp.Rename, S(from), S(to))), new IrReturn(null)]))]), host).Call("Run", []);

  private static FixedHost Host() {
    var host = new FixedHost([], _none);
    host.AddDirectory("d");
    host.Open("d/f", IrHostMode.Write).Write([1, 2]);
    return host;
  }

  [TestCase("d", true)]
  [TestCase("d/f", false)]
  [TestCase("none", false)]
  [TestCase("", false)]
  [TestCase(".", true)]
  [TestCase("/fixed/d", true)]
  [TestCase("./d", true)]
  public void IsDirectory_IsTrueForADirectoryAlone(string path, bool expected)
    => Assert.That(Run(Host(), IrType.Bool, IrHost.Of(IrHostOp.IsDirectory, S(path))), Is.EqualTo(expected));

  [Test]
  public void Modified_IsTheTimeTheHostKeeps() {
    var host = Host();
    host.Touch("d/f", 5);
    Assert.That((Run(host, IrType.I64, IrHost.Of(IrHostOp.Modified, S("d/f"))), Run(host, IrType.I64, IrHost.Of(IrHostOp.Modified, S("d")))), Is.EqualTo((5L, host.WallClock)));
  }

  [Test]
  public void ModifiedOfNothing_IsAnIoErrorNotFound() {
    var thrown = Assert.Throws<IrException>(() => Run(Host(), IrType.I64, IrHost.Of(IrHostOp.Modified, S("none"))))!;
    Assert.That((thrown.Class, thrown.Message), Is.EqualTo((IrExceptionClass.IoError, "No such file or directory")));
  }

  [Test]
  public void WorkingDirectory_IsTheHosts()
    => Assert.That(Run(new FixedHost([], _none) { WorkingDirectory = "/w" }, IrType.String, IrHost.Of(IrHostOp.WorkingDirectory)), Is.EqualTo("/w"));

  [Test]
  public void Rename_MovesAFile_ReplacingOne() {
    var host = Host();
    host.Open("g", IrHostMode.Write).Write([9]);
    Rename(host, "d/f", "g");
    Assert.That(host.Files, Is.EqualTo(new Dictionary<string, byte[]> { ["g"] = [1, 2] }));
  }

  [Test]
  public void Rename_MovesADirectory_WithEverythingBelowIt() {
    var host = Host();
    host.AddDirectory("d/e");
    Rename(host, "d", "/fixed/n");
    Assert.That((host.Files.Keys.Single(), host.IsDirectory("n/e"), host.Exists("d")), Is.EqualTo(("n/f", true, false)));
  }

  [Test]
  public void Rename_OfADirectory_ReplacesAnEmptyOne() {
    var host = Host();
    host.AddDirectory("e");
    Rename(host, "d", "e");
    Assert.That((host.Files.Keys.Single(), host.Exists("d")), Is.EqualTo(("e/f", false)));
  }

  [TestCase("none", "x", IrIoErrorKind.NotFound)]
  [TestCase("d/f", "none/x", IrIoErrorKind.NotFound)]
  [TestCase("d/f", "d/f/x", IrIoErrorKind.NotADirectory)]
  [TestCase("d/f", "d", IrIoErrorKind.IsADirectory)]
  [TestCase("d", "d/f", IrIoErrorKind.NotADirectory)]
  [TestCase("d", "e", IrIoErrorKind.DirectoryNotEmpty)]
  [TestCase("d/f", "s", IrIoErrorKind.PermissionDenied)]
  public void Rename_FailsAsPosixDoes(string from, string to, IrIoErrorKind kind) {
    var host = Host();
    host.AddDirectory("e");
    host.Open("e/x", IrHostMode.Write).Close();
    host.Deny("s");
    Assert.That(() => host.Rename(from, to), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(kind));
  }

  [Test]
  public void Rename_FailingInTheInterpreter_IsAnIoError()
    => Assert.That(() => Rename(Host(), "none", "x"), Throws.TypeOf<IrException>().With.Property("Class").EqualTo(IrExceptionClass.IoError));

  [TestCase(IrHostOp.IsDirectory, "bool")]
  [TestCase(IrHostOp.Modified, "i64")]
  [TestCase(IrHostOp.Rename, "void")]
  [TestCase(IrHostOp.WorkingDirectory, "str")]
  public void TheOperations_HaveTheirTypes(IrHostOp op, string type)
    => Assert.That(IrHostOperations.TypeOf(op).ToString(), Is.EqualTo(type));

  [Test]
  public void TheOperations_AreOfTheFilesAndOfTheStatus()
    => Assert.That(new[] { IrHostOp.IsDirectory, IrHostOp.Modified, IrHostOp.Rename, IrHostOp.WorkingDirectory }.Select(op => (IrHostOperations.IsFile(op), IrHostOperations.IsFileStatus(op))),
      Is.All.EqualTo((true, true)));

  [TestCase(IrHostOp.Exists)]
  [TestCase(IrHostOp.Size)]
  [TestCase(IrHostOp.Environment)]
  public void TheOtherOperations_AreNoStatus(IrHostOp op)
    => Assert.That(IrHostOperations.IsFileStatus(op), Is.False);

  private static IReadOnlyList<string> Problems(IrExpr expression)
    => [.. IrVerifier.Verify(new IrModule("HostStatus", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(expression), new IrReturn(null)]))])).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheVerifier_TakesTheOperandsOfEach()
    => Assert.That(new[] { IrHost.Of(IrHostOp.IsDirectory, S("a")), IrHost.Of(IrHostOp.Modified, S("a")), IrHost.Of(IrHostOp.Rename, S("a"), S("b")), IrHost.Of(IrHostOp.WorkingDirectory) }.SelectMany(Problems), Is.Empty);

  [Test]
  public void TheVerifier_RefusesARenameOfOneOperand()
    => Assert.That(Problems(IrHost.Of(IrHostOp.Rename, S("a"))), Has.Some.Contains("HostRename takes 2 operands, not 1"));

  [Test]
  public void TheVerifier_RefusesAWorkingDirectoryOfAnOperand()
    => Assert.That(Problems(IrHost.Of(IrHostOp.WorkingDirectory, S("a"))), Has.Some.Contains("HostWorkingDirectory takes 0 operands, not 1"));

  [Test]
  public void TheRefusalOfABackend_NamesTheStatus()
    => Assert.That(IrHostOperations.StatusRefusal(IrHostOp.Rename, "JavaScript"), Is.EqualTo("host operation 'HostRename' is not written by the JavaScript backend: the status of a path (#2720)"));

  [TestCase(IrHostOp.IsDirectory, false, false)]
  [TestCase(IrHostOp.Modified, false, true)]
  [TestCase(IrHostOp.Rename, true, true)]
  [TestCase(IrHostOp.WorkingDirectory, false, false)]
  public void TheEffects_ReadOrWriteTheFiles(IrHostOp op, bool writes, bool traps) {
    var effects = IrHostEffects.Of(IrHost.Of(op, [.. IrHostOperations.OperandsOf(op).Select(_ => (IrExpr)S("a"))]));
    Assert.That((effects.WritesAnything, effects.MayTrap), Is.EqualTo((writes, traps)));
  }

}
