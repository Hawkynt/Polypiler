using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

[Binding, Scope(Feature = "Closed tagged unions")]
public sealed class ClosedUnionSteps {

  private static readonly IrType _numberOrText = IrType.Union(IrType.I32, IrType.String);
  private IrModule? _module;
  private IrExpr? _value;
  private object? _tag;
  private object? _payload;
  private IrTrapException? _trap;
  private string? _emitted;
  private IReadOnlyList<Diagnostic> _problems = [];

  [When("^the union module is emitted for (csharp|javascript|python|go|perl)$")]
  public void Emitted(string backend) => this._emitted = backend switch {
    "csharp" => CSharpEmitter.Emit(this._module!, CSharpProfile.Default).Single().Content,
    "javascript" => JavaScriptEmitter.Emit(this._module!, JavaScriptProfile.Default).Single().Content,
    "go" => string.Concat(GoEmitter.Emit(this._module!).Select(file => file.Content)),
    "perl" => PerlEmitter.Emit(this._module!)[0].Content,
    _ => PythonEmitter.Emit(this._module!, PythonProfile.Default).Single().Content
  };

  [Then("^the emitted union code contains " + StepText.Quoted + "$")]
  public void Contains(string form) => Assert.That(this._emitted, Does.Contain(form));

  [Given("^a comparison of two unions with a struct member$")]
  public void Comparison() {
    var point = new IrStructType("Point", [new IrField("X", IrType.I32, false)]);
    var union = IrType.Union(IrType.Struct(point), IrType.I32);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    this._module = new("Unions", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) { Types = [point] };
  }

  [When("^the union module is checked for (csharp|javascript|python|go|jvm|perl)$")]
  public void Checked(string backend) => this._problems = backend switch {
    "csharp" => CSharpEmitter.Check(this._module!, CSharpProfile.Default),
    "javascript" => JavaScriptEmitter.Check(this._module!, JavaScriptProfile.Default),
    "go" => GoEmitter.Check(this._module!, GoProfile.Default),
    "jvm" => JvmEmitter.Check(this._module!, JvmProfile.Default),
    "perl" => PerlEmitter.Check(this._module!),
    _ => PythonEmitter.Check(this._module!, PythonProfile.Default)
  };

  [Then("^the backend refuses " + StepText.Quoted + "$")]
  public void Refuses(string what) => Assert.That(this._problems.Select(problem => problem.Message), Has.Some.Contains(what));

  private static IrModule Function(IrType returns, IrExpr body, params IrLocal[] parameters)
    => new("Unions", [new IrFunction("F", true, returns, parameters, [], new IrBlock([new IrReturn(body)]))]);

  [Given("^a function returning union<i32, str> that returns the union member (\\d+) of " + StepText.Quoted + "$")]
  public void Returning(int member, string text) => this._module = Function(_numberOrText, new IrUnionOf(_numberOrText, member, new IrStrConst(text)));

  [When(@"^the interpreter runs it and reads the union tag and the union payload of member (\d+)$")]
  public void Runs(int member) {
    Assert.That(IrVerifier.Verify(this._module!), Is.Empty);
    var union = IrInterpreter.Call(this._module!, "F", []);
    var u = new IrLocal("u", _numberOrText);
    this._tag = IrInterpreter.Call(Function(IrType.I32, new IrUnionTagOf(new IrLocalRef(u)), u), "F", [union!]);
    this._payload = IrInterpreter.Call(Function(IrType.String, new IrUnionValue(new IrLocalRef(u), member), u), "F", [union!]);
  }

  [Then("^the union tag is (\\d+) and the union payload is " + StepText.Quoted + "$")]
  public void TagAndPayload(int tag, string payload) => Assert.That((this._tag, this._payload), Is.EqualTo((tag, payload)));

  [Given(@"^the union value of member (\d+) holding (\d+) of union<i32, str>$")]
  public void Holding(int member, int value) => this._value = new IrUnionOf(_numberOrText, member, new IrConst(IrType.I32, value));

  [When(@"^the union payload of member (\d+) is evaluated$")]
  public void Payload(int member) {
    var module = Function(IrType.String, new IrUnionValue(this._value!, member));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    try {
      IrInterpreter.Call(module, "F", []);
    } catch (IrTrapException trap) {
      this._trap = trap;
    }
  }

  [Then(@"^the interpreter traps with (\w+)$")]
  public void Traps(string trap) => Assert.That(this._trap?.Trap, Is.EqualTo(Enum.Parse<IrTrap>(trap)));

  [Given(@"^a local of a union of (\d+) integer members$")]
  public void Local(int count) {
    IrType[] members = [IrType.I8, IrType.I16, IrType.I32, IrType.I64, IrType.U8];
    var local = new IrLocal("u", IrType.Union(members[..count]));
    this._module = new("Unions", [new IrFunction("F", true, IrType.Void, [], [local], new IrBlock([]))]);
  }

  [When("^the module of the union is verified$")]
  public void Verified() { }

  [Then("^PLY0100 reports " + StepText.Quoted + "$")]
  public void Reports(string reason) {
    var diagnostics = IrVerifier.Verify(this._module!);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.All.EqualTo(IrVerifier.Code));
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason));
  }

}
