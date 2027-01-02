using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Which arrays of a module may be <c>null</c>: an array variable, parameter or result that may is an
/// <c>Option</c> in Rust, every other one the slice or vector it always was. An array may be null where
/// the module tests it for null (the source's <c>int[]?</c>, its <c>?.</c> and <c>??</c>, a function's result too), where it is
/// given <c>null</c>, or a value that may be null; the facts are computed to their fixed point. Unlike
/// a reference to an object, an exported array parameter is not taken to be nullable unless the module
/// tests it: an array a caller passes is one.
/// </summary>
internal sealed class ArrayNullness {

  private readonly HashSet<(string Function, IrLocal Local)> _variables = [];
  private readonly HashSet<string> _results = new(StringComparer.Ordinal);
  private readonly HashSet<IrField> _fields = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrType> _lists = [];

  /// <summary>
  /// Whether a list type of arrays may hold null (#2455): the module puts a value that may be null into such a
  /// list - JavaScript's <c>new Array(n)</c> of arrays is a list of nulls - or tests an element of one for null.
  /// </summary>
  public bool ElementsMayBeNull(IrType list) => list.IsList && this._lists.Contains(list);

  /// <summary>Whether an array field of a class may hold null (#1422): the module gives it null, a value that may be null, or tests it for null - it is null until a constructor writes it.</summary>
  public bool MayBeNull(IrField field) => field.Type.IsArray && this._fields.Contains(field);

  /// <summary>Whether an array variable or parameter of a function may hold null.</summary>
  public bool MayBeNull(string function, IrLocal local) => this._variables.Contains((function, local));

  /// <summary>Whether a function may return a null array.</summary>
  public bool ReturnsNull(string function) => this._results.Contains(function);

  /// <summary>Whether an array value in a function may be null.</summary>
  public bool MayBeNull(string function, IrExpr value) => value switch {
    IrNull => true,
    IrLocalRef reference => this._variables.Contains((function, reference.Local)),
    IrBind bind => this._variables.Contains((function, bind.Local)),
    IrCall call => this._results.Contains(call.Function),
    IrMethodCall call => this._results.Contains(call.Method.Function),
    IrAwait { Operand: IrCall call } => this._results.Contains(call.Function),
    IrAwait { Operand: IrAsync { Op: IrAsyncOp.FromResult } result } => this.MayBeNull(function, result.Arguments[0]),
    IrAwait { Operand: IrAsync { Op: IrAsyncOp.WhenAll } } => false,
    IrConditional choice => this.MayBeNull(function, choice.WhenTrue) || this.MayBeNull(function, choice.WhenFalse),
    IrFieldLoad { Target.Type.IsObject: true } load => this._fields.Contains(load.Field),
    IrCollection { Op: IrCollectionOp.ListGet } element => this._lists.Contains(element.Arguments[0].Type),
    _ => false
  };

  /// <summary>Whether any array of the module may be null.</summary>
  public bool Any => this._variables.Count > 0 || this._results.Count > 0 || this._fields.Count > 0 || this._lists.Count > 0;

  /// <summary>The nullness of every array of a module.</summary>
  /// <param name="module">The module, its objects lowered to calls.</param>
  public static ArrayNullness Of(IrModule module) {
    var facts = new ArrayNullness();
    var byName = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var groups = SlotGroups.Of(module);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var function in module.Functions) {
        bool Add(IrLocal local) => facts._variables.Add((function.Name, local));
        foreach (var statement in Statements(function.Body)) {
          switch (statement) {
            case IrDeclare { Local.Type.IsArray: true, Initializer: { } value } declare when facts.MayBeNull(function.Name, value):
              changed |= Add(declare.Local);
              break;
            case IrAssign { Local.Type.IsArray: true } assign when facts.MayBeNull(function.Name, assign.Value):
              changed |= Add(assign.Local);
              break;
            case IrReturn { Value: { Type.IsArray: true } value } when facts.MayBeNull(function.Name, value):
              changed |= facts._results.Add(function.Name);
              break;
            case IrFieldStore { Field.Type.IsArray: true, Target.Type.IsObject: true } store when facts.MayBeNull(function.Name, store.Value):
              changed |= facts._fields.Add(store.Field);
              break;
            case IrForEachCollection { Element: { Type.IsArray: true } element, Collection.Type: var iterated } when facts.ElementsMayBeNull(iterated):
              // Each element of a list that may hold null is what the loop's variable holds (#2779).
              changed |= Add(element);
              break;
          }

          foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
            switch (node) {
              case IrIsNull { Value: IrLocalRef { Type.IsArray: true } tested }:
                changed |= Add(tested.Local);
                break;
              case IrIsNull { Value: IrBind { Local.Type.IsArray: true } bound }:
                changed |= Add(bound.Local);
                break;
              case IrIsNull { Value: IrFieldLoad { Type.IsArray: true, Target.Type.IsObject: true } tested }:
                changed |= facts._fields.Add(tested.Field);
                break;
              case IrIsNull { Value: IrCall { Type.IsArray: true } tested } when byName.ContainsKey(tested.Function):
                // The source tests what the function gives for null: it may give null.
                changed |= facts._results.Add(tested.Function);
                break;
              case IrIsNull { Value: IrMethodCall { Type.IsArray: true } tested } when byName.ContainsKey(tested.Method.Function):
                changed |= facts._results.Add(tested.Method.Function);
                break;
              case IrIsNull { Value: IrCollection { Op: IrCollectionOp.ListGet, Type.IsArray: true } tested }:
                changed |= facts._lists.Add(tested.Arguments[0].Type);
                break;
              case IrCollection { Type.IsList: true, Type.Element.IsArray: true } made when IrCollections.Constructs(made.Op) && Stored(made).Any(value => facts.MayBeNull(function.Name, value)):
                changed |= facts._lists.Add(made.Type);
                break;
              case IrCollection { Arguments: [{ Type.IsList: true, Type.Element.IsArray: true } list, ..] } changing when Stored(changing).Any(value => facts.MayBeNull(function.Name, value)):
                changed |= facts._lists.Add(list.Type);
                break;
              case IrBind { Local.Type.IsArray: true } bind when facts.MayBeNull(function.Name, bind.Value):
                changed |= Add(bind.Local);
                break;
              case IrCall call when byName.TryGetValue(call.Function, out var target):
                for (var index = 0; index < call.Arguments.Count && index < target.Parameters.Count; ++index)
                  if (target.Parameters[index].Type.IsArray && facts.MayBeNull(function.Name, call.Arguments[index]))
                    changed |= facts._variables.Add((target.Name, target.Parameters[index]));
                break;
              case IrMethodCall call when byName.TryGetValue(call.Method.Function, out var target):
                // The object is the first parameter; every other method of the slot takes what this one does (#3656).
                for (var index = 0; index < call.Arguments.Count && index + 1 < target.Parameters.Count; ++index)
                  if (target.Parameters[index + 1].Type.IsArray && facts.MayBeNull(function.Name, call.Arguments[index]))
                    changed |= facts._variables.Add((target.Name, target.Parameters[index + 1]));
                break;
            }
          }
        }
      }

      changed |= SlotGroups.Unify(groups, facts._results, facts._variables);
    }

    return facts;
  }

  /// <summary>Every statement of a block, those of its blocks and of the bodies of its lambdas among them (#2779).</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock body) {
    foreach (var statement in ArrayOwnership.Statements(body)) {
      yield return statement;
      foreach (var lambda in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>())
        foreach (var inner in Statements(lambda.Body))
          yield return inner;
    }
  }

  /// <summary>The values an operation on a list puts into it.</summary>
  private static IEnumerable<IrExpr> Stored(IrCollection operation) => operation.Op switch {
    IrCollectionOp.ListAdd => [operation.Arguments[1]],
    IrCollectionOp.ListInsert or IrCollectionOp.ListSet => [operation.Arguments[2]],
    IrCollectionOp.ListOf => operation.Arguments,
    _ => []
  };

}
