using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The streams of the IR (#378, #2745) in C#: a <c>stream&lt;u8, caps&gt;</c> is a <c>System.IO.Stream</c>,
/// whatever its capabilities, and an operation the member of it that does the same: <c>Read</c> and
/// <c>Write</c> of a span from .NET Standard 2.1 on and of a segment's array before it, <c>Position</c>,
/// <c>Length</c>, <c>Flush</c> and <c>Close</c>. A restriction is the stream itself. A stream of another
/// type and a stream over a view (<c>StreamOver</c>), which would need the array behind a span, have no
/// form: <see cref="StreamRefused"/> names the functions that use them.
/// </summary>
public static partial class CSharpEmitter {

  /// <summary>The C# type of every stream.</summary>
  private const string StreamType = "global::System.IO.Stream";

  /// <summary>Whether a function uses a stream C# cannot write: one of values other than bytes, or one over a view.</summary>
  private static bool StreamRefused(IrFunction function)
    => IrStreams.Uses(function) && (function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
        .Concat(IrTree.Nodes(function.Body).Select(node => node.Type)).Any(type => type.IsStream && type.Element != IrType.U8)
      || IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.StreamOver }));

  private sealed partial class Writer {

    /// <summary>An operation on a stream, or <see langword="null"/> for any other intrinsic.</summary>
    private (CsExpression Node, int Binding)? Stream(IrIntrinsic intrinsic) {
      if (!IrStreams.Operations.Contains(intrinsic.Op))
        return null;

      var arguments = intrinsic.Arguments;
      var stream = arguments[0];
      var segment = arguments.Count > 1 && this.Segmented(arguments[1]);
      return intrinsic.Op switch {
        IrIntrinsicOp.StreamRead when segment => (this.ViewHelper(CSharpStreamHelpers.ReadSegment, this.Stored(stream), this.Stored(arguments[1])), Primary),
        IrIntrinsicOp.StreamRead => (new CsCast(new CsType("long"), this.Member(stream, "Read", this.Stored(arguments[1]))), Cast),
        IrIntrinsicOp.StreamReadExact => (this.ViewHelper(segment ? CSharpStreamHelpers.ReadExactSegment : CSharpStreamHelpers.ReadExactSpan, this.Stored(stream), this.Stored(arguments[1])), Primary),
        IrIntrinsicOp.StreamWrite when segment => (this.ViewHelper(CSharpStreamHelpers.WriteSegment, this.Stored(stream), this.Stored(arguments[1])), Primary),
        IrIntrinsicOp.StreamWrite => (this.Member(stream, "Write", this.Stored(arguments[1])), Primary),
        IrIntrinsicOp.StreamSeek => (this.ViewHelper(CSharpStreamHelpers.Seek, this.Stored(stream), this.Stored(arguments[1])), Primary),
        IrIntrinsicOp.StreamPos or IrIntrinsicOp.StreamLen
          => (new CsCast(new CsType("ulong"), new CsMemberAccess(this.Operand(stream, Primary), intrinsic.Op == IrIntrinsicOp.StreamPos ? "Position" : "Length")), Cast),
        IrIntrinsicOp.StreamFlush => (this.Member(stream, "Flush"), Primary),
        IrIntrinsicOp.StreamClose => (this.Member(stream, "Close"), Primary),
        // StreamRestrict: the same stream, of fewer capabilities; StreamOver is refused before.
        _ => this.Expression(stream)
      };
    }

  }

}
