using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Kotlin.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>The steps of <c>tests/features/lang/go/be-go-streams.feature</c> (#4594): streams of bytes in Go, vetted, built and run by the pinned go.</summary>
[Binding, Scope(Feature = "Go backend: streams of bytes")]
public sealed class GoStreamSteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;
  private (string Output, IReadOnlyDictionary<string, string> Files) _run;

  [Given("^the Kotlin fixture \"(.*)\"$")]
  public void TheFixture(string name) => this._module = KotlinFixture.Import(name);

  [Given("^a module that uses a file as a stream in every way$")]
  public void EveryWay() => this._module = Every();

  [Given("^a module that takes a stream of 16-bit integers$")]
  public void OtherValues() => this._module = new("Streams", [new IrFunction("f", true, IrType.Void, [new("s", IrType.Stream(IrType.U16, IrStreamCapabilities.Read))], [], new IrBlock([new IrReturn(null)]))]);

  [When("^it is translated to Go for \"([^\"]*)\"$")]
  public void Translate(string profile) {
    Assert.That(IrVerifier.Verify(this._module).Select(problem => problem.Message), Is.Empty);
    this._translation = GoFixtures.Translate(this._module, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is translated to Go for \"([^\"]*)\" and run beside the file \"(.*)\"$")]
  public void Run(string profile, string file) {
    this.Translate(profile);
    CheckGo();
    this._run = GoDriver.InDirectories([this._translation.Files!], work => File.WriteAllBytes(Path.Combine(work, file), [1, 2, 3, 4, 255])).Single();
  }

  [When("^it is checked for Go$")]
  public void Checked() => this._translation = GoFixtures.Translate(this._module);

  [Then("^every call gives what kotlinc has recorded$")]
  public void GivesTheRecorded() {
    CheckGo();
    var calls = KotlinFixture.Cases(this._module);
    var outcomes = GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls);
    Assert.That(calls.Select((call, index) => KotlinFixture.Line(call, outcomes[index])), Is.EqualTo(KotlinFixture.RecordedLines(this._module.Name)));
  }

  [Then("^it writes \"(.*)\" and leaves \"(.*)\" with the bytes \"(.*)\"$")]
  public void Did(string output, string file, string bytes) => Assert.That((this._run.Output, this._run.Files[file]), Is.EqualTo((output, bytes)));

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string message) => Assert.That(this._translation.Problems, Has.Exactly(1).Contains($"{code}: {message}"));

  private static void CheckGo() => new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

  /// <summary>Opens <c>five.bin</c>, reads 2 bytes, seeks, reads to the end and behind it, and copies three bytes twice to <c>copy.bin</c>.</summary>
  private static IrModule Every() {
    var (input, output, buffer) = (new IrLocal("input", IrHostFiles.ReadStreamType), new IrLocal("output", IrHostFiles.WriteStreamType), new IrLocal("buffer", IrHostFiles.Bytes));
    static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);
    static IrLocalRef R(IrLocal local) => new(local);
    static IrExprStmt Do(IrIntrinsicOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));
    static IrExprStmt Out(IrExpr value) => new(IrHost.Of(IrHostOp.WriteOutput, Op(IrIntrinsicOp.StrConcat, IrType.String, Op(IrIntrinsicOp.FormatEcma, IrType.String, value), new IrStrConst(" "))));
    static IrConst I64(long value) => new(IrType.I64, value);
    IrExpr View() => Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), R(buffer));
    IrStmt Buffer(int size) => new IrAssign(buffer, new IrNewArray(IrHostFiles.Bytes, new IrConst(IrType.I32, size)));
    IrExpr First(int index) => new IrArrayLoad(R(buffer), new IrConst(IrType.I32, index));
    return new("Streams", [new IrFunction("Run", true, IrType.Void, [], [input, output, buffer], new IrBlock([
      new IrDeclare(input, IrHost.Of(IrHostOp.StreamOpen, new IrStrConst("five.bin"))),
      new IrDeclare(buffer, new IrNewArray(IrHostFiles.Bytes, new IrConst(IrType.I32, 2))),
      Out(Op(IrIntrinsicOp.StreamRead, IrType.I64, Op(IrIntrinsicOp.StreamRestrict, IrType.Stream(IrType.U8, IrStreamCapabilities.Read), R(input)), View())),
      Do(IrIntrinsicOp.StreamSeek, R(input), I64(4)),
      Out(Op(IrIntrinsicOp.StreamPos, IrType.U64, R(input))),
      Buffer(3),
      Out(Op(IrIntrinsicOp.StreamRead, IrType.I64, R(input), View())),
      Out(Op(IrIntrinsicOp.StreamRead, IrType.I64, R(input), View())),
      Out(First(0)),
      Out(Op(IrIntrinsicOp.StreamLen, IrType.U64, R(input))),
      Do(IrIntrinsicOp.StreamSeek, R(input), I64(1)),
      Do(IrIntrinsicOp.StreamReadExact, R(input), View()),
      Out(First(2)),
      Do(IrIntrinsicOp.StreamClose, R(input)),
      new IrDeclare(output, IrHost.Of(IrHostOp.StreamCreate, new IrStrConst("copy.bin"))),
      Do(IrIntrinsicOp.StreamWrite, R(output), View()),
      Do(IrIntrinsicOp.StreamWrite, R(output), Op(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), R(buffer))),
      Do(IrIntrinsicOp.StreamFlush, R(output)),
      Do(IrIntrinsicOp.StreamClose, R(output)),
      new IrReturn(null)
    ]))]);
  }

}
