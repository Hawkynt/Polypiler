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
/// indexed, so all rows of one type are one place. Lists and maps of arrays (#4528) are in classes as arrays of
/// strings are; one that goes where this does not follow is in the class of all such with elements of its type.
/// </content>
internal sealed partial class GoNullness {

  /// <summary>The name of the function the first values of the globals are written in.</summary>
  public const string Package = "the package";

  private static readonly Fact _elsewhere = new(null, null, -2, null);

  /// <summary>The place that stands for the class of a place, up to the one that stands for itself.</summary>
  private readonly Dictionary<Fact, Fact> _classes = [];

  private static bool IsStrings(IrType type) => type.IsArray && type.Element is { IsString: true };

  /// <summary>Whether a type is a list or a map that holds arrays.</summary>
  private static bool IsHolder(IrType type) => type.Kind is IrTypeKind.List or IrTypeKind.Map && type.Element is { IsArray: true };

  private static bool IsFollowed(IrType type) => IsStrings(type) || IsHolder(type);

  /// <summary>The place of what goes where this does not follow: one for the arrays of strings, one for the lists and maps of every type of array.</summary>
  private static Fact ElsewhereOf(IrType type) => IsHolder(type) ? new(null, null, -5, new Signature(type.Element!.ToString())) : _elsewhere;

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

  /// <summary>The place an array of strings, a list or a map comes from, or the expression that makes it; <see langword="null"/> for <c>null</c>, which is every array's.</summary>
  private Fact? OriginOf(string function, IrExpr array) => array switch {
    IrNull => null,
    IrInvoke => ElsewhereOf(array.Type),
    IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => new(null, null, -1, new Reference(array)),
    IrCollection made when IrCollections.Constructs(made.Op) => new(null, null, -1, new Reference(array)),
    IrBlockValue block => this.OriginOf(function, block.Value),
    IrRef reference => this.OriginOf(function, reference.Place),
    IrArrayLoad or IrCollection => ElsewhereOf(array.Type),
    _ => this.PlaceOf(function, array) ?? ElsewhereOf(array.Type)
  };

  /// <summary>The elements of the class of an array as a place; <see langword="null"/> where they are <c>string</c> whatever is stored.</summary>
  private Fact? ElementsOf(string function, IrExpr array)
    => IsStrings(array.Type) && this.OriginOf(function, array) is { } origin ? this.ElementsOf(origin) : null;

  /// <summary>The rows of a type, of whichever array of arrays.</summary>
  private static Fact RowsOf(IrType row) => new(null, null, -4, new Signature(row.ToString()));

  /// <summary>The arrays of a type that generators give, whichever they are.</summary>
  private static Fact YieldedOf(IrType array) => new(null, null, -6, new Signature(array.ToString()));

  /// <summary>The elements of an array as a place that may hold <c>null</c>: the rows of an array of arrays, those of <see cref="ElementsOf(string, IrExpr)"/> of any other.</summary>
  private Fact? StoredIn(string function, IrExpr array) => array.Type.Element is { IsArray: true } row ? RowsOf(row) : this.ElementsOf(function, array);

  /// <summary>The arrays a list or a map holds as a place that may hold <c>null</c> (#4528); <see langword="null"/> for a collection of anything else.</summary>
  private Fact? HeldIn(string function, IrExpr collection)
    => IsHolder(collection.Type) && this.OriginOf(function, collection) is { } origin ? this.ElementsOf(origin) : null;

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

  /// <summary>Joins the classes of the arrays of strings, and of the lists and maps of arrays, of a module.</summary>
  private void JoinArrays(IrModule module) {
    if (!HasFollowed(module))
      return;

    foreach (var function in module.Functions)
      this.JoinArrays(function.Name, function.Body, false);

    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer) {
        this.Flow(Package, initializer, Of(global));
        this.JoinNodes(Package, initializer);
      }
  }

  private static bool HasFollowed(IrModule module) => module.Functions.Any(function => IsFollowed(function.ReturnType)
    || IrTree.Nodes(function.Body).Any(node => IsFollowed(node.Type)) || function.Parameters.Any(parameter => IsFollowed(parameter.Type)))
    || module.Globals.Any(global => global.Initializer is { } initializer && IrTree.Nodes(initializer).Any(node => IsFollowed(node.Type)));

  /// <summary>An array of strings, a list or a map goes into a place; into none is where this does not follow.</summary>
  private void Flow(string function, IrExpr value, Fact? place) {
    if (IsFollowed(value.Type) && this.OriginOf(function, value) is { } origin)
      this.Join(place ?? ElsewhereOf(value.Type), origin);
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
        case IrGlobalAssign assignment:
          this.Flow(function, assignment.Value, Of(assignment.Global));
          break;
        case IrRefStore store:
          this.Flow(function, store.Value, this.Of(function, store.Reference));
          break;
        case IrReturn { Value: { } value } when !isLambda:
          this.Flow(function, value, this.ResultOf(function));
          break;
        case IrStore store:
          this.Flow(function, store.Value, null);
          break;
        case IrExprStmt:
          break;
        default:
          foreach (var value in IrTree.Expressions(statement))
            if (!(statement is IrForEachCollection && IsHolder(value.Type)))
              this.Flow(function, value, null);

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
      if (IsFollowed(local.Type))
        this.Join(this.Of(function, local), ElsewhereOf(local.Type));
  }

  /// <summary>Joins what the nodes of an expression do with the arrays of strings, the lists and the maps among their operands.</summary>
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
          this.Join(this.ResultOf(named.Name), ElsewhereOf(named.ReturnType));
          this.Elsewhere(named.Name, named.Parameters);
          break;
        default:
          // An operation on a list or a map leaves it where it is, and what it takes goes where this does not follow.
          foreach (var operand in IrTree.Operands(node).Skip(node is IrCollection { Arguments: [{ } collection, ..] } && IsHolder(collection.Type) ? 1 : 0))
            this.Flow(function, operand, null);

          break;
      }
  }

  /// <summary>The arguments of a call go to the parameters of the slot; those of a function the module does not have go elsewhere, and so does its result.</summary>
  private void Pass(string function, string called, IReadOnlyList<IrExpr> arguments, int first, IrType result) {
    var isKnown = this._byName.TryGetValue(called, out var target);
    for (var index = 0; index < arguments.Count; ++index) {
      var slot = new Fact(this.Slot(called), null, index + first, null);
      this.Flow(function, arguments[index], slot);
      if (IsFollowed(arguments[index].Type) && !(isKnown && index + first < target!.Parameters.Count))
        this.Join(slot, ElsewhereOf(arguments[index].Type));
    }

    if (!isKnown && IsFollowed(result))
      this.Join(this.ResultOf(called), ElsewhereOf(result));
  }

}
