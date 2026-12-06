using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// Standard input in the IR (#1844): <see cref="IrHostOp.Input"/> gives it as a text file that the
/// reads of a file apply to, run by the interpreter against a fixed host, checked by the verifier, kept
/// by the module format, and written by the C# and JavaScript backends.
/// </summary>
[TestFixture]
public sealed class HostInputTests {

  private static IrExprStmt Out(IrExpr text) => new(IrHost.Of(IrHostOp.WriteOutput, text));

  private static IrExpr In(IrLocal file) => new IrLocalRef(file);

  /// <summary>Two lines, then the rest, each in brackets, then the input closed: what a filter reads.</summary>
  private static IrModule Lines() {
    var file = new IrLocal("input", IrHostFiles.TextFileType);
    IrStmt Bracketed(IrExpr text) => Out(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("["), text, new IrStrConst("]")]));
    return new IrModule("HostInput", [new IrFunction("Run", true, IrType.Void, [], [file], new IrBlock([
      new IrDeclare(file, IrHost.Of(IrHostOp.Input)),
      Bracketed(IrHost.Of(IrHostOp.ReadLine, In(file))),
      Bracketed(IrHost.Of(IrHostOp.ReadLine, In(file))),
      Bracketed(IrHost.Of(IrHostOp.Read, In(file))),
      new IrExprStmt(IrHost.Of(IrHostOp.Close, In(file))),
      new IrReturn(null)
    ]))]);
  }

  private static string Interpret(IrModule module, string input) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = input };
    IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    return host.Output;
  }

  [TestCase("a\nb\nc\n", "[a\n][b\n][c\n]")]
  [TestCase("a\r\nb\rc", "[a\r\n][b\r][c]")]
  [TestCase("a", "[a][][]")]
  [TestCase("", "[][][]")]
  [TestCase("\n\nx", "[\n][\n][x]")]
  [TestCase("ä€\n", "[ä€\n][][]")]
  public void TheInput_IsReadAsATextFileWithItsLineEnds(string input, string expected) => Assert.That(Interpret(Lines(), input), Is.EqualTo(expected));

  /// <summary>A second input is a file of its own over the same stream: it reads what the first left, nothing once the first read it whole.</summary>
  [Test]
  public void EveryInputOperation_ReadsTheSameStream() {
    var module = new IrModule("HostInput", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
      Out(IrHost.Of(IrHostOp.ReadLine, IrHost.Of(IrHostOp.Input))),
      Out(IrHost.Of(IrHostOp.Read, IrHost.Of(IrHostOp.Input))),
      new IrReturn(null)
    ]))]);
    Assert.That(Interpret(module, "a\nb\n"), Is.EqualTo("a\n"));
  }

  [Test]
  public void TheFixedHost_HasNoInputUnlessGivenOne() {
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.That((host.StandardInput, host.Input().Read()), Is.EqualTo(("", System.Array.Empty<byte>())));
    var first = host.Input();
    Assert.That(host.Input(), Is.SameAs(first));
  }

  [Test]
  public void TheInput_IsATextFileOpenedForReading() {
    Assert.That(IrHostOperations.TypeOf(IrHostOp.Input), Is.EqualTo(IrHostFiles.TextFileType));
    Assert.That(IrHostOperations.OperandsOf(IrHostOp.Input), Is.Empty);
    Assert.That(IrHostOperations.InputFile, Is.EqualTo(IrFileOpen.Text(IrHostMode.Read, IrTextEncoding.Utf8, IrNewline.Untranslated)));
    Assert.That(IrHostOperations.Name(IrHostOp.Input), Is.EqualTo("HostInput"));
    Assert.That(IrHostOperations.IsFile(IrHostOp.Input), Is.True);
  }

  [Test]
  public void TheInputAndTheProgram_FollowTheClock_SoThatWrittenModulesKeepTheirNumbers()
    => Assert.That(((int)IrHostOp.Input, (int)IrHostOp.Program), Is.EqualTo(((int)IrHostOp.Sleep + 1, (int)IrHostOp.Sleep + 2)));

  [Test]
  public void TheVerifier_RefusesAnInputWithAnOperand()
    => Assert.That(IrVerifier.Verify(new IrModule("HostInput", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
      new IrExprStmt(new IrHost(IrHostOp.Input, IrHostFiles.TextFileType, [new IrStrConst("x")])), new IrReturn(null)]))])).Select(problem => problem.Message),
      Has.Some.Contains("HostInput takes 0 operands, not 1"));

  [Test]
  public void TheVerifier_RefusesAnInputOfAnotherType()
    => Assert.That(IrVerifier.Verify(new IrModule("HostInput", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
      new IrExprStmt(new IrHost(IrHostOp.Input, IrType.String, [])), new IrReturn(null)]))])).Select(problem => problem.Message),
      Has.Some.Contains("HostInput has the type str, expected"));

  [Test]
  public void TheModuleFormat_KeepsTheInput() {
    var read = IrModuleFormat.Read(IrModuleFormat.Write(Lines()));
    Assert.That(Interpret(read, "x\ny\nz"), Is.EqualTo(Interpret(Lines(), "x\ny\nz")));
  }

  [Test]
  public void CSharp_ReadsTheConsolesStandardInput() {
    Assert.That(CSharpEmitter.Check(Lines(), CSharpProfile.Net100), Is.Empty);
    Assert.That(CSharpEmitter.Emit(Lines(), CSharpProfile.Net100).Single().Content, Does.Contain("HostFile.Input()").And.Contain("global::System.Console.OpenStandardInput()").And.Contain("class IoError"));
  }

  [Test]
  public void CSharp_EveryProfileHasTheInput() {
    foreach (var profile in CSharpProfile.All)
      Assert.That(CSharpEmitter.Check(Lines(), profile), Is.Empty, profile.Name);
  }

  [Test]
  public void CSharp_WithoutTheFiles_RefusesTheInput() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Files));
    Assert.That(CSharpEmitter.Check(Lines(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Has.Some.EqualTo("host operation 'HostInput' cannot be expressed in profile 'net10.0': it has no file system"));
  }

  [Test]
  public void JavaScript_OnNode_ReadsDescriptorZero() {
    Assert.That(JavaScriptEmitter.Check(Lines(), JavaScriptProfile.Default), Is.Empty);
    Assert.That(JavaScriptEmitter.Emit(Lines(), JavaScriptProfile.Default).Single().Content, Does.Contain("$fileInput()").And.Contain("fs.readSync(0,"));
  }

  [Test]
  public void JavaScript_InABrowser_RefusesTheInput()
    => Assert.That(JavaScriptEmitter.Check(Lines(), JavaScriptProfile.Parse("es2022", "esm") with { Host = JavaScriptHost.Browser }).Select(problem => problem.Message),
      Has.Some.EqualTo("host operation 'HostInput' cannot be expressed in profile 'es2022': it has no file system"));

}
