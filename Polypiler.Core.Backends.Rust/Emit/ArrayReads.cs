using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Whether code only reads an array, or the rows of a list, so that a copy of it stays alike (#3166, #3170). It knows the places
/// that read - an element, the length, the source of a copy, a parameter a function of the module only reads - and takes every
/// other place for one that may write the array, keep it or hand it back.
/// </summary>
internal sealed class ArrayReads {

  private readonly IReadOnlyDictionary<string, IrFunction> _functions;
  private readonly HashSet<(string, int)> _asked;
  private readonly HashSet<IrLocal> _lists = [];
  private readonly HashSet<IrLocal> _arrays = [];

  private ArrayReads(IReadOnlyDictionary<string, IrFunction> functions, HashSet<(string, int)> asked) {
    this._functions = functions;
    this._asked = asked;
  }

  /// <summary>Whether an expression only reads the array a variable holds.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="array">The variable.</param>
  /// <param name="functions">The functions of the module by name.</param>
  public static bool Only(IrExpr expression, IrLocal array, IReadOnlyDictionary<string, IrFunction> functions) {
    var reads = new ArrayReads(functions, []);
    reads._arrays.Add(array);
    return reads.Reads(expression);
  }

  /// <summary>Whether a function only reads the rows of the lists some of its variables hold, itself and through what it calls.</summary>
  /// <param name="function">The function.</param>
  /// <param name="lists">The variables, lists of arrays.</param>
  /// <param name="functions">The functions of the module by name.</param>
  public static bool OnlyRows(IrFunction function, IReadOnlyList<IrLocal> lists, IReadOnlyDictionary<string, IrFunction> functions) {
    var reads = new ArrayReads(functions, []);
    reads._lists.UnionWith(lists);
    return reads.Body(function, true);
  }

  private bool Parameter(IrFunction function, int position) {
    if (!this._asked.Add((function.Name, position)))
      return true;

    var parameter = function.Parameters[position];
    if (parameter.IsReference)
      return false;

    var reads = new ArrayReads(this._functions, this._asked);
    (parameter.Type.IsList ? reads._lists : reads._arrays).Add(parameter);
    return reads.Body(function, false);
  }

  /// <summary>Whether a function only reads the arrays and the lists looked at, and every variable that comes to hold one.</summary>
  /// <param name="function">The function.</param>
  /// <param name="outermost">Whether the lists end with the function, unless they are its parameters: it may give one of them back then.</param>
  private bool Body(IrFunction function, bool outermost) {
    var statements = ArrayOwnership.Statements(function.Body).ToList();
    var nodes = IrTree.Nodes(function.Body).ToList();
    for (var changed = true; changed;) {
      changed = false;
      foreach (var statement in statements)
        changed |= statement switch {
          IrDeclare { Local: var local, Initializer: { } value } when this.Names(value) => this._arrays.Add(local),
          IrAssign { Local: var local, Value: var value } when this.Names(value) => this._arrays.Add(local),
          IrDeclare { Local: var local, Initializer: { } value } when this.Lists(value) => this._lists.Add(local),
          IrAssign { Local: var local, Value: var value } when this.Lists(value) => this._lists.Add(local),
          IrAssign { Local: var local, Value: IrLocalRef { Local: var other } } when this._lists.Contains(local) => this._lists.Add(other),
          IrForEachCollection { Element: { } element, Collection: var list } when this.Lists(list) => this._arrays.Add(element),
          _ => false
        };
      foreach (var node in nodes)
        changed |= node switch {
          IrBind bind when this.Names(bind.Value) => this._arrays.Add(bind.Local),
          // A list that takes such an array holds it as well: its rows must only be read, too.
          IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert, Arguments: [IrLocalRef { Local: var into }, .., var row] } when this.Names(row) => this._lists.Add(into),
          _ => false
        };
    }

    var givesBack = outermost && !function.Parameters.Any(this._lists.Contains);

    return statements.All(statement => statement switch {
      IrDeclare { Initializer: { } value } => this.Place(value),
      IrAssign { Value: var value } => this.Place(value),
      IrForEachCollection { Collection: var list } => this.Place(list),
      IrReturn { Value: { } value } when givesBack && this.Lists(value) => true,
      _ => IrTree.Expressions(statement).All(this.Reads)
    });
  }

  /// <summary>Whether an expression is a list looked at, or one of two of them.</summary>
  private bool Lists(IrExpr expression) => expression switch {
    IrLocalRef { Local: var local } => this._lists.Contains(local),
    // A list made of an array looked at holds it, `Shake([pub], n)` of asymmetric/hawk.js (#3170).
    IrCollection { Op: IrCollectionOp.ListOf } made => made.Arguments.Any(this.Names),
    IrConditional choice => this.Lists(choice.WhenTrue) || this.Lists(choice.WhenFalse),
    _ => false
  };

  /// <summary>Whether an expression is an array looked at: a variable of it, a row of a list, one of two, or a view of it.</summary>
  private bool Names(IrExpr expression) => expression switch {
    IrLocalRef { Local: var local } => this._arrays.Contains(local),
    IrCollection { Op: IrCollectionOp.ListGet } row => this.Lists(row.Arguments[0]),
    IrConditional choice => this.Names(choice.WhenTrue) || this.Names(choice.WhenFalse),
    IrBind bind => this.Names(bind.Value),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } view => this.Names(view.Arguments[0]),
    _ => false
  };

  /// <summary>Whether an expression in a place that only reads the array or list it may be reads it, and reads all else within.</summary>
  private bool Place(IrExpr expression) => expression switch {
    IrLocalRef => true,
    _ when !this.Names(expression) && !this.Lists(expression) => this.Reads(expression),
    IrConditional choice => this.Reads(choice.Condition) && this.Place(choice.WhenTrue) && this.Place(choice.WhenFalse),
    IrBind bind => this.Place(bind.Value),
    IrCollection { Op: IrCollectionOp.ListOf } made => made.Arguments.All(element => this.Names(element) ? this.Place(element) : this.Reads(element)),
    _ => this.First(expression)
  };

  /// <summary>Whether the first operand stands in a place that reads and the others hold nothing but reads.</summary>
  private bool First(IrExpr expression) {
    var operands = IrTree.Operands(expression);
    return this.Place(operands[0]) && operands.Skip(1).All(this.Reads);
  }

  /// <summary>Whether an expression, in a place that may do anything with its value, is no array or list looked at and holds nothing but reads of them.</summary>
  private bool Reads(IrExpr expression) {
    if (this.Names(expression) || this.Lists(expression))
      return false;

    if (expression is IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert, Arguments: [IrLocalRef, .., var row] } stored && this.Names(row))
      return stored.Arguments.Skip(1).All(this.Place);

    switch (expression) {
      case IrStep { Target: IrArrayLoad stepped } when this.Names(stepped.Array):
      case IrRef { Place: IrArrayLoad referred } when this.Names(referred.Array):
      case IrLambda lambda when lambda.Captures.Any(captured => this._arrays.Contains(captured) || this._lists.Contains(captured)):
        return false;
      case IrArrayLoad or IrArrayLength or IrIsNull:
      // A list copy of the array reads it, `Shake([pub], n)` where other calls pass lists of numbers (#3170, asymmetric/hawk.js).
      case IrCollection { Op: IrCollectionOp.ListFromArray }:
      case IrCollection {
        Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount or IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert
        or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListClear
      }:
      case IrIntrinsic {
        Op: IrIntrinsicOp.ArrayCopy or IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.ViewLength
        or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig
      }:
        return this.First(expression);
      case IrIntrinsic { Op: IrIntrinsicOp.ViewEqual } equal:
        return equal.Arguments.All(this.Place);
      case IrCall call:
        return call.Arguments.Select((argument, position) => (argument, position)).All(pair => !this.Names(pair.argument) && !this.Lists(pair.argument)
          ? this.Reads(pair.argument)
          : this.Place(pair.argument) && this._functions.TryGetValue(call.Function, out var callee) && pair.position < callee.Parameters.Count && this.Parameter(callee, pair.position));
      default:
        return IrTree.Operands(expression).All(this.Reads);
    }
  }

}
