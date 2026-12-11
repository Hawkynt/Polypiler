using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra.Ci;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VolatileAccess;

/// <summary>The steps of <c>tests/features/lang/rs/be-rs-volatile.feature</c> (#2048): the crate with unsafe code allowed, its text and Miri.</summary>
[Binding, Scope(Feature = "Volatile accesses in Rust")]
public sealed class VolatileRustSteps(VolatileSource source) {

  private IReadOnlyList<GeneratedFile> _files = [];

  /// <summary>
  /// The crate of the module and a probe <c>Probe()</c> that polls a status of one element whose lowest bit is set,
  /// with a test that it returns 0 having read the status once.
  /// </summary>
  [When("^it is translated to Rust$")]
  public void Translated() {
    var module = source.Module!;
    var status = new IrLocal("status", IrType.Array(IrType.I32));
    var probe = new IrFunction("Probe", true, IrType.I32, [], [status], new IrBlock([
      new IrDeclare(status, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 1)])),
      new IrReturn(new IrCall(source.Function.Name, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [new IrLocalRef(status)])]))
    ]));
    var probed = module with { Functions = [.. module.Functions, probe] };
    var profile = RustProfile.Rust2024.WithUnsafe(true);
    Assert.That(RustEmitter.Check(probed, profile), Is.Empty);
    this._files = RustEmitter.Emit(probed, profile, null, Polypiler.Core.Optimize.Target.TargetPassOptions.Default,
      new RustEmitOptions { Tests = [new RustTestCase("poll_reads_the_status", "Probe", [], new IrConst(IrType.I32, 0))] }).Files;
  }

  [Then("^every load of \\*status is a read_volatile in the loop$")]
  public void LoadsAreVolatile() {
    var text = this._files.Single(file => file.Path.StartsWith("src/", StringComparison.Ordinal) && file.Path is not ("src/lib.rs" or "src/error.rs")).Content;
    Assert.That(text, Does.Match(@"while [^\n]*ply_volatile_get\(status, 0\)"), text);
    Assert.That(Regex.Count(text, @"status\["), Is.Zero, text);
    Assert.That(text, Does.Match(@"unsafe \{\s*core::ptr::read_volatile\(&s\[i\]\)\s*\}"), text);
  }

  [Then("^the crate passes Miri$")]
  public async Task PassesMiri() {
    RustLayerRun.Require(RustRunner.Toolchain);
    RustLayerRun.Require(RustCommands.MiriToolchain);
    var crate = Polypiler.Backends.Testing.RustCrates.Package(this._files);
    var commands = RustLayerRun.Commands;
    var built = await RustLayerRun.RunAsync(crate, commands.Test(), commands.Format, commands.Clippy);
    Assert.That((built.Outcome, built.ExitCode), Is.EqualTo((RunOutcome.Completed, 0)), RustLayerRun.Stderr(built));
    var miri = await RustLayerRun.RunAsync(crate, commands.Miri());
    Assert.That((miri.Outcome, miri.ExitCode), Is.EqualTo((RunOutcome.Completed, 0)), RustLayerRun.Stderr(miri));
    Assert.That(RustCommands.Passed(RustLayerRun.Stdout(miri)), Is.EqualTo(1));
  }

}
