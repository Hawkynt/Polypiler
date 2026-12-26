using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The arrays a view, a pin or a closure keeps beside the variable (#3386, #3474). A variable with a
  /// view has a buffer and a captured one a cell, which is enough while nothing else holds the array.
  /// Where another place, a call or a caller does and the array changes, it is shared, and its
  /// <c>ply_Arr</c> is the buffer of its views.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>The arrays with a view or a pin that is more than an operand of a fill or a copy.</summary>
    private readonly HashSet<IrLocal> _viewedLocals = new(ReferenceEqualityComparer.Instance);

    /// <summary>The views an operation makes, uses and drops.</summary>
    private readonly HashSet<IrExpr> _droppedViews = new(ReferenceEqualityComparer.Instance);

    /// <summary>The arrays one of whose views outlives the expression that makes it.</summary>
    private readonly HashSet<IrLocal> _keptViews = new(ReferenceEqualityComparer.Instance);

    /// <summary>The views something may be stored through.</summary>
    private readonly HashSet<IrExpr> _storedViews = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables a closure captures, of the whole module.</summary>
    private readonly HashSet<IrLocal> _capturedLocals = new(ReferenceEqualityComparer.Instance);

    /// <summary>The parameters a call of the module gives an array.</summary>
    private readonly HashSet<IrLocal> _passedParameters = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a view may outlive the function that makes it: a field, a global, a collection or a closure keeps one.</summary>
    private bool _viewsEscape;

    /// <summary>Whether anything is stored through a view or a pointer.</summary>
    private bool _viewsWritten;

    /// <summary>Finds what views and closures keep, before the places are joined.</summary>
    private void AnalyzeKeptArrays(IrModule module) {
      var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
      var statements = module.Functions.SelectMany(function => Blocks(function.Body)).SelectMany(block => block.Statements).ToList();
      this._capturedLocals.UnionWith(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures));
      this._viewsEscape = module.Types.OfType<IrStructType>().SelectMany(type => type.Fields)
        .Concat(module.Types.OfType<IrClassType>().SelectMany(type => type.Fields)).Select(field => field.Type)
        .Concat(module.Globals.Select(global => global.Type))
        .Concat(this._capturedLocals.Select(local => local.Type))
        .Concat(nodes.Where(node => node.Type.IsCollection).Select(node => node.Type.Element!))
        .Any(IsViewType);
      this._viewsWritten = statements.OfType<IrStore>().Any(store => store.Array.Type.IsView) || nodes.Any(WritesThroughView);

      this._droppedViews.UnionWith(nodes.Select(ViewedOnTheSpot).OfType<IrExpr>());
      foreach (var node in nodes.Where(node => !this._droppedViews.Contains(node)))
        if (ViewedArray(node) is { } array && ArrayOf(array) is IrLocalRef { Local: var local })
          this._viewedLocals.Add(local);
      foreach (var statement in statements)
        foreach (var expression in IrTree.Expressions(statement)) {
          var isKept = statement is IrDeclare or IrAssign or IrGlobalAssign or IrFieldStore or IrReturn or IrYield;
          this.FindKeptViews(expression, isKept, isKept || statement is IrStore);
        }
    }

    private static bool IsViewType(IrType type) => type.IsView || type.IsMemory || type.IsPointer || type.IsOptional && IsViewType(type.Underlying!);

    private static bool WritesThroughView(IrExpr node) => node switch {
      IrStep { Target: IrArrayLoad { Array.Type.IsView: true } } => true,
      IrIntrinsic { Op: IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.PointerStore } => true,
      IrIntrinsic { Op: IrIntrinsicOp.ViewFill } => FilledOnTheSpot(node) is null,
      IrIntrinsic { Op: IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } store => IrViews.IsEndianOnView(store),
      _ => false
    };

    /// <summary>The array a view or a pin is made of, or <see langword="null"/>.</summary>
    private static IrExpr? ViewedArray(IrExpr node)
      => node is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Pin, Arguments: [{ Type.IsArray: true } array, ..] } ? array : null;

    /// <summary>Notes the views within an expression that are kept, and those something may be stored through.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="isKept">Whether a view that is its value outlives the statement.</param>
    /// <param name="isStoredInto">Whether something may be stored through a view that is its value.</param>
    private void FindKeptViews(IrExpr expression, bool isKept, bool isStoredInto) {
      if (ViewedArray(expression) is { } array) {
        if (isKept && ArrayOf(array) is IrLocalRef { Local: var local })
          this._keptViews.Add(local);
        if (isStoredInto && expression.Type.Kind is not (IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory))
          this._storedViews.Add(expression);
      }

      var operands = IrTree.Operands(expression);
      for (var index = 0; index < operands.Count; ++index) {
        var (keeps, stores) = expression switch {
          IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret or IrIntrinsicOp.PointerAdd or IrIntrinsicOp.PointerCast }
            or IrConditional or IrCoalesce or IrSome or IrUnwrap or IrBlockValue => (isKept, isStoredInto),
          IrIntrinsic intrinsic => (false, StoresThrough(intrinsic.Op, index)),
          IrArrayLoad => (false, isStoredInto),
          // A callee keeps a view only where one can be kept at all, or gives it back.
          IrCall or IrMethodCall or IrNew or IrInvoke => (this._viewsEscape || isKept && IsViewType(expression.Type), true),
          _ => (true, true)
        };
        this.FindKeptViews(operands[index], keeps, stores);
      }
    }

    /// <summary>Whether an operation stores through the view or the pointer at a position of its arguments.</summary>
    private static bool StoresThrough(IrIntrinsicOp op, int index) => op switch {
      IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy => index == 1,
      IrIntrinsicOp.ViewFill or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig or IrIntrinsicOp.PointerStore => index == 0,
      _ => false
    };

    /// <summary>
    /// Notes a view of an array: the array changes where something may be stored through it, and is seen through both
    /// unless the view is of a variable of its own, which has a buffer.
    /// </summary>
    private void JoinView(IrExpr view, IrExpr array, List<object> observed, List<object> changed) {
      var slots = Sources(array).Select(this.Slot).OfType<object>().ToList();
      foreach (var other in slots.Skip(1))
        this.JoinSlots(slots[0], other);
      if (this._viewsWritten && this._storedViews.Contains(view))
        changed.AddRange(slots);
      if (array is not IrLocalRef { Local: var local } || !local.Type.Element!.IsNumeric || this._capturedLocals.Contains(local))
        observed.AddRange(slots);
    }

    /// <summary>Whether a variable has a buffer or a cell unless it is shared.</summary>
    private bool IsKeptApart(object? place) => place is IrLocal local && (this._viewedLocals.Contains(local) || this._capturedLocals.Contains(local));

    /// <summary>
    /// The array parameters whose function works on a buffer or a cell of its own and changes it: the
    /// caller, another parameter or a closure that runs later would see the array as it was. An iterator runs later
    /// as a whole. A function
    /// only other scripts call takes their VBScript array and gives it back when it ends.
    /// </summary>
    private IEnumerable<object> KeptParameters(IrFunction function, HashSet<object> changed)
      => function.Parameters.Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters)).Where(parameter => this._passedParameters.Contains(parameter)
        && (IrSequences.IsIterator(function) || this._capturedLocals.Contains(parameter) || this._viewedLocals.Contains(parameter) && changed.Contains(parameter)));

    /// <summary>Whether a call sees an array both as its argument and through a view, a closure or a second name.</summary>
    private bool IsSeenTwice(IrExpr source, IReadOnlyList<IrExpr> arguments, IrLocal parameter, bool onlyRead) {
      if (source is IrLocalRef { Local: var local } && this.IsKeptApart(local)
          && (!onlyRead || this._capturedLocals.Contains(local) || this._viewsEscape || arguments.Any(argument => IsViewType(argument.Type))))
        return true;
      return this.IsKeptApart(parameter)
        && (source is IrGlobalRef || source is IrLocalRef { Local: var passed } && arguments.Count(argument => argument is IrLocalRef { Local: var other } && other == passed) > 1);
    }

    /// <summary>The buffer of the views of a shared array, which is its <c>ply_Arr</c>.</summary>
    private string EmitSharedBuffer(IrExpr array, StringBuilder pre, int indent) {
      this.Use(VBScriptHelpers.SharedBuffer);
      var element = array.Type.Element!;
      return $"{VBScriptHelpers.SharedBuffer}({this.EmitChangedHolder(array, pre, indent)}, {ElemKindCode(element)}, {element.Size.ToString(CultureInfo.InvariantCulture)})";
    }

  }

}
