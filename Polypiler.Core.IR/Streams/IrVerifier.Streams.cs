using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary><c>PLY0170</c>: an operation on a stream needs a capability its type does not state.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor StreamCapability = new("PLY0170", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.stream.capability");

  /// <summary><c>PLY0171</c>: an operation moves values of another type through a stream than the stream's.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor StreamElement = new("PLY0171", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.stream.element");

  /// <summary>
  /// The rules of the streams of #378 (<c>docs/reference/streams.md</c>): every operation needs the capabilities
  /// <see cref="IrStreams.Requires"/> names of the type of its stream (PLY0170), moves values of the stream's own
  /// type (PLY0171) and reads or writes no volatile view, whose accesses are single (PLY4024). A stream over a
  /// view states no capability the view cannot give, and a restriction none its stream lacks.
  /// </summary>
  private static void Streams(IrModule module, List<Diagnostic> diagnostics) {
    foreach (var function in module.Functions)
      foreach (var operation in IrTree.Nodes(function.Body).OfType<IrIntrinsic>().Where(node => IrStreams.Operations.Contains(node.Op)))
        Stream(operation, diagnostics);
  }

  private static void Stream(IrIntrinsic operation, List<Diagnostic> diagnostics) {
    // An operation of another shape is ill-typed, which the check of the intrinsics reports.
    if (!IrOperators.Accepts(operation.Op, operation.Type, [.. operation.Arguments.Select(argument => argument.Type)]))
      return;

    var op = operation.Op;
    if (op == IrIntrinsicOp.StreamOver) {
      var view = operation.Arguments[0].Type;
      Missing(op, operation.Type.Capabilities & ~IrStreams.Over(view), $"the view {view} is read-only", diagnostics);
      Transfer(op, view.Element!, operation.Type, diagnostics);
      Single(op, view, diagnostics);
      return;
    }

    var stream = operation.Arguments[0].Type;
    var needed = op == IrIntrinsicOp.StreamRestrict ? operation.Type.Capabilities : IrStreams.Requires(op);
    Missing(op, needed & ~stream.Capabilities, $"stream type is {stream}", diagnostics);
    if (op == IrIntrinsicOp.StreamRestrict)
      Transfer(op, operation.Type.Element!, stream, diagnostics);
    else if (operation.Arguments is [_, { Type.IsView: true } values]) {
      Transfer(op, values.Type.Element!, stream, diagnostics);
      Single(op, values.Type, diagnostics);
    }
  }

  /// <summary>PLY0170 for each capability an operation needs and does not have, by its letter.</summary>
  private static void Missing(IrIntrinsicOp op, IrStreamCapabilities missing, string why, List<Diagnostic> diagnostics) {
    foreach (var letter in IrStreams.Letters(missing))
      diagnostics.Add(StreamCapability.At($"'{op}' needs capability '{letter}', {why}"));
  }

  /// <summary>PLY0171 when the values an operation moves are not of the stream's type.</summary>
  private static void Transfer(IrIntrinsicOp op, IrType values, IrType stream, List<Diagnostic> diagnostics) {
    if (values != stream.Element)
      diagnostics.Add(StreamElement.At($"'{op}' transfers {values} elements through a stream of {stream.Element}"));
  }

  /// <summary>PLY4024 for a view of volatile accesses, which a stream would read or write as a whole.</summary>
  private static void Single(IrIntrinsicOp op, IrType view, List<Diagnostic> diagnostics) {
    if (view.IsVolatile)
      diagnostics.Add(VolatileBulk.At($"'{op}' cannot be applied to the volatile view {view}; expand it to single volatile accesses"));
  }

}
