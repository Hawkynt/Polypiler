using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The functions of a module that write nothing but what they made themselves (#3262): their own variables,
/// the elements of an array or a collection and the fields of an object they created and hold in a variable,
/// and, in a constructor, the fields of the object it makes. Nobody can see such a write before the function
/// returns, so a call of one is no effect for the operands beside it - the bytes a text of hexadecimal digits
/// gives, a test vector that keeps its values -, where the effect summaries of the IR, which do not tell
/// objects apart, name a write.
/// </summary>
internal sealed class CppConfinedWrites {

  private readonly Dictionary<string, IrFunction> _functions = new(StringComparer.Ordinal);
  private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);
  private readonly HashSet<string> _constructors;
  private readonly IrEffectTable _effects;

  /// <summary>Asks about the functions of a module.</summary>
  /// <param name="module">The module.</param>
  public CppConfinedWrites(IrModule module) {
    foreach (var function in module.Functions)
      this._functions[function.Name] = function;
    this._effects = IrEffectQuery.Of(module);
    this._constructors = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function)];
  }

  /// <summary>Whether a node is a call or a construction that writes nothing its caller can see.</summary>
  /// <param name="node">The node, its operands aside.</param>
  public bool Holds(IrExpr node) => node switch {
    IrCall call => !this._constructors.Contains(call.Function) && this.IsConfined(call.Function),
    IrNew { Type.ClassType.IsLibrary: false } creation => this.IsConfined(creation.Constructor.Function),
    _ => CppInPlace.Of(node) is { } lambda && this.OnlyWritesItsOwn(lambda.Locals, lambda.Body, null)
  };

  /// <summary>Whether a node only reads a container or makes a view, which the effect summaries take for the worst.</summary>
  /// <param name="node">The node, its operands aside.</param>
  public static bool IsRead(IrExpr node)
    => node is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.ViewLength or IrIntrinsicOp.ViewEqual or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.Reinterpret }
      || (node is IrCollection collection && !IrCollections.Mutates(collection.Op));

  private bool IsConfined(string name) {
    if (this._known.TryGetValue(name, out var known))
      return known;

    // A function that calls itself is taken for one that writes: nothing here needs recursion.
    this._known[name] = false;
    return this._known[name] = this._functions.TryGetValue(name, out var function)
      // The parameter of a constructor that receives the object it makes.
      && this.OnlyWritesItsOwn(function.Locals, function.Body, this._constructors.Contains(name) ? function.Parameters[0] : null);
  }

  private bool OnlyWritesItsOwn(IReadOnlyList<IrLocal> locals, IrBlock body, IrLocal? self) {
    if (CppInPlace.Closures(body).Any())
      return false;

    var statements = CppInPlace.Statements(body).ToList();
    // The lambdas called in place are part of the body, and so are their variables.
    var made = locals.Concat(IrTree.Nodes(body).Select(CppInPlace.Of).OfType<IrLambda>().SelectMany(lambda => lambda.Locals)).ToHashSet();
    foreach (var (local, value) in Given(statements))
      if (!IsNew(value))
        made.Remove(local);
    if (self is not null)
      made.Add(self);

    bool IsMade(IrExpr place) => place is IrLocalRef { Local: var local } && made.Contains(local);
    // What a writable view is made of, down to the array.
    IrExpr Viewed(IrExpr view) => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var part, ..] } ? Viewed(part) : view;
    bool Writes(IrExpr node) => node switch {
      IrBind or IrLambda => false,
      IrInvoke when CppInPlace.Of(node) is not null => false,
      IrStep { Target: IrLocalRef } => false,
      IrStep { Target: IrArrayLoad load } => !IsMade(load.Array),
      IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => !IsMade(copy.Arguments[2]),
      IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } store => !IsMade(store.Arguments[0]),
      IrIntrinsic { Op: IrIntrinsicOp.ViewCopy } copy => !IsMade(Viewed(copy.Arguments[1])),
      _ when IsRead(node) => false,
      IrCollection operation => !IsMade(operation.Arguments[0]),
      // The first statement of a constructor makes the part of the object its base class has.
      IrCall { Arguments: [var first, ..] } call when self is not null && this._constructors.Contains(call.Function) => !IsMade(first) || !this.IsConfined(call.Function),
      _ => this._effects.Node(node).WritesAnything && !this.Holds(node)
    };
    return !statements.Any(statement => statement switch {
      IrStore store => !IsMade(store.Array),
      IrFieldStore store => !IsMade(store.Target),
      IrGlobalAssign or IrWriteLine or IrRefStore or IrUsing or IrYield or IrYieldFrom or IrForEachSequence => true,
      _ => false
    }) && !IrTree.Nodes(body).Any(Writes);
  }

  /// <summary>What the statements and the expressions of a function give its variables; a loop over a collection gives them elements.</summary>
  private static IEnumerable<(IrLocal Local, IrExpr? Value)> Given(IReadOnlyList<IrStmt> statements) {
    foreach (var statement in statements) {
      switch (statement) {
        case IrDeclare declare:
          yield return (declare.Local, declare.Initializer);
          break;
        case IrAssign assign:
          yield return (assign.Local, assign.Value);
          break;
        case IrForEachCollection loop:
          foreach (var local in new[] { loop.Element, loop.Value }.OfType<IrLocal>())
            yield return (local, null);
          break;
        case IrTry attempt:
          foreach (var local in attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>())
            yield return (local, null);
          break;
      }

      foreach (var bind in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrBind>())
        yield return (bind.Local, bind.Value);
    }
  }

  /// <summary>Whether a value is an array, a collection or an object nobody else has.</summary>
  private static bool IsNew(IrExpr? value) => value is IrNewArray or IrNew or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }
    || (value is IrCollection operation && (IrCollections.Constructs(operation.Op) || operation.Op == IrCollectionOp.ListCopyToArray));

}
