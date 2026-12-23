using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary><c>PLY4023</c>: a volatile access is resized; the message names the volatile type and the type it is cast to.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor VolatileResized = new("PLY4023", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.volatile.resize");

  /// <summary><c>PLY4024</c>: a bulk operation on a volatile view, or a pointer or view made from one without the qualifier.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor VolatileBulk = new("PLY4024", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.volatile.access");

  /// <summary>The operations that read or write a whole view at once, which a volatile view refuses: its accesses are single and in order.</summary>
  private static readonly HashSet<IrIntrinsicOp> _bulk = [IrIntrinsicOp.ViewCopy, IrIntrinsicOp.ViewTryCopy, IrIntrinsicOp.ViewFill, IrIntrinsicOp.ViewEqual, IrIntrinsicOp.ViewToArray];

  /// <summary>The operations that make a pointer or a view from another one, which keep its volatile qualifier.</summary>
  private static readonly HashSet<IrIntrinsicOp> _derived = [IrIntrinsicOp.ViewOf, IrIntrinsicOp.Slice, IrIntrinsicOp.Pin, IrIntrinsicOp.PointerAdd, IrIntrinsicOp.PointerCast, IrIntrinsicOp.Reinterpret];

  /// <summary>
  /// The rules of the volatile pointers and views (#146): no bulk operation touches a volatile view, no
  /// pointer or view made from a volatile one drops the qualifier, and none reads its elements at another
  /// width: neither a cast to another element nor an endian load or store, which reads bytes as a word.
  /// </summary>
  private static void Volatiles(IrModule module, List<Diagnostic> diagnostics) {
    foreach (var function in module.Functions) {
      foreach (var intrinsic in IrTree.Nodes(function.Body).OfType<IrIntrinsic>()) {
        if (_bulk.Contains(intrinsic.Op) && intrinsic.Arguments.FirstOrDefault(argument => argument.Type.IsVolatile) is { } bulk) {
          diagnostics.Add(VolatileBulk.At($"'{intrinsic.Op}' in '{function.Name}' cannot be applied to the volatile view {bulk.Type}; expand it to single volatile accesses"));
          continue;
        }

        if (IrViews.IsEndianOnView(intrinsic) && intrinsic.Arguments[0].Type.IsVolatile) {
          var word = intrinsic.Op is IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig ? intrinsic.Arguments[^1].Type : intrinsic.Type;
          diagnostics.Add(VolatileResized.At($"volatile access of {intrinsic.Arguments[0].Type} cannot be resized to {word}"));
          continue;
        }

        // A node without arguments is ill-typed, which the check of the intrinsics reports.
        if (!_derived.Contains(intrinsic.Op) || intrinsic.Arguments.Count == 0 || !intrinsic.Arguments[0].Type.IsVolatile)
          continue;

        var source = intrinsic.Arguments[0];
        if (!intrinsic.Type.IsVolatile)
          diagnostics.Add(VolatileBulk.At($"'{intrinsic.Op}' in '{function.Name}' drops the volatile qualifier of {source.Type}"));
        else if (intrinsic.Op is IrIntrinsicOp.PointerCast or IrIntrinsicOp.Reinterpret
          && Width(intrinsic.Type.Element!) is { } width && Width(source.Type.Element!) is { } original && width != original)
          diagnostics.Add(VolatileResized.At($"volatile access of {source.Type} cannot be resized to {intrinsic.Type}"));
      }
    }
  }

  /// <summary>The width of an element in bits; that of <c>void</c>, through which nothing is accessed, is none.</summary>
  private static int? Width(IrType element) => element == IrType.Void ? null : element.Bits;

}
