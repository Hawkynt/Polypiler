using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends;

/// <summary>
/// The host switches of the C# and JavaScript backends and of the interpreter (#2978): every operation
/// they write has an arm of its own, and their default fails naming the operation where it wrote a removal
/// of a file, a method of HostFile or the platform before; the removal they wrote by default keeps its text.
/// </summary>
[TestFixture]
public sealed class HostSwitchTests {

  /// <summary>An operation outside <see cref="IrHostOp"/>, of one string operand as an operation of the files has.</summary>
  private const IrHostOp Unlisted = (IrHostOp)int.MaxValue;

  private static IrModule Program(IrHostOp op) => new("HostSwitch", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
    new IrExprStmt(IrHost.Of(op, new IrStrConst("victim.txt"))),
    new IrReturn(null)
  ]))]);

  // An operation without a row of effects never reaches a switch: the verifier refuses it first.
  [Test]
  public void AnUnlistedOperation_IsRefusedByTheVerifier()
    => Assert.That(IrVerifier.Verify(Program(Unlisted)), Is.Not.Empty);

  private static IrHost UnlistedOperation() => IrHost.Of(Unlisted, new IrStrConst("victim.txt"));

  [Test]
  public void JavaScript_AnUnlistedOperation_FailsNamingIt()
    => Assert.That(() => JavaScriptEmitter.HostOperation(UnlistedOperation()),
      Throws.ArgumentException.With.Message.StartsWith($"The host operation 'Host{int.MaxValue}' has no form in the JavaScript backend."));

  [Test]
  public void CSharp_AnUnlistedOperation_FailsNamingIt()
    => Assert.That(() => CSharpEmitter.HostOperation(UnlistedOperation()),
      Throws.ArgumentException.With.Message.StartsWith($"The host operation 'Host{int.MaxValue}' has no form in the C# backend."));

  [Test]
  public void CSharp_AnUnlistedOperationOfTheFiles_FailsNamingIt()
    => Assert.That(() => CSharpEmitter.FileOperation(UnlistedOperation()),
      Throws.ArgumentException.With.Message.StartsWith($"The host operation 'Host{int.MaxValue}' has no form in the C# backend."));

  [Test]
  public void TheInterpreter_AnUnlistedOperation_FailsNamingIt()
    => Assert.That(() => IrInterpreter.InstantiateHosted(Program(Unlisted), new FixedHost([], new Dictionary<string, string>())).Call("Run", []),
      Throws.ArgumentException.With.Message.StartsWith($"The host operation 'Host{int.MaxValue}' has no meaning in the interpreter."));

  [Test]
  public void JavaScript_TheRemovalOfAFile_IsStillWritten()
    => Assert.That(JavaScriptEmitter.Emit(Program(IrHostOp.Remove), JavaScriptProfile.Default).Single().Content, Does.Contain("$fileRemove(\"victim.txt\")"));

  [TestCase(IrHostOp.Remove)]
  [TestCase(IrHostOp.Exists)]
  [TestCase(IrHostOp.MakeDirectory)]
  public void CSharp_AnOperationOfTheFiles_IsStillAMethodOfHostFile(IrHostOp op)
    => Assert.That(CSharpEmitter.Emit(Program(op), CSharpProfile.Net100).Single().Content, Does.Contain($".{op}(\"victim.txt\")"));

}
