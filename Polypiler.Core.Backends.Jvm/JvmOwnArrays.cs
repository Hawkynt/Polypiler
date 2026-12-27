using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The arrays nothing else names (#3699): new ones, those a function of the module has just made, and those a local
/// alone holds while its function fills them. A list of numbers made of such an array keeps it, any other array it copies.
/// </summary>
internal sealed class JvmOwnArrays {

  /// <summary>The functions every return of which gives an array nothing else names.</summary>
  private readonly HashSet<string> _makers = new(StringComparer.Ordinal);

  /// <summary>The lists that are the result of a function and made of the array of one of its locals.</summary>
  private readonly HashSet<IrExpr> _lastUses = new(ReferenceEqualityComparer.Instance);

  /// <summary>Finds the functions and the locals of a module.</summary>
  /// <param name="module">The module, as it is emitted.</param>
  public JvmOwnArrays(IrModule module) {
    var uses = module.Functions.Where(function => function.ReturnType.IsArray || function.ReturnType.IsList).Select(function => new Uses(function)).ToList();

    // From no function upwards: one that calls itself, or two that call each other, never count.
    var makers = uses.Where(function => function.Function.ReturnType.IsArray).ToList();
    while (makers.RemoveAll(maker => maker.Returned.All(value => this.IsOwn(value, maker)) && this._makers.Add(maker.Function.Name)) > 0) { }

    foreach (var function in uses.Where(function => !function.RunsAfterReturn))
      this._lastUses.UnionWith(function.Returned.Where(value => Source(value) is IrLocalRef source && this.IsOwn(source, function)));

    // What holds for a node in one function need not hold for the same node in another.
    var seen = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    if (this._lastUses.Count > 0)
      this._lastUses.ExceptWith(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => Source(node) is IrLocalRef && !seen.Add(node)).ToList());
  }

  /// <summary>Whether a list may keep the array it is made of.</summary>
  /// <param name="list">The operation that makes a list of an array.</param>
  /// <returns><see langword="true"/> where nothing else names the array.</returns>
  public bool Keeps(IrCollection list) => this._lastUses.Contains(list) || this.IsOwn(list.Arguments[0], null);

  /// <summary>Whether nothing else names an array; a local counts only where the uses of its function are given.</summary>
  private bool IsOwn(IrExpr array, Uses? function) => array switch {
    IrNewArray or IrCollection { Op: IrCollectionOp.ListCopyToArray } => true,
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.StrToCodeUnits } => true,
    IrCall call => this._makers.Contains(call.Function),
    IrConditional choice => this.IsOwn(choice.WhenTrue, function) && this.IsOwn(choice.WhenFalse, function),
    IrLocalRef reference => function?.Written(reference.Local) is { } values && values.All(value => this.IsOwn(value, function)),
    _ => false
  };

  /// <summary>The array a list is made of; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Source(IrExpr value) => value is IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var source] } ? source : null;

  /// <summary>What a function returns, and what it does with its locals of arrays.</summary>
  private sealed class Uses {

    private readonly Dictionary<IrLocal, List<IrExpr>> _written = [];

    /// <summary>The locals whose array something else may name.</summary>
    private readonly HashSet<IrLocal> _shared;

    public Uses(IrFunction function) {
      this.Function = function;
      this._shared = [.. function.Parameters];
      this.Visit(function.Body);
    }

    public IrFunction Function { get; }

    /// <summary>The values of the returns.</summary>
    public List<IrExpr> Returned { get; } = [];

    /// <summary>Whether the function has code that runs after a return has computed its value.</summary>
    public bool RunsAfterReturn { get; private set; }

    /// <summary>Every value written to a local; <see langword="null"/> where something else may name its array.</summary>
    public IReadOnlyList<IrExpr>? Written(IrLocal local) => this._shared.Contains(local) ? null : this._written.GetValueOrDefault(local);

    private void Visit(IrStmt statement) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declaration:
          this.Write(declaration.Local, value);
          break;
        case IrAssign assignment:
          this.Write(assignment.Local, assignment.Value);
          break;
        case IrStore store:
          this.Look(store.Array);
          this.Visit(store.Index);
          this.Visit(store.Value);
          break;
        case IrReturn { Value: { } value }:
          this.Returned.Add(value);
          this.Give(Source(value) ?? value);
          break;
        default:
          this.RunsAfterReturn |= statement is IrUsing or IrTry { Finally: not null };
          this._shared.UnionWith(Taken(statement));
          foreach (var expression in IrTree.Expressions(statement))
            this.Visit(expression);
          break;
      }

      foreach (var inner in JvmEmitter.Nested(statement))
        this.Visit(inner);
    }

    /// <summary>The locals a loop writes with what its collection holds too.</summary>
    private static IEnumerable<IrLocal> Taken(IrStmt statement) => statement switch {
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      IrForEachSequence loop => [loop.Element],
      _ => []
    };

    private void Write(IrLocal local, IrExpr value) {
      if (!this._written.TryGetValue(local, out var values))
        this._written.Add(local, values = []);
      values.Add(value);
      this.Visit(value);
    }

    /// <summary>Visits a value that leaves the function: a local alone gives up its array.</summary>
    private void Give(IrExpr value) {
      if (value is IrConditional choice) {
        this.Visit(choice.Condition);
        this.Give(choice.WhenTrue);
        this.Give(choice.WhenFalse);
      } else if (value is not IrLocalRef) {
        this.Visit(value);
      }
    }

    /// <summary>Visits an array or a view of one that is only read, written or measured here.</summary>
    private void Look(IrExpr array) {
      if (array is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } view) {
        this.Look(view.Arguments[0]);
        foreach (var bound in view.Arguments.Skip(1))
          this.Visit(bound);
      } else if (array is not IrLocalRef) {
        this.Visit(array);
      }
    }

    private void Visit(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference:
          this._shared.Add(reference.Local);
          break;
        case IrBind bind:
          this._shared.Add(bind.Local);
          this.Visit(bind.Value);
          break;
        case IrLambda lambda:
          this._shared.UnionWith(lambda.Captures);
          break;
        case IrArrayLoad load:
          this.Look(load.Array);
          this.Visit(load.Index);
          break;
        case IrArrayLength length:
          this.Look(length.Array);
          break;
        case IrIntrinsic intrinsic when intrinsic.Type.Representation is var type && (type == IrType.Void || type == IrType.Bool || type.IsNumeric || type.IsString):
          foreach (var argument in intrinsic.Arguments)
            this.Look(argument);
          break;
        default:
          foreach (var operand in IrTree.Operands(expression))
            this.Visit(operand);
          break;
      }
    }

  }

}
