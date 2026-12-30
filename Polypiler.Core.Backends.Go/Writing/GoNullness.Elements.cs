using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The elements of arrays of strings (#3123). Arrays that may be one share the type of their elements, so
/// every place an array is given to is in one class with the place it comes from, or with the expression that
/// makes it. What an array does that this does not follow - an operation of the library, a closure, another
/// collection - puts its class into that of <see cref="_elsewhere"/>, whose elements are Go's <c>string</c>.
/// A row of an array of arrays (#4523) needs no other type to be missing, only a check where it is measured or
/// indexed, so all rows of one type are one place.
/// </content>
internal sealed partial class GoNullness {

  /// <summary>The name of the function the first values of the globals are written in.</summary>
  public const string Package = "the package";

  private static readonly Fact _elsewhere = new(null, null, -2, null);

  /// <summary>The place that stands for the class of a place, up to the one that stands for itself.</summary>
  private readonly Dictionary<Fact, Fact> _classes = [];

  private static bool IsStrings(IrType type) => type.IsArray && type.Element is { IsString: true };

  private Fact ClassOf(Fact place) {
    while (this._classes.TryGetValue(place, out var parent))
      place = parent;

    return place;
  }

  private void Join(Fact first, Fact second) {
    var (one, other) = (this.ClassOf(first), this.ClassOf(second));
    if (one == other)
      return;

    if (one == _elsewhere)
      this._classes[other] = one;
    else
      this._classes[one] = other;
  }

  /// <summary>The place an array of strings comes from, or the expression that makes it; <see langword="null"/> for <c>null</c>, which is every array's.</summary>
  private Fact? OriginOf(string function, IrExpr array) => array switch {
    IrNull => null,
    IrInvoke => _elsewhere,
    IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => new(null, null, -1, new Reference(array)),
    IrBlockValue block => this.OriginOf(function, block.Value),
    IrRef reference => this.OriginOf(function, reference.Place),
    IrArrayLoad => _elsewhere,
    _ => this.PlaceOf(function, array) ?? _elsewhere
  };

  /// <summary>The elements of the class of an array as a place; <see langword="null"/> where they are <c>string</c> whatever is stored.</summary>
  private Fact? ElementsOf(string function, IrExpr array)
    => IsStrings(array.Type) && this.OriginOf(function, array) is { } origin ? this.ElementsOf(origin) : null;

  /// <summary>The rows of a type, of whichever array of arrays.</summary>
  private static Fact RowsOf(IrType row) => new(null, null, -4, new Signature(row.ToString()));

  /// <summary>The elements of an array as a place that may hold <c>null</c>: the rows of an array of arrays, those of <see cref="ElementsOf(string, IrExpr)"/> of any other.</summary>
  private Fact? StoredIn(string function, IrExpr array) => array.Type.Element is { IsArray: true } row ? RowsOf(row) : this.ElementsOf(function, array);

  private Fact? ElementsOf(Fact array) => this.ClassOf(array) is var root && root != _elsewhere ? new(null, null, -3, root) : null;

  private bool HoldsNulls(IrType type, Fact array) => IsStrings(type) && this.ElementsOf(array) is { } elements && this._facts.Contains(elements);

  /// <summary>Whether the elements of an array of strings may be <c>null</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="array">The array.</param>
  public bool HoldsNulls(string function, IrExpr array) => this.ElementsOf(function, array) is { } elements && this._facts.Contains(elements);

  /// <summary>Whether a variable or parameter of a function holds an array of strings that may be <c>null</c>.</summary>
  public bool HoldsNulls(string function, IrLocal local) => this.HoldsNulls(local.Type, this.Of(function, local));

  /// <summary>Whether a field of a class holds an array of strings that may be <c>null</c>.</summary>
  public bool HoldsNulls(IrField field) => this.HoldsNulls(field.Type, Of(field));

  /// <summary>Whether a global holds an array of strings that may be <c>null</c>.</summary>
  public bool HoldsNulls(IrGlobal global) => this.HoldsNulls(global.Type, Of(global));

  /// <summary>Whether a function gives an array of strings that may be <c>null</c>.</summary>
  public bool GivesNulls(IrFunction function) => this.HoldsNulls(function.ReturnType, this.ResultOf(function.Name));

  /// <summary>Joins the classes of the arrays of strings of a module.</summary>
  private void JoinArrays(IrModule module) {
    if (!HasStrings(module))
      return;

    foreach (var function in module.Functions)
      this.JoinArrays(function.Name, function.Body, false);

    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer) {
        this.Flow(Package, initializer, Of(global));
        this.JoinNodes(Package, initializer);
      }
  }

  private static bool HasStrings(IrModule module) => module.Functions.Any(function => IsStrings(function.ReturnType)
    || IrTree.Nodes(function.Body).Any(node => IsStrings(node.Type)) || function.Parameters.Any(parameter => IsStrings(parameter.Type)))
    || module.Globals.Any(global => global.Initializer is { } initializer && IrTree.Nodes(initializer).Any(node => IsStrings(node.Type)));

  /// <summary>An array of strings goes into a place.</summary>
  private void Flow(string function, IrExpr value, Fact place) {
    if (IsStrings(value.Type) && this.OriginOf(function, value) is { } origin)
      this.Join(place, origin);
  }

  private void JoinArrays(string function, IrBlock body, bool isLambda) {
    foreach (var statement in GoProvenNull.Statements(body)) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declaration:
          this.Flow(function, value, this.Of(function, declaration.Local));
          break;
        case IrAssign assignment:
          this.Flow(function, assignment.Value, this.Of(function, assignment.Local));
          break;
        case IrFieldStore store:
          this.Flow(function, store.Value, Of(store.Field));
          break;
        case IrRefStore store:
          this.Flow(function, store.Value, this.Of(function, store.Reference));
          break;
        case IrReturn { Value: { } value } when !isLambda:
          this.Flow(function, value, this.ResultOf(function));
          break;
        case IrStore store:
          this.Flow(function, store.Value, _elsewhere);
          break;
        case IrExprStmt:
          break;
        default:
          foreach (var value in IrTree.Expressions(statement))
            this.Flow(function, value, _elsewhere);

          if (statement is IrForEachCollection loop)
            this.Elsewhere(function, new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          else if (statement is IrForEachSequence sequence)
            this.Elsewhere(function, [sequence.Element]);

          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.JoinNodes(function, expression);
    }
  }

  private void Elsewhere(string function, IEnumerable<IrLocal> locals) {
    foreach (var local in locals)
      if (IsStrings(local.Type))
        this.Join(this.Of(function, local), _elsewhere);
  }

  /// <summary>Joins what the nodes of an expression do with the arrays of strings among their operands.</summary>
  private void JoinNodes(string function, IrExpr expression) {
    foreach (var node in Shallow(expression))
      switch (node) {
        case IrArrayLoad or IrArrayLength or IrIsNull or IrBlockValue or IrRef:
        case IrReferenceEquals { Left: IrNull } or IrReferenceEquals { Right: IrNull }:
          break;
        case IrBind bind:
          this.Flow(function, bind.Value, this.Of(function, bind.Local));
          break;
        case IrCall call:
          this.Pass(function, call.Function, call.Arguments, 0, call.Type);
          break;
        case IrNew creation:
          this.Pass(function, creation.Constructor.Function, creation.Arguments, 1, IrType.Void);
          break;
        case IrMethodCall call:
          this.Pass(function, call.Method.Function, call.Arguments, call.Target is null ? 0 : 1, call.Type);
          break;
        case IrLambda lambda:
          this.Elsewhere(function, lambda.Parameters);
          this.JoinArrays(function, lambda.Body, true);
          break;
        case IrFunctionRef or IrBoundMethod when this._byName.TryGetValue(node is IrBoundMethod bound ? bound.Method.Function : ((IrFunctionRef)node).Function, out var named):
          this.Join(this.ResultOf(named.Name), _elsewhere);
          this.Elsewhere(named.Name, named.Parameters);
          break;
        default:
          foreach (var operand in IrTree.Operands(node))
            this.Flow(function, operand, _elsewhere);

          break;
      }
  }

  /// <summary>The arguments of a call go to the parameters of the slot; those of a function the module does not have go elsewhere, and so does its result.</summary>
  private void Pass(string function, string called, IReadOnlyList<IrExpr> arguments, int first, IrType result) {
    var isKnown = this._byName.TryGetValue(called, out var target);
    for (var index = 0; index < arguments.Count; ++index) {
      var slot = new Fact(this.Slot(called), null, index + first, null);
      this.Flow(function, arguments[index], slot);
      if (IsStrings(arguments[index].Type) && !(isKnown && index + first < target!.Parameters.Count))
        this.Join(slot, _elsewhere);
    }

    if (!isKnown && IsStrings(result))
      this.Join(this.ResultOf(called), _elsewhere);
  }

}
