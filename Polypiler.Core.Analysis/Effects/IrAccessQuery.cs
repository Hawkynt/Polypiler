using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using ProvenanceFact = Polypiler.Core.Analysis.Provenance.Provenance;
using ProvenanceAnalysis = Polypiler.Core.Analysis.Provenance.ProvenanceAnalysis;

namespace Polypiler.Core.Analysis.Effects;

/// <summary>
/// The accesses of the operations of one function (ADR 0016 §1, #2216): for a statement or an expression at a point,
/// what each of its operations touches, with the allocation, the offset range from <see cref="RangeAnalysis"/>, the
/// size, the alignment and the faults. What the analysis cannot resolve is the worst case of its kind (§5): the whole
/// target, every fault the operation can raise.
/// <para>
/// The places are those of the effect summary (<see cref="IrEffectTable.Node"/>), node by node, so the union of the
/// accesses of a function, each widened to its whole target, gives the places of its summary
/// (<see cref="Summary"/>). An element of a managed array has an offset in elements from the start of the array; an
/// element of a view or through a pointer has none, since a view may start anywhere in its allocation.
/// </para>
/// </summary>
public sealed class IrAccessQuery {

  private readonly IrEffectTable _effects;
  private readonly RangeAnalysis _ranges;
  private readonly Dictionary<IrLocal, IrNewArray> _arrays = [];
  private ProvenanceAnalysis? _provenance;

  /// <summary>Prepares the accesses of a function of a module; the analyses run on the first query.</summary>
  /// <param name="module">The module, whose functions calls are summarised against.</param>
  /// <param name="function">The function, one of the module's.</param>
  public IrAccessQuery(IrModule module, IrFunction function) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(function);
    this.Function = function;
    this._effects = IrEffectQuery.Of(module);
    this._ranges = new RangeAnalysis(function);
    this.FindArrays();
  }

  /// <summary>The function.</summary>
  public IrFunction Function { get; }

  /// <summary>
  /// The accesses of a statement at the point before it: those of its expressions, operands first, then its own,
  /// then those of its blocks, each statement there at its own point.
  /// </summary>
  /// <param name="statement">The statement.</param>
  /// <param name="point">The point before it.</param>
  /// <returns>The accesses, in the order the operations run.</returns>
  public IReadOnlyList<IrAccess> Of(IrStmt statement, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(statement);
    var accesses = new List<IrAccess>();
    this.Statement(statement, point, accesses);
    return accesses;
  }

  /// <summary>The accesses of an expression evaluated at a point, operands first.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="point">The point it is evaluated at.</param>
  /// <returns>The accesses, in the order the operations run.</returns>
  public IReadOnlyList<IrAccess> Of(IrExpr expression, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(expression);
    var accesses = new List<IrAccess>();
    this.Expression(expression, point, Writes(expression), accesses);
    return accesses;
  }

  /// <summary>
  /// The places of accesses as an effect summary (ADR 0016 §4): each widened to its whole target, volatile kept;
  /// a variable of the function is no storage of the summary.
  /// </summary>
  /// <param name="accesses">The accesses.</param>
  /// <returns>The reads, the writes and the volatile places, and whether any may trap or may touch anything.</returns>
  public static IrEffects Summary(IEnumerable<IrAccess> accesses) {
    ArgumentNullException.ThrowIfNull(accesses);
    var (reads, writes, volatiles) = (new HashSet<IrPlace>(), new HashSet<IrPlace>(), new HashSet<IrPlace>());
    var (readsEverything, writesEverything, mayTrap) = (false, false, false);
    foreach (var access in accesses) {
      mayTrap |= access.Fault is not null;
      if (access.Target.Kind == IrPlaceKind.Local)
        continue;

      if (access.Target == IrAccess.Everything) {
        readsEverything |= access.Reads;
        writesEverything |= access.Writes;
        continue;
      }

      if (access.Reads)
        reads.Add(access.Target);
      if (access.Writes)
        writes.Add(access.Target);
      if (access.Volatile)
        volatiles.Add(access.Target);
    }

    return IrEffects.None with { Reads = reads, Writes = writes, Volatile = volatiles, ReadsEverything = readsEverything, WritesEverything = writesEverything, MayTrap = mayTrap };
  }

  private void Statement(IrStmt statement, ProgramPoint point, List<IrAccess> accesses) {
    // Operands that write a variable make the values of the later ones at the point unknown.
    var written = IrTree.Expressions(statement).Any(expression => Writes(expression));
    foreach (var expression in IrTree.Expressions(statement))
      this.Expression(expression, point, written, accesses);

    switch (statement) {
      case IrStore store:
        accesses.Add(this.Element(store.Array, store.Index, IrAccessMode.Write, point, written));
        break;
      case IrFieldStore { Target.Type.IsObject: true } store:
        accesses.Add(Field(store.Field, IrAccessMode.Write));
        break;
      case IrGlobalAssign assign:
        accesses.Add(Global(assign.Global, IrAccessMode.Write));
        break;
      case IrAssign assign:
        accesses.Add(Plain(new IrPlace(IrPlaceKind.Local, assign.Local.Name), IrAccessMode.Write));
        break;
      case IrDeclare declare:
        accesses.Add(Plain(new IrPlace(IrPlaceKind.Local, declare.Local.Name), IrAccessMode.Write));
        break;
      case IrFieldStore:
        // A field of a struct is part of where the struct is: what the summary of the store says.
        accesses.AddRange(Whole(this._effects.Statements([statement])));
        break;
      case IrWriteLine line when line.Value.Type.IsNumeric || line.Value.Type.IsString || line.Value.Type == IrType.Bool:
        accesses.AddRange(Whole(IrHostEffects.ConsoleOutput));
        break;
      case IrRefStore store:
        accesses.Add(IrAccess.Whole(new IrPlace(IrPlaceKind.Referent, store.Reference.Name), IrAccessMode.Write));
        break;
      case IrBlock or IrIf or IrWhile or IrDoWhile or IrFor or IrSwitch or IrTry or IrReturn or IrExprStmt or IrBreak or IrContinue or IrThrow or IrRethrow:
        break;
      default:
        // Whatever else a statement does itself - a line of an object, a loop over a sequence, a resource scope - is
        // what the summary of the whole statement says.
        accesses.AddRange(Whole(this._effects.Statements([statement])));
        break;
    }

    foreach (var block in IrTree.Blocks(statement))
      for (var index = 0; index < block.Statements.Count; ++index)
        this.Statement(block.Statements[index], new ProgramPoint(block, index), accesses);
  }

  private void Expression(IrExpr expression, ProgramPoint point, bool written, List<IrAccess> accesses) {
    // The body of a closure runs where the closure is called, not here.
    if (expression is not IrLambda)
      foreach (var operand in IrTree.Operands(expression))
        this.Expression(operand, point, written, accesses);

    switch (expression) {
      case IrArrayLoad { Array: IrConstRef }:
        // A table of the module is never written; reading it is no access, but its index is checked.
        break;
      case IrArrayLoad load:
        accesses.Add(this.Element(load.Array, load.Index, IrAccessMode.Read, point, written));
        break;
      case IrFieldLoad { Target.Type.IsObject: true } load:
        accesses.Add(Field(load.Field, IrAccessMode.Read));
        break;
      case IrFieldLoad:
        break;
      case IrGlobalRef reference:
        accesses.Add(Global(reference.Global, IrAccessMode.Read));
        break;
      case IrLocalRef reference:
        accesses.Add(Plain(new IrPlace(IrPlaceKind.Local, reference.Local.Name), IrAccessMode.Read));
        break;
      default:
        accesses.AddRange(Whole(this._effects.Node(expression)));
        break;
    }
  }

  /// <summary>
  /// An element of an array, a view or a pointer. A managed array always starts its allocation, so its index is the
  /// offset; a variable that holds one array the function makes and never writes again names that allocation and its
  /// length. A view or a pointer has no offset; its allocation is the one provenance proves, where it does.
  /// </summary>
  private IrAccess Element(IrExpr array, IrExpr index, IrAccessMode mode, ProgramPoint point, bool written) {
    var type = array.Type;
    var target = new IrPlace(IrPlaceKind.Elements, type.Element!.ToString());
    var alignment = type.Element!.Size is var size and > 0 && BitOperations.IsPow2(size) ? size : 1;
    var isVolatile = type.IsVolatile;
    if (isVolatile)
      mode = IrAccessMode.ReadWrite;

    if (!type.IsArray)
      return this.Viewed(target, mode, isVolatile, array, point, written, alignment);

    var allocation = array is IrLocalRef reference && this._arrays.TryGetValue(reference.Local, out var made) ? made : null;
    var length = allocation?.Length is IrConst constant ? constant.Value : (long?)null;
    var region = allocation is not null ? IrAccessRegion.Of(((IrLocalRef)array).Local.Name, allocation, length)
      : array is IrLocalRef held ? IrAccessRegion.Held(held.Local.Name) : IrAccessRegion.Unknown;
    var offset = written ? ValueRange.Unknown : this.Range(index, point);
    var inBounds = length is { } count && !offset.IsUnknown && !offset.IsEmpty && offset.Min >= 0 && offset.Max < count;
    if (length is { } known && !offset.IsUnknown && !offset.IsEmpty) {
      // A fault leaves the element untouched: the units touched lie within the array.
      var clamped = new ValueRange(Int128.Max(offset.Min, 0), Int128.Min(offset.Max, known - 1));
      offset = clamped.IsEmpty ? offset : clamped;
    } else if (length is { } whole && offset.IsUnknown) {
      offset = new ValueRange(0, whole - 1);
    }

    FaultKind? fault = (inBounds ? 0 : FaultKind.Bounds) | (allocation is not null ? 0 : FaultKind.Null);
    return new IrAccess(target, mode, isVolatile, region, offset, 1, alignment, fault == 0 ? null : fault);
  }

  private IrAccess Viewed(IrPlace target, IrAccessMode mode, bool isVolatile, IrExpr view, ProgramPoint point, bool written, int alignment) {
    var region = IrAccessRegion.Unknown;
    var mayBeNull = view.Type.IsPointer;
    if (!written && this.Provenance(view, point) is { IsUnknown: false, IsUnreachable: false } provenance) {
      if (provenance.Sites.Length == 1)
        region = IrAccessRegion.Of(provenance.Sites[0].Name, provenance.Sites[0].Node, provenance.Sites[0].Size);

      mayBeNull &= provenance.MayBeNull;
    }

    return new IrAccess(target, mode, isVolatile, region, ValueRange.Unknown, 1, alignment, FaultKind.Bounds | (mayBeNull ? FaultKind.Null : 0));
  }

  private static IrAccess Field(IrField field, IrAccessMode mode)
    => new(new IrPlace(IrPlaceKind.Field, field.Name), field.IsVolatile ? IrAccessMode.ReadWrite : mode, field.IsVolatile, IrAccessRegion.Unknown, ValueRange.Of(0), 1, 1, FaultKind.Null);

  private static IrAccess Global(IrGlobal global, IrAccessMode mode)
    => Plain(new IrPlace(IrPlaceKind.Global, global.Name), global.IsVolatile ? IrAccessMode.ReadWrite : mode) with { Volatile = global.IsVolatile };

  private static IrAccess Plain(IrPlace target, IrAccessMode mode) => new(target, mode, false, IrAccessRegion.Unknown, ValueRange.Of(0), 1, 1, null);

  /// <summary>The accesses a summary of one operation stands for: one per place, the whole target, every fault when it may trap.</summary>
  private static IEnumerable<IrAccess> Whole(IrEffects effects) {
    var fault = effects.MayTrap ? FaultKind.All : (FaultKind?)null;
    if (effects.ReadsEverything || effects.WritesEverything)
      yield return IrAccess.Whole(IrAccess.Everything, Mode(effects.ReadsEverything, effects.WritesEverything), fault);

    foreach (var place in effects.Reads.Union(effects.Writes).Distinct())
      yield return IrAccess.Whole(place, Mode(effects.Reads.Contains(place), effects.Writes.Contains(place)), fault, effects.Volatile.Contains(place));
  }

  private static IrAccessMode Mode(bool reads, bool writes) => reads && writes ? IrAccessMode.ReadWrite : writes ? IrAccessMode.Write : IrAccessMode.Read;

  private ValueRange Range(IrExpr value, ProgramPoint point) {
    try {
      return this._ranges.At(value, point);
    } catch (Exception exception) when (exception is ArgumentException or FactBudgetException or InvalidOperationException or NotSupportedException) {
      return ValueRange.Unknown;
    }
  }

  private ProvenanceFact? Provenance(IrExpr value, ProgramPoint point) {
    try {
      return (this._provenance ??= new ProvenanceAnalysis(this.Function)).At(value, point);
    } catch (Exception exception) when (exception is ArgumentException or FactBudgetException or InvalidOperationException or NotSupportedException) {
      return null;
    }
  }

  private static bool Writes(IrExpr expression) => TreeDataflow<ValueRange>.Writes(expression).Count > 0
    || IrTree.Nodes(expression).Any(node => node is IrRef { Place: IrLocalRef });

  /// <summary>The variables bound once to an array the function makes, and written nowhere else: each names its allocation.</summary>
  private void FindArrays() {
    var writes = new Dictionary<IrLocal, int>();
    var declared = new Dictionary<IrLocal, IrNewArray>();
    foreach (var statement in this.Function.Body.Statements) {
      foreach (var local in TreeDataflow<ValueRange>.Assigned(statement))
        writes[local] = writes.GetValueOrDefault(local) + 1;

      foreach (var node in IrTree.Nodes(statement)) {
        switch (node) {
          case IrRef { Place: IrLocalRef target }:
            writes[target.Local] = writes.GetValueOrDefault(target.Local) + 2;
            break;
          case IrLambda lambda:
            foreach (var captured in lambda.Captures)
              writes[captured] = writes.GetValueOrDefault(captured) + 2;
            break;
        }
      }

      foreach (var declare in Declarations(statement))
        if (declare.Initializer is IrNewArray array)
          declared[declare.Local] = array;
    }

    foreach (var parameter in this.Function.Parameters)
      writes[parameter] = writes.GetValueOrDefault(parameter) + 2;

    foreach (var (local, array) in declared)
      if (writes.GetValueOrDefault(local) == 1)
        this._arrays[local] = array;
  }

  private static IEnumerable<IrDeclare> Declarations(IrStmt statement) {
    if (statement is IrDeclare declare)
      yield return declare;

    foreach (var block in IrTree.Blocks(statement))
      foreach (var inner in block.Statements.SelectMany(Declarations))
        yield return inner;
  }

}
