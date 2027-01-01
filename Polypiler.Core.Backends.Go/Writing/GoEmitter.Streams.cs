using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>
  /// The names of the functions with a stream Go cannot write: one of values other than bytes, which <c>io</c> does not
  /// have, or one over a view, which no frontend makes.
  /// </summary>
  private static IEnumerable<string> RefusedStreams(IrModule module)
    => module.Functions.Where(function => function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
      .Concat(IrTree.Nodes(function.Body).Select(node => node.Type)).Any(type => type.IsStream && type.Element != IrType.U8)
      || IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.StreamOver })).Select(function => function.Name);

  // The streams of bytes (#4594, docs/reference/streams.md) are the interfaces of the package io their capabilities
  // name, so that a caller hands over any reader or writer of Go; an operation is a helper that gives what the IR
  // asks of it. A length is found by seeking, as io has no other way.
  private sealed partial class Writer {

    /// <summary>The package of the streams.</summary>
    private const string StreamPackage = "io";

    /// <summary>Whether the module has a stream, so that the package imports <see cref="StreamPackage"/>.</summary>
    private bool _hasStreams;

    /// <summary>Whether a type of the module, a function of it or a file it opens is a stream.</summary>
    private static bool HasStreams(IrModule module)
      => module.Functions.Any(IrStreams.Uses) || module.Types.Any(type => type switch {
        IrClassType declared => declared.Fields.Any(field => field.Type.IsStream),
        IrStructType { IsDefined: true } declared => declared.Fields.Any(field => field.Type.IsStream),
        _ => false
      });

    /// <summary>The interface of <c>io</c> with what a stream can do, <c>io.ReadSeeker</c>; <c>any</c> for one that is flushed and closed alone.</summary>
    private GoExpr StreamType(IrType type) {
      this._hasStreams = true;
      var can = type.Capabilities;
      var name = (can.HasFlag(IrStreamCapabilities.Read) ? "Read" : "") + (can.HasFlag(IrStreamCapabilities.Write) ? "Write" : "")
        + ((can & (IrStreamCapabilities.Seek | IrStreamCapabilities.Length)) != 0 ? "Seek" : "");
      return name.Length == 0 ? Name("any") : Member(StreamPackage, name + (name.EndsWith('e') ? "r" : "er"));
    }

    /// <summary>Whether an operation is one on a stream that reads or changes it: a call, which stands in order with every other.</summary>
    private static bool IsStreamCall(IrIntrinsic operation) => operation.Op != IrIntrinsicOp.StreamRestrict && IrStreams.Operations.Contains(operation.Op);

    /// <summary>An operation on a stream, or <see langword="null"/> for any other.</summary>
    private GoExpr? StreamOperation(IrIntrinsic operation) {
      if (operation.Op == IrIntrinsicOp.StreamRestrict)
        return new GoCall(this.TypeOf(operation.Type), [this.Expression(operation.Arguments[0])]) { Type = operation.Type };

      var helper = operation.Op switch {
        IrIntrinsicOp.StreamRead => GoHelpers.ReadStream,
        IrIntrinsicOp.StreamReadExact => GoHelpers.ReadStreamFully,
        IrIntrinsicOp.StreamWrite => GoHelpers.WriteStream,
        IrIntrinsicOp.StreamSeek => GoHelpers.SeekStream,
        IrIntrinsicOp.StreamPos => GoHelpers.StreamPosition,
        IrIntrinsicOp.StreamLen => GoHelpers.StreamLength,
        IrIntrinsicOp.StreamFlush => GoHelpers.FlushStream,
        IrIntrinsicOp.StreamClose => GoHelpers.CloseStream,
        _ => null
      };
      // Go passes a stream that can do more as one that can do less by itself.
      return helper is null ? null
        : this.CallFile(helper, operation.Type, this.Operands([.. operation.Arguments.Select(argument => argument is IrIntrinsic { Op: IrIntrinsicOp.StreamRestrict, Arguments: [var whole] } ? whole : argument)]));
    }

  }

}
