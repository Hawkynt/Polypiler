using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Console writes without a line terminator and to standard error in Rust (#2456): <c>print!</c> and
/// <c>eprint!</c> of the string as <c>println!</c> writes a line; null and the empty string write nothing.
/// </summary>
[TestFixture]
public sealed class HostWriteEmitTests {

  private static readonly IrLocal Text = new("text", IrType.String);

  private static string Emitted(params IrStmt[] statements) => RustCrates.ModuleText(RustCrates.Emit(new IrModule("Host", [
    new IrFunction("F", true, IrType.I32, [Text], [], new IrBlock([.. statements, new IrReturn(new IrConst(IrType.I32, 3))]))
  ])));

  private static IrStmt Write(IrHostOp op, IrExpr value) => new IrExprStmt(new IrHost(op, IrType.Void, [value]));

  [Test]
  public void ALiteral_AndAString_AreWrittenToTheirStreams() {
    var text = Emitted(Write(IrHostOp.WriteError, new IrStrConst("bad\n")), Write(IrHostOp.WriteOutput, new IrLocalRef(Text)));
    Assert.That(text, Does.Contain("eprint!(\"{}\", \"bad\\n\");"), text);
    Assert.That(text, Does.Contain("print!(\"{}\", String::from_utf16_lossy(text));"), text);
  }

  /// <summary>Standard streams of a byte per character (#3977): one helper for both streams, and still nothing for null.</summary>
  [Test]
  public void ByteStreams_AreWrittenByTheHelper() {
    var text = RustCrates.ModuleText(RustCrates.Emit(new IrModule("Host", [
      new IrFunction("F", true, IrType.Void, [Text], [], new IrBlock([
        Write(IrHostOp.WriteError, new IrStrConst("\u00C9")), Write(IrHostOp.WriteOutput, new IrLocalRef(Text)),
        Write(IrHostOp.WriteOutput, new IrNull(IrType.String)), new IrReturn(null)]))
    ]) { StandardStreams = IrTextEncoding.Latin1 }));
    Assert.That(text, Does.Contain("ply_write_bytes(&mut std::io::stderr(), &ply_utf16(\"\u00C9\"));").And.Contain("ply_write_bytes(&mut std::io::stdout(), text);"), text);
    Assert.That(text.Split("ply_write_bytes"), Has.Length.EqualTo(4), "the helper and two calls");
    Assert.That(text, Does.Not.Contain("print!"), text);
  }

  [Test]
  public void NullAndTheEmptyString_WriteNothing() {
    var text = Emitted(Write(IrHostOp.WriteOutput, new IrStrConst("")), Write(IrHostOp.WriteError, new IrNull(IrType.String)));
    Assert.That(text, Does.Not.Contain("print!"), text);
  }

}
