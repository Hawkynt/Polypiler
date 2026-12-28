using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>The helper that writes the standard streams: in UTF-8, or a byte per character where the module asks for it (#3977).</summary>
    private string HostWriter => this._module.StandardStreams == IrTextEncoding.Latin1 ? PerlHelpers.HostWriteBytes : PerlHelpers.HostWrite;

    /// <summary>
    /// An operation of the process (ADR 0010): the arguments as a list of <c>@ARGV</c>, a write in UTF-8
    /// to <c>STDOUT</c> or <c>STDERR</c>, <c>exit</c>, <c>%ENV</c>, the platform of <c>$^O</c> and the
    /// absolute path of <c>$0</c>, and secure random bytes from <c>/dev/urandom</c> (#2687). The files and the clock are refused, once per operation.
    /// </summary>
    private string EmitHost(IrHost operation) => operation.Op switch {
      IrHostOp.Arguments => "[@ARGV]",
      IrHostOp.WriteOutput => $"{this.HelperCall(this.HostWriter)}(\\*STDOUT, {this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.WriteError => $"{this.HelperCall(this.HostWriter)}(\\*STDERR, {this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.Exit => $"exit({this.EmitExpr(operation.Arguments[0])})",
      IrHostOp.Environment => $"$ENV{{{this.EmitExpr(operation.Arguments[0])}}}",
      IrHostOp.Platform => $"{this.HelperCall(PerlHelpers.HostPlatform)}()",
      IrHostOp.Program => "do { require File::Spec; File::Spec->rel2abs($0) }",
      // Bytes kept in a string are the string the source gives; any others its octets (#2687).
      IrHostOp.SecureRandomBytes => this.IsStringBytes(operation.Type)
        ? $"do {{ my $_b = {this.HelperCall(PerlHelpers.HostSecure)}({this.EmitExpr(operation.Arguments[0])}); \\$_b }}"
        : $"[unpack('C*', {this.HelperCall(PerlHelpers.HostSecure)}({this.EmitExpr(operation.Arguments[0])}))]",
      _ => this.UnsupportedOp(IrHostOperations.Name(operation.Op))
    };

  }

}
