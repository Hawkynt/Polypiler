using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The order and the number of evaluations (#3396). The writer turns an expression into statements
  /// before the current one, its prelude, and a text within it. The operands of a node run once each,
  /// from left to right, only where no prelude and no later operand changes what an earlier text reads,
  /// and where no text with an effect is written twice. An operand that breaks this is evaluated into a
  /// variable first, and the node is written with that variable in its place.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>Whether an expression changes something, remembered per node.</summary>
    private readonly Dictionary<IrExpr, bool> _effects = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions that change nothing but locals of their own, as far as asked; <see langword="false"/> while a function is looked at.</summary>
    private readonly Dictionary<string, bool> _quietFunctions = new(StringComparer.Ordinal);

    /// <summary>The node with the operands that have to be evaluated beforehand replaced by the variables that hold them.</summary>
    private IrExpr Ordered(IrExpr node, StringBuilder pre, int indent) {
      switch (node) {
        case IrStep { Target: IrArrayLoad load } step:
          return this.Order([load.Array, load.Index], _ => true, -1, pre, indent) is { } place ? step with { Target = IrTree.With(load, place) } : step;
        // These evaluate an operand into a variable before the next one, or only one of several.
        case IrStep or IrConditional or IrCoalesce or IrBlockValue or IrInvoke or IrStructNew or IrAsync or IrBinary or IrCollection { Op: IrCollectionOp.ListOf }:
        case IrIntrinsic when FilledOnTheSpot(node) is not null:
          return node;
      }

      var first = node is IrCollection or IrMethodCall { Target: not null } ? 0 : -1;
      return this.Order(IrTree.Operands(node), index => this.IsWrittenTwice(node, index), first, pre, indent) is { } operands ? IrTree.With(node, operands) : node;
    }

    /// <summary>A store with its array, its index and its value ordered: .NET checks the index after it has evaluated the value.</summary>
    private IrStore Ordered(IrStore store, StringBuilder pre, int indent)
      => this.Order([store.Array, store.Index, store.Value], _ => this.IsIndexedInPlace(store.Array), -1, pre, indent) is [var array, var index, var value]
        ? store with { Array = array, Index = index, Value = value }
        : store;

    /// <summary>The place of a structure a value is stored into, its indexes unchanged by the value's evaluation.</summary>
    private IrExpr OrderedPlace(IrExpr place, IrExpr value, StringBuilder pre, int indent) => place switch {
      IrArrayLoad load when this.Order([load.Array, load.Index, value], index => index < 2, 2, pre, indent) is [var array, var index, _] => IrTree.With(load, [array, index]),
      IrFieldLoad { Target.Type.IsStruct: true } load => IrTree.With(load, [this.OrderedPlace(load.Target, value, pre, indent)]),
      _ => place
    };

    /// <summary>
    /// Evaluates the operands that need it into variables, in their order; <see langword="null"/> where
    /// none does.
    /// </summary>
    /// <param name="operands">The operands, in the order they are evaluated.</param>
    /// <param name="isTwice">Whether the text of an operand is written twice.</param>
    /// <param name="settled">The operand the writer evaluates into a variable itself, before any text of the node runs, or -1.</param>
    /// <param name="pre">The prelude.</param>
    /// <param name="indent">The indentation.</param>
    private IrExpr[]? Order(IReadOnlyList<IrExpr> operands, Func<int, bool> isTwice, int settled, StringBuilder pre, int indent) {
      this.RefuseReplaced(operands);
      var held = this.Held(operands, isTwice, settled);
      if (held is null)
        return null;

      var pad = Indent(indent);
      var ordered = operands.ToArray();
      for (var index = 0; index < ordered.Length; ++index) {
        if (!held[index])
          continue;
        var type = ordered[index].Type;
        var text = this.EmitExpr(ordered[index], pre, indent);
        if (!IsTemporary(text)) {
          var name = this.NewTemp("ply_e");
          pre.Append(this.Store(type, name, text, pad));
          this.LeaveOnRaise(pre, pad);
          text = name;
        }

        var local = new IrLocal(text, type);
        this._locals[local] = text;
        ordered[index] = new IrLocalRef(local);
      }

      return ordered;
    }

    /// <summary>Refuses an array variable that a later operand gives another array: VBScript would read the later one, and a copy would take the stores into it.</summary>
    private void RefuseReplaced(IReadOnlyList<IrExpr> operands) {
      for (var index = 0; index < operands.Count; ++index)
        if (HoldsArray(operands[index].Type) && ArrayOf(operands[index]) is IrLocalRef { Local: var array } && operands.Skip(index + 1).Any(later => Writes(later).Contains(array)))
          this.ReportConstruct($"the array {array.Name} used beside an assignment that gives {array.Name} another one, which VBScript would read after it");
    }

    /// <summary>Which operands have to be evaluated beforehand, or <see langword="null"/> for none.</summary>
    private bool[]? Held(IReadOnlyList<IrExpr> operands, Func<int, bool> isTwice, int settled) {
      var hasEffect = operands.Any(this.HasEffect);
      if (!hasEffect && !operands.Where((operand, index) => isTwice(index) && CallsInText(operand)).Any())
        return null;

      var held = new bool[operands.Count];
      var hasPrelude = false;
      for (var index = operands.Count - 1; index >= 0; --index) {
        var operand = operands[index];
        var isDisturbed = Enumerable.Range(index + 1, operands.Count - index - 1).Any(later => this.Disturbs(operands[later], operand));
        held[index] = this.MayBeHeld(operand)
          && (index == settled ? hasPrelude && (isDisturbed || CallsInText(operand)) : isDisturbed || CallsInText(operand) && (hasPrelude && hasEffect || isTwice(index)));
        hasPrelude |= held[index] || !this.IsText(operand);
      }

      return held.Contains(true) ? held : null;
    }

    /// <summary>Whether a text is a variable of the writer's own, which nothing assigns again before the statement has run.</summary>
    private static bool IsTemporary(string text)
      => text.StartsWith("ply_", StringComparison.Ordinal) && text.All(sign => char.IsAsciiLetterOrDigit(sign) || sign == '_');

    /// <summary>
    /// Whether a variable may take the place of an operand. A copy of an array would take the stores
    /// into it, so only the result of a call, which has no other holder, is held.
    /// </summary>
    private bool MayBeHeld(IrExpr operand) => operand switch {
      IrConst or IrStrConst or IrConstRef => false,
      _ when HoldsArray(operand.Type) => operand is IrCall or IrMethodCall && !this.MayBeShared(operand),
      _ => !this._sequenceVariants || !operand.Type.IsVariant || CallsInText(operand)
    };

    /// <summary>Whether the text of an operand of a node is written twice.</summary>
    private bool IsWrittenTwice(IrExpr node, int index) => node switch {
      IrArrayLoad load => this.IsIndexedInPlace(load.Array),
      IrIntrinsic { Op: IrIntrinsicOp.StrSubstring, Arguments.Count: 2 } => true,
      IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnits, Arguments.Count: 1 } => true,
      IrIntrinsic { Op: IrIntrinsicOp.StrLastIndexOf, Arguments.Count: 2 } => index == 0,
      IrIntrinsic { Op: IrIntrinsicOp.EnumHasFlag } => index == 1,
      _ => false
    };

    /// <summary>Whether an array is indexed as a VBScript array, whose index is checked by a statement of its own.</summary>
    private bool IsIndexedInPlace(IrExpr array)
      => !array.Type.IsView && !this.MayBeShared(array) && !(array is IrLocalRef { Local: var local } && this._arrayBoxedLocals.Contains(local));

    /// <summary>Whether evaluating an expression changes anything a later one may read.</summary>
    private bool HasEffect(IrExpr expression) {
      if (this._effects.TryGetValue(expression, out var known))
        return known;
      return this._effects[expression] = expression is IrStep or IrBind or IrBlockValue || this.Acts(expression) || IrTree.Operands(expression).Any(this.HasEffect);
    }

    /// <summary>Whether a node, its operands aside, may change anything but a local it names.</summary>
    private bool Acts(IrExpr node) => node is IrInvoke or IrStep { Target: not IrLocalRef } || IsCall(node) && !(node is IrCall call && this.IsQuiet(call.Function));

    /// <summary>Whether a function only computes: it stores into its own locals alone and calls only functions that do so.</summary>
    private bool IsQuiet(string name) {
      if (this._quietFunctions.TryGetValue(name, out var known))
        return known;

      this._quietFunctions[name] = false;
      return this._quietFunctions[name] = this._functionMap.TryGetValue(name, out var function)
        && !function.IsAsync && !IrSequences.IsIterator(function)
        && IrSequences.Statements(function.Body).All(statement => statement is IrBlock or IrDeclare or IrAssign or IrExprStmt or IrIf or IrFor or IrWhile or IrDoWhile or IrSwitch or IrBreak or IrContinue or IrReturn)
        && IrTree.Nodes(function.Body).All(node => !this.Acts(node) && node is not (IrLambda or IrThrowExpression or IrBlockValue) && node.Type.Representation != IrType.Void);
    }

    /// <summary>Whether a node runs code of the module, or changes a collection, within the text it is written as.</summary>
    private static bool IsCall(IrExpr node) => node switch {
      IrCall or IrMethodCall or IrAwait => true,
      IrNew created => !IrExceptionClass.IsLibrary(created.Type.ClassType!),
      IrCollection collection => IrCollections.Mutates(collection.Op),
      _ => false
    };

    /// <summary>Whether the text of an expression may call something.</summary>
    private static bool CallsInText(IrExpr expression) => DirectExprNodes(expression).Any(IsCall);

    /// <summary>Whether an expression is written as a text alone, without a prelude.</summary>
    private bool IsText(IrExpr expression) {
      var isText = expression switch {
        _ when expression.Type.IsStruct => false,
        IrConst or IrStrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrNull or IrNone => true,
        IrBinary binary => binary.Op is not (IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) && !this.Disturbs(binary.Right, binary.Left),
        IrCall or IrNew when this.WritesBack(expression) => false,
        IrUnary or IrConvert or IrArrayLength or IrSome or IrCall or IrNew or IrVariantOf or IrVariantTagOf or IrVariantValue { IsTested: true } => true,
        IrNewArray made => !NeedsSet(made.Type.Element!),
        IrIntrinsic intrinsic => !IrViews.IsViewOperation(intrinsic.Op) && !IrPointers.IsPointerNode(intrinsic) && intrinsic.Op is < IrIntrinsicOp.EnumToString or > IrIntrinsicOp.EnumValues,
        _ => false
      };
      var operands = IrTree.Operands(expression);
      return isText && operands.All(this.IsText) && (expression is IrBinary || this.Held(operands, index => this.IsWrittenTwice(expression, index), -1) is null);
    }

    /// <summary>Whether evaluating one expression may change what the text of an earlier one gives.</summary>
    private bool Disturbs(IrExpr later, IrExpr earlier) {
      if (!this.HasEffect(later))
        return false;

      var written = Writes(later);
      var isCalling = DirectExprNodes(later).Any(node => this.Acts(node) || node is IrBlockValue block && AllStatements(block.Body).Any(this.Acts));

      bool IsChanged(IrLocal local) => written.Contains(local) || isCalling && (this._boxedLocals.Contains(local) || this._addrBoxedLocals.Contains(local));
      return Read(earlier).Any(node => node switch {
        IrLocalRef reference => IsChanged(reference.Local),
        IrBind bind => IsChanged(bind.Local),
        IrArrayLoad { Array: IrConstRef } => false,
        IrGlobalRef or IrFieldLoad or IrArrayLoad or IrCollection => isCalling,
        IrIntrinsic intrinsic => isCalling && !intrinsic.Type.IsView && intrinsic.Arguments.Any(argument => argument is not IrConstRef && (argument.Type.IsArray || argument.Type.IsView || argument.Type.IsPointer)),
        _ => false
      });
    }

    /// <summary>The locals evaluating an expression gives a value, in the statements inside it too.</summary>
    private static HashSet<IrLocal> Writes(IrExpr expression)
      => new(DirectExprNodes(expression).SelectMany(node => node is IrBlockValue block ? AllStatements(block.Body).SelectMany(Assigned) : Stepped(node)), ReferenceEqualityComparer.Instance);

    /// <summary>The nodes whose values the text of an expression reads: a step leaves its value in a variable of its own.</summary>
    private static IEnumerable<IrExpr> Read(IrExpr expression)
      => expression is IrStep ? [] : IrTree.Operands(expression).SelectMany(Read).Prepend(expression);

  }

}
