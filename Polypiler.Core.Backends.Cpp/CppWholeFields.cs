using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The fields of type <c>f64</c> that hold whole numbers by the time a program runs (#4599), <c>this.pos++</c>: every store in the
/// module is a whole number of at most 32 bits, another such field, or one of these with a small constant added or
/// subtracted. At one a nanosecond no more than 2^48 of these operations run in three days, and 2^32 + 16 * 2^48 is below
/// 2^53, so such a field is a <c>std::int64_t</c>. The bound holds for all fields and variables together, as each operation
/// moves the farthest of them by its constant at most.
/// </summary>
internal sealed class CppWholeFields : CppMapper {

  /// <summary>The farthest from zero any of the fields gets.</summary>
  public const long Farthest = (1L << 32) + Most * (1L << 48);

  /// <summary>The largest constant a step adds or subtracts.</summary>
  private const long Most = 16;

  private readonly IReadOnlyDictionary<IrField, IrField> _fields;

  private CppWholeFields(IReadOnlyDictionary<IrField, IrField> fields) => this._fields = fields;

  /// <summary>Makes the fields of a module integers.</summary>
  /// <param name="module">The module.</param>
  /// <param name="fields">The new fields; none where the module has none.</param>
  /// <returns>The module, itself where it has none.</returns>
  public static IrModule Run(IrModule module, out IReadOnlySet<IrField> fields) {
    fields = new HashSet<IrField>(ReferenceEqualityComparer.Instance);
    var found = new Finder(module).Found();
    if (found.Count == 0 || !CppWordClasses.CanChange(module, found.Contains))
      return module;

    var changed = new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance);
    foreach (var field in found)
      changed.Add(field, field with { Type = IrType.I64 });
    fields = new HashSet<IrField>(changed.Values, ReferenceEqualityComparer.Instance);
    var mapper = new CppWholeFields(changed);
    return CppWordClasses.Run(module with { Functions = [.. module.Functions.Select(function => function with { Body = mapper.Block(function.Body) })] }, changed);
  }

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrFieldLoad load when this._fields.TryGetValue(load.Field, out var field) => new IrConvert(IrType.F64, new IrFieldLoad(load.Target, field) { Origins = load.Origins }),
    var other => other
  };

  protected override IrStmt Statement(IrStmt statement) {
    if (statement is not IrFieldStore store || !this._fields.TryGetValue(store.Field, out var field))
      return base.Statement(statement);

    IrExpr whole = CppWholeNumbers.Number(store.Value, CppWholeNumbers.NoConstants) is { } number ? new IrConst(IrType.I64, (long)number) : new IrConvert(IrType.I64, this.Value(store.Value), IrConversion.Trap);
    return new IrFieldStore(this.Value(store.Target), field, whole) { Origins = store.Origins };
  }

  /// <summary>A variable of a function: its number and the variable, which two functions may have alike.</summary>
  private readonly record struct Variable(int Function, IrLocal Local);

  /// <summary>A value in a function.</summary>
  private readonly record struct Given(int Function, IrExpr Value);

  /// <summary>Looks for the fields.</summary>
  private sealed class Finder(IrModule module) {

    private readonly Dictionary<string, double> _constants = CppWholeNumbers.Constants(module);
    private readonly IReadOnlyDictionary<string, CppFieldSteps.Step> _steps = CppFieldSteps.Of(module);

    /// <summary>What each variable is given.</summary>
    private readonly Dictionary<Variable, List<IrExpr>> _written = [];

    /// <summary>What each field is given.</summary>
    private readonly Dictionary<IrField, List<Given>> _stored = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables that may hold anything else, and the fields.</summary>
    private readonly HashSet<Variable> _otherVariables = [];

    private readonly HashSet<IrField> _otherFields = new(ReferenceEqualityComparer.Instance);

    public HashSet<IrField> Found() {
      var found = new HashSet<IrField>(ReferenceEqualityComparer.Instance);
      foreach (var type in module.Types.OfType<IrClassType>().Where(type => type is { IsRecord: false, IsLibrary: false, IsShape: false, HasValue: false }))
        foreach (var field in type.Fields.Where(field => field.Type == IrType.F64 && type.PropertyOf(field) is null && CppWordFacts.IsInternal(field.Visibility, field.Name)))
          this._stored.Add(field, []);
      if (this._stored.Count == 0)
        return found;

      foreach (var (index, function) in module.Functions.Index())
        this.Read(index, function);
      this.Settle();
      foreach (var (index, function) in module.Functions.Index())
        found.UnionWith(IrTree.Nodes(function.Body).Select(Converted).OfType<IrExpr>().SelectMany(tree => this.Fields(new(index, tree))));
      found.RemoveWhere(field => !this._stored[field].Any(this.IsMoved));
      // What one of them is given from another is one with it.
      for (var count = -1; count != found.Count;) {
        count = found.Count;
        found.UnionWith(found.SelectMany(field => this._stored[field]).SelectMany(this.Fields).ToList());
      }

      return found;
    }

    /// <summary>What a node converts to an integer.</summary>
    private static IrExpr? Converted(IrExpr node) => node switch {
      IrConvert { Type.IsInteger: true, Operand: { Type.Kind: IrTypeKind.F64 } number } => number,
      IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } number] } => number,
      _ => null
    };

    private bool IsWhole(IrField field) => this._stored.ContainsKey(field) && !this._otherFields.Contains(field);

    /// <summary>The fields of whole numbers a value is made of, through the variables it reads and the steps it takes.</summary>
    private IEnumerable<IrField> Fields(Given given) {
      var seen = new HashSet<IrLocal>();
      var open = new Stack<IrExpr>([given.Value]);
      while (open.TryPop(out var next)) {
        var field = next is IrFieldLoad load ? load.Field : next is IrCall call && this._steps.TryGetValue(call.Function, out var step) ? step.Field : null;
        if (field is not null && this.IsWhole(field))
          yield return field;
        else if (next is IrLocalRef { Local: var local }) {
          if (seen.Add(local) && this._written.TryGetValue(new(given.Function, local), out var values))
            foreach (var value in values)
              open.Push(value);
        } else if (next is IrBind or IrBinary { Type.Kind: IrTypeKind.F64 } or IrConditional { Type.Kind: IrTypeKind.F64 })
          foreach (var operand in IrTree.Operands(next))
            open.Push(operand);
      }
    }

    /// <summary>Whether a value is one with a constant added or subtracted, itself, in a choice or by the variable that holds it.</summary>
    private bool IsMoved(Given given) => IsSum(given.Value) || (given.Value is IrLocalRef { Local: var local } && this._written.TryGetValue(new(given.Function, local), out var values) && values.Any(IsSum));

    private static bool IsSum(IrExpr value) => value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } || (value is IrConditional choice && (IsSum(choice.WhenTrue) || IsSum(choice.WhenFalse)));

    private void Read(int index, IrFunction function) {
      var others = new HashSet<IrLocal>(function.Parameters);
      var nodes = IrTree.Nodes(function.Body).ToList();
      var blocks = nodes.Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Prepend(function.Body);
      foreach (var statement in blocks.SelectMany(IrBodies.Statements))
        switch (statement) {
          case IrFieldStore store:
            if (this._stored.TryGetValue(store.Field, out var stored))
              stored.Add(new(index, store.Value));
            break;
          case IrDeclare declaration:
            Give(declaration.Local, declaration.Initializer ?? new IrConst(declaration.Local.Type, 0));
            break;
          case IrAssign assignment:
            Give(assignment.Local, assignment.Value);
            break;
          default:
            others.UnionWith(CppDecidedConditions.Declared(statement));
            break;
        }

      foreach (var node in nodes)
        switch (node) {
          case IrBind bind:
            Give(bind.Local, bind.Value);
            break;
          case IrLambda lambda:
            others.UnionWith(lambda.Parameters);
            break;
          // A reference writes a place in a way no statement shows.
          case IrStep or IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast }:
            others.UnionWith(IrTree.Operands(node).OfType<IrLocalRef>().Select(place => place.Local));
            this._otherFields.UnionWith(IrTree.Operands(node).OfType<IrFieldLoad>().Select(place => place.Field));
            break;
        }

      this._otherVariables.UnionWith(others.Select(local => new Variable(index, local)));

      void Give(IrLocal local, IrExpr value) {
        if (!this._written.TryGetValue(new(index, local), out var values))
          this._written.Add(new(index, local), values = []);
        values.Add(value);
      }
    }

    /// <summary>Takes out what is given anything but a whole number, until nothing more is.</summary>
    private void Settle() {
      for (var count = -1; count != this._otherVariables.Count + this._otherFields.Count;) {
        count = this._otherVariables.Count + this._otherFields.Count;
        this._otherFields.UnionWith(this._stored.Where(pair => !pair.Value.All(this.IsWhole)).Select(pair => pair.Key));
        this._otherVariables.UnionWith(this._written.Where(pair => pair.Key.Local.Type == IrType.F64 && !this._otherVariables.Contains(pair.Key) && !pair.Value.All(value => this.IsWhole(new Given(pair.Key.Function, value)))).Select(pair => pair.Key).ToList());
      }
    }

    private bool IsWhole(Given given) {
      return Holds(given.Value);

      bool Holds(IrExpr value) => value switch {
        _ when CppWholeNumbers.Number(value, this._constants) is { } number => Math.Truncate(number) == number && Math.Abs(number) <= uint.MaxValue && !(number == 0 && double.IsNegative(number)),
        IrConvert { Operand.Type: { IsInteger: true, Bits: <= 32 } } => true,
        IrFieldLoad { Field: var field } => this.IsWhole(field),
        IrLocalRef { Local: var local } => new Variable(given.Function, local) is var variable && this._written.ContainsKey(variable) && !this._otherVariables.Contains(variable),
        IrBinary { Op: IrBinaryOp.Add } sum => (Holds(sum.Left) && this.IsSmall(sum.Right)) || (this.IsSmall(sum.Left) && Holds(sum.Right)),
        IrBinary { Op: IrBinaryOp.Subtract } difference => Holds(difference.Left) && this.IsSmall(difference.Right),
        IrBind bind => Holds(bind.Value),
        IrConditional choice => Holds(choice.WhenTrue) && Holds(choice.WhenFalse),
        _ => false
      };
    }

    private bool IsSmall(IrExpr amount) => CppWholeNumbers.Number(amount, this._constants) is { } number && Math.Truncate(number) == number && Math.Abs(number) <= Most;

  }

}
