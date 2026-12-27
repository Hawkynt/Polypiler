using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>What <see cref="RowsHeldOnce"/> answered, by the type of the list.</summary>
    private readonly Dictionary<IrType, bool> _rowsHeldOnce = [];

    /// <summary>The views of the module made only to be copied into a new array, <c>new Uint8Array(row)</c> or <c>row.slice(0, 4)</c>.</summary>
    private HashSet<object>? _copiedViews;

    /// <summary>
    /// Whether nothing can tell the rows of the lists of a type from the arrays .NET shares with other places, so that a row a
    /// list in a list holds may be written where it stands, <c>roundKeys[round][0][i] = v</c> (#2852). Rust holds each row as a
    /// vector of its list, and copies it wherever another place takes it. So every row that goes into such a list must be
    /// new and named by nothing afterwards, and every row read from one must be read where it stands, or through a variable
    /// that no write of a row can part from it. Every other use, also one this does not know, counts as another place.
    /// </summary>
    private bool RowsHeldOnce(IrType list) {
      if (this._rowsHeldOnce.TryGetValue(list, out var known))
        return known;

      var writers = this.RowWriters(list);
      return this._rowsHeldOnce[list] = this._module.Functions.All(function => this.HoldsRowsOnce(function, list, writers));
    }

    /// <summary>Whether a value is a row a list of a type gives.</summary>
    private static bool IsRowOf(IrExpr value, IrType list)
      => value is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListRemoveLast, Arguments: [var from, ..] } && from.Type == list;

    /// <summary>The variables a function walks the rows of lists of a type with.</summary>
    private static HashSet<object> WalkedRows(IrFunction function, IrType list)
      => IrClosures.Within(function.Body).OfType<IrForEachCollection>().Where(loop => loop.Collection.Type == list).Select(loop => loop.Element)
        .OfType<object>()        .ToHashSet(ReferenceEqualityComparer.Instance);

    /// <summary>The functions that may write a row of a list of a type, themselves or through what they call.</summary>
    private HashSet<string> RowWriters(IrType list) {
      var writers = new HashSet<string>();
      for (var grown = true; grown;) {
        grown = false;
        foreach (var function in this._module.Functions.Where(function => !writers.Contains(function.Name)))
          if (this.WritesRows(function.Body, list, WalkedRows(function, list), writers))
            grown |= writers.Add(function.Name);
      }

      return writers;
    }

    /// <summary>Whether a block may write a row of a list of a type, itself or through what it calls; a call of a function value may.</summary>
    private bool WritesRows(IrBlock block, IrType list, HashSet<object> walked, HashSet<string> writers) {
      bool Row(IrExpr value) => IsRowOf(value, list) || value is IrLocalRef { Local: var local } && walked.Contains(local);
      return IrClosures.Within(block).Any(statement => statement is IrStore store && Row(store.Array)
        || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node switch {
          IrStep { Target: IrArrayLoad stepped } => Row(stepped.Array),
          IrInvoke => true,
          IrMethodCall method => Implementations(method, this._classes).Any(writers.Contains),
          IrCall call => writers.Contains(call.Function) || this._arrays.TryGetValue(call.Function, out var facts)
            && facts.MutableParameters.Any(index => index < call.Arguments.Count && Row(call.Arguments[index])),
          _ => false
        }));
    }

    /// <summary>Whether one function keeps to what <see cref="RowsHeldOnce"/> asks.</summary>
    private bool HoldsRowsOnce(IrFunction function, IrType list, HashSet<string> writers) {
      var statements = IrClosures.Within(function.Body).ToList();
      var walked = WalkedRows(function, list);
      foreach (var statement in statements) {
        switch (statement) {
          // A row taken by a variable: a copy, which only a write of a row while the variable lives parts from it.
          case IrDeclare { Local: var local, Initializer: { } value } declare when IsRowOf(value, list):
            if (After(function.Body, declare) is not { } following || !this.OnlyReadIn(function, local)
                || this.WritesRows(new IrBlock(Used(following, declare)), list, walked, writers))
              return false;
            break;
          case IrForEachCollection loop when loop.Collection.Type == list:
            if (!this.WalksRowsAlone(function, loop, list, writers))
              return false;
            break;
          case IrStore or IrExprStmt:
            break;
          default:
            if (IrTree.Expressions(statement).Any(root => IsRowOf(root, list)))
              return false;
            break;
        }

        foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
          if (IrTree.Operands(node).Any(operand => IsRowOf(operand, list) && !this.ReadsArray(node, operand, writers, []))
              || !this.TakesNewRows(function, statement, node, list) || !this.PassesLists(node, list))
            return false;
      }

      return true;
    }

    /// <summary>Whether a loop over the rows of a list either only reads its row, while nothing writes one, or is the only one to write rows.</summary>
    private bool WalksRowsAlone(IrFunction function, IrForEachCollection loop, IrType list, HashSet<string> writers)
      => !this.WritesRows(loop.Body, list, [], writers) && (loop.Element is null || this.OnlyReadIn(function, loop.Element, true));

    /// <summary>Whether a list of a type goes only where its rows can be followed: into an operation of a collection that neither copies nor compares rows, a variable, or a function that takes that type.</summary>
    private bool PassesLists(IrExpr node, IrType list) => node switch {
      IrCollection { Op: IrCollectionOp.ListFromArray } => node.Type != list,
      IrCollection { Op: IrCollectionOp.ListCopyToArray or IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero, Arguments: [var from, ..] }
        => from.Type != list,
      IrCall call => this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } callee
        ? call.Arguments.Select((argument, index) => (argument, index)).All(given => given.argument.Type != list || given.index < callee.Parameters.Count && callee.Parameters[given.index].Type == list)
        : call.Arguments.All(argument => argument.Type != list),
      IrIntrinsic or IrSequence or IrCursor or IrArraySequence or IrForeignCall => IrTree.Operands(node).All(operand => operand.Type != list),
      _ => true
    };

    /// <summary>Whether every row an operation puts into a list of a type is new and named by nothing afterwards.</summary>
    private bool TakesNewRows(IrFunction function, IrStmt statement, IrExpr node, IrType list) => node switch {
      IrCollection { Op: IrCollectionOp.ListOf } listed when listed.Type == list => listed.Arguments.All(row => this.IsNewRow(function, statement, row)),
      IrCollection { Op: IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert, Arguments: [var into, .., var row] } when into.Type == list
        => this.IsNewRow(function, statement, row),
      _ => true
    };

    /// <summary>Whether an array is made where it stands, or held by a variable that takes only such arrays, writes and reads them, and is named no more.</summary>
    private bool IsNewRow(IrFunction function, IrStmt statement, IrExpr row) {
      if (row is not IrLocalRef { Local: var local })
        return this.IsMade(row);

      var nodes = IrTree.Nodes(statement).ToList();
      return !function.Parameters.Contains(local) && nodes.Count(node => node is IrLocalRef other && ReferenceEquals(other.Local, local)) == 1
        && Moves.Holds(function.Body, statement) && Moves.IsLast(function.Body, statement, local)
        && ArrayOwnership.Statements(function.Body).All(other => other switch {
          IrDeclare declare when ReferenceEquals(declare.Local, local) => declare.Initializer is null || this.IsMade(declare.Initializer),
          IrAssign assign when ReferenceEquals(assign.Local, local) => this.IsMade(assign.Value),
          _ => true
        }) && this.OnlyReadIn(function, local, true, row);
    }

    /// <summary>Whether an expression makes an array that nothing else holds.</summary>
    private bool IsMade(IrExpr value) => value switch {
      IrNull or IrNewArray or IrCollection { Op: IrCollectionOp.ListCopyToArray } => true,
      IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.StrToCodeUnits or IrIntrinsicOp.ViewToArray } => true,
      IrConditional choice => this.IsMade(choice.WhenTrue) && this.IsMade(choice.WhenFalse),
      // A function whose every result is made in it, by an expression or in a variable it only reads and writes elements of.
      IrCall call => this._arrays.TryGetValue(call.Function, out var facts) && facts is { Result: ArrayHolder.Owned, CopiedResult: false }
        && this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } maker
        && ArrayOwnership.Statements(maker.Body).OfType<IrReturn>().All(result => result.Value switch {
          IrLocalRef { Local: var local } returned => !maker.Parameters.Contains(local) && this.OnlyReadIn(maker, local, true, returned)
            && ArrayOwnership.Statements(maker.Body).All(other => other is not IrDeclare { Initializer: { } initial } declare || !ReferenceEquals(declare.Local, local) || IsPlainlyMade(initial))
            && ArrayOwnership.Statements(maker.Body).All(other => other is not IrAssign assign || !ReferenceEquals(assign.Local, local) || IsPlainlyMade(assign.Value)),
          { } made => IsPlainlyMade(made),
          _ => false
        }),
      _ => false
    };

    /// <summary>Whether an expression is itself a new array, whatever a function it calls does.</summary>
    private static bool IsPlainlyMade(IrExpr value)
      => value is IrNewArray or IrCollection { Op: IrCollectionOp.ListCopyToArray } or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.StrToCodeUnits or IrIntrinsicOp.ViewToArray };

    /// <summary>
    /// Whether a function names an array variable only to read it - or, where <paramref name="written"/> says so, to write its
    /// elements - and gives it to no closure, no other variable and no other place.
    /// </summary>
    /// <param name="function">The function.</param>
    /// <param name="local">The variable.</param>
    /// <param name="written">Whether a write of an element is allowed.</param>
    /// <param name="given">The one reference that may give the array away, or <see langword="null"/>; every return may give it then.</param>
    private bool OnlyReadIn(IrFunction function, IrLocal local, bool written = false, IrExpr? given = null)
      => this.OnlyReadIn(function, local, written, given, [], []);

    private bool OnlyReadIn(IrFunction function, IrLocal local, bool written, IrExpr? given, HashSet<string> writers, HashSet<(string, int)> asked) {
      bool Names(IrExpr value) => value is IrLocalRef reference && ReferenceEquals(reference.Local, local);
      return IrClosures.Within(function.Body).All(statement => (statement is IrStore ? written || !Names(((IrStore)statement).Array)
            : given is not null && statement is IrReturn || IrTree.Expressions(statement).All(root => !Names(root)))
          && (statement is not IrStore store || !Names(store.Value))
          && IrTree.Expressions(statement).SelectMany(IrTree.Nodes).All(node => node switch {
            IrLambda lambda => !lambda.Captures.Any(captured => ReferenceEquals(captured, local)),
            IrStep { Target: IrArrayLoad stepped } => written || !Names(stepped.Array),
            _ => true
          } && IrTree.Operands(node).All(operand => !Names(operand) || ReferenceEquals(operand, given) || this.ReadsArray(node, operand, writers, asked, written))));
    }

    /// <summary>
    /// Whether an expression only reads the array one of its operands is, where it stands: an element, the length, a test for null, the
    /// source of a copy, or the argument of a function of the module that only reads the parameter, and writes no row meanwhile.
    /// </summary>
    private bool ReadsArray(IrExpr parent, IrExpr operand, HashSet<string> writers, HashSet<(string, int)> asked, bool written = false) {
      switch (parent) {
        case IrArrayLoad load:
          return ReferenceEquals(load.Array, operand);
        case IrArrayLength or IrIsNull:
          return true;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy:
          return ReferenceEquals(copy.Arguments[0], operand) || written;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig }:
          return written;
        case IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig }:
          return true;
        case IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view:
          this._copiedViews ??= this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>()
            .Where(node => node.Op == IrIntrinsicOp.ViewToArray).Select(node => ViewMade(node.Arguments[0])).ToHashSet(ReferenceEqualityComparer.Instance);
          return ReferenceEquals(view.Arguments[0], operand) && this._copiedViews.Contains(view);
        case IrCall call:
          var index = call.Arguments.ToList().FindIndex(argument => ReferenceEquals(argument, operand));
          return !writers.Contains(call.Function) && this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } callee
            && index >= 0 && index < callee.Parameters.Count && callee.Parameters[index].Type == operand.Type
            && (!asked.Add((call.Function, index)) || this.OnlyReadIn(callee, callee.Parameters[index], written, null, writers, asked));
        default:
          return false;
      }

      static object ViewMade(IrExpr view) => view is IrIntrinsic { Op: IrIntrinsicOp.Slice, Arguments: [var whole, ..] } ? ViewMade(whole) : view;
    }

  }

}
