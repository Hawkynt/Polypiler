using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// An operation of the process (ADR 0010): the arguments as a list of <c>@ARGV</c>, a write in UTF-8
    /// to <c>STDOUT</c> or <c>STDERR</c>, <c>exit</c>, <c>%ENV</c>, the platform of <c>$^O</c> and the
    /// absolute path of <c>$0</c>; a random number as <c>rand()</c>, in [0, 1) as ECMA-262's <c>Math.random</c>, and
    /// the wall and the monotonic clock in nanoseconds through <c>Time::HiRes</c> where the dialect has it in core
    /// (#2586), the monotonic one falling back to the wall clock where the platform has no <c>CLOCK_MONOTONIC</c>.
    /// The files and the other clocks are refused, once per operation.
    /// </summary>
    private string EmitHost(IrHost operation) => operation.Op switch {
      IrHostOp.Arguments => "[@ARGV]",
      IrHostOp.WriteOutput => $"{this.HelperCall(PerlHelpers.HostWrite)}(\\*STDOUT, {this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.WriteError => $"{this.HelperCall(PerlHelpers.HostWrite)}(\\*STDERR, {this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.Exit => $"exit({this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.Environment => $"$ENV{{{this.EmitExpr(operation.Arguments[0])}}}",
      IrHostOp.Platform => $"{this.HelperCall(PerlHelpers.HostPlatform)}()",
      IrHostOp.Program => "do { require File::Spec; File::Spec->rel2abs($0) }",
      IrHostOp.Random => "rand()",
      IrHostOp.WallClock when this._profile.HasHiResClocks => $"{this.HelperCall(PerlHelpers.HostWallClock)}()",
      IrHostOp.MonotonicClock when this._profile.HasHiResClocks => $"{this.HelperCall(PerlHelpers.HostMonotonicClock)}()",
      _ => this.UnsupportedOp(IrHostOperations.Name(operation.Op))
    };

  }

}
