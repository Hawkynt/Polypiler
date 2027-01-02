using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The functions that run only as a part of the module's start, found once.</summary>
    private HashSet<string>? _startParts;

    /// <summary>
    /// The functions that run before anybody can hold a global array and that do no more with it than store into its elements, fill
    /// it, read its elements and ask for its length: the module's start, KD = [E[64], E[65]] of block/darkcrypt-dfc.js (#2668), and
    /// the functions only the start calls to fill tables, BuildFieldTables() of asymmetric/rainbow.js (#4830). None where something
    /// that may take the array as a whole runs before the last statement of the start that fills it, which could keep it half made.
    /// </summary>
    private List<IrFunction> FilledAtTheStart(IrGlobal global) {
      if (this._module.Functions.FirstOrDefault(function => function.Name == this._module.Initializer) is not { } start)
        return [];

      bool Itself(IrExpr target) => target is IrGlobalRef { Global: var other } && other == global;
      var parts = this._startParts ??= this.StartParts(start);
      var byName = this._module.Functions.Where(function => parts.Contains(function.Name)).ToDictionary(function => function.Name, StringComparer.Ordinal);
      // The functions of the start that fill the table, themselves or through another one.
      var filling = byName.Values.Where(function => IrClosures.Within(function.Body).Any(statement => Fills(statement, Itself))).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      for (var before = -1; before != filling.Count;) {
        before = filling.Count;
        filling.UnionWith(byName.Values.Where(function => IrTree.Nodes(function.Body).Any(Calls)).Select(function => function.Name));
      }

      bool Calls(IrExpr node) => node is IrCall call && filling.Contains(call.Function);
      // A loop is one statement: a later round of it may fill what an earlier one gave away.
      var statements = start.Body.Statements;
      var last = -1;
      for (var index = 0; index < statements.Count; ++index)
        if (IrClosures.Within(statements[index]).Any(statement => Fills(statement, Itself)) || IrTree.Nodes(statements[index]).Any(Calls))
          last = index;

      // What runs up to there: those statements, and the functions of the start they call.
      var run = new List<IrFunction>();
      var pending = new Stack<IrStmt>(statements.Take(last + 1));
      var reaching = this.Reaching(global);
      while (pending.TryPop(out var next))
        foreach (var node in IrTree.Nodes(next)) {
          if (node is IrInvoke)
            return [];
          foreach (var name in this.Callable(node))
            if (!byName.TryGetValue(name, out var part)) {
              if (reaching.Contains(name))
                return [];
            } else if (!run.Contains(part)) {
              run.Add(part);
              pending.Push(part.Body);
            }
        }

      run.Add(start);
      return run.All(function => TouchesElementsOnly(function, Itself)) ? run : [];
    }

    /// <summary>Whether a statement fills a table: gives it its array, stores into an element or steps one, fills it whole or copies into it.</summary>
    private static bool Fills(IrStmt statement, Func<IrExpr, bool> itself) => statement switch {
      IrGlobalAssign assign => itself(new IrGlobalRef(assign.Global)),
      IrStore store when itself(store.Array) => true,
      // A part of another table copied into it, LOW = STREAM.slice(0, 3) of block/darkcrypt-cobra128576.js, fills it too (#2713).
      IrExprStmt { Expression: IrIntrinsic intrinsic } when FilledWhole(intrinsic) is { } whole && itself(whole) => true,
      _ => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrStep { Target: IrArrayLoad { Array: var stepped } } && itself(stepped))
    };

    /// <summary>The array an intrinsic fills, <c>PAD.fill(0)</c> of block/darkcrypt-ideanxt.js, or copies into.</summary>
    private static IrExpr? FilledWhole(IrIntrinsic intrinsic) => intrinsic switch {
      { Op: IrIntrinsicOp.ViewFill, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] }, _] } => whole,
      { Op: IrIntrinsicOp.ArrayCopy, Arguments: [_, _, var into, _, _] } => into,
      _ => null
    };

    /// <summary>Whether a function names a table only by its elements and its length, or to fill it; a closure, which may run later, does not name it.</summary>
    private static bool TouchesElementsOnly(IrFunction function, Func<IrExpr, bool> itself) {
      return !IrTree.Nodes(function.Body).OfType<IrLambda>().Any(lambda => IrTree.Nodes(lambda.Body).Any(itself))
        && ArrayOwnership.Statements(function.Body).All(statement => {
          var filled = statement is IrExprStmt { Expression: IrIntrinsic intrinsic } ? FilledWhole(intrinsic) : statement is IrStore store ? store.Array : null;
          return IrTree.Expressions(statement).All(expression => ReferenceEquals(expression, filled) || !itself(expression) && ByElement(expression, filled));
        });

      bool ByElement(IrExpr expression, IrExpr? filled)
        => IrTree.Nodes(expression).All(node => node is IrArrayLength || IrTree.Operands(node).All(operand => !itself(operand) || ReferenceEquals(operand, filled) || node is IrArrayLoad load && ReferenceEquals(load.Array, operand)));
    }

    /// <summary>
    /// The functions that run only while the module loads, or that change nothing when they run again: every call of one is in the
    /// start or in another of them. A method or a constructor, a function taken as a value or called by a closure, and one that waits
    /// or gives its values one by one may run later; so may a public one, which counts only where it repeats itself (<see cref="Repeats"/>).
    /// </summary>
    private HashSet<string> StartParts(IrFunction start) {
      var nodes = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
      var elsewhere = nodes.OfType<IrFunctionRef>().Select(reference => reference.Function)
        .Concat(nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body)).OfType<IrCall>().Select(call => call.Function))
        .Concat(this._module.Globals.Where(global => global.Initializer is not null).SelectMany(global => IrTree.Nodes(global.Initializer!)).OfType<IrCall>().Select(call => call.Function))
        .Concat(this._classes.SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))))
        .ToHashSet(StringComparer.Ordinal);
      var parts = this._module.Functions.Where(function => function != start && !elsewhere.Contains(function.Name) && (!function.IsPublic || function.Parameters.Count == 0)
        && !ArrayOwnership.Statements(function.Body).Any(statement => statement is IrYield or IrYieldBreak or IrYieldFrom)
        && !IrTree.Nodes(function.Body).Any(node => node is IrAwait)).ToDictionary(function => function.Name, StringComparer.Ordinal);
      for (var before = -1; before != parts.Count;) {
        before = parts.Count;
        foreach (var call in this._module.Functions.Where(function => function != start && !parts.ContainsKey(function.Name)).SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().ToList())
          parts.Remove(call.Function);
        foreach (var function in parts.Values.Where(function => function.IsPublic && !this.Repeats(function, start, parts)).ToList())
          parts.Remove(function.Name);
      }

      return [.. parts.Keys];
    }

    /// <summary>
    /// Whether a function anybody may call once more after the module's start leaves every table as it is, BuildFieldTables of
    /// asymmetric/rainbow.js, public as every function of a file without exports. It takes nothing and computes from constants and
    /// tables; nothing else stores into the tables it fills, and it reads one only behind its last statement that stores into it.
    /// Every store then depends on what no run changes, or on a table already given the values it had, so each run gives the same.
    /// </summary>
    private bool Repeats(IrFunction function, IrFunction start, Dictionary<string, IrFunction> parts) {
      var run = this.WithCallees([function]);
      if (!run.All(ComputesOnly))
        return false;

      var globals = run.SelectMany(other => IrTree.Nodes(other.Body)).OfType<IrGlobalRef>().Select(reference => reference.Global).Distinct().ToList();
      var others = this._module.Functions.Where(other => other != start && !parts.ContainsKey(other.Name)).ToList();
      return globals.All(global => {
        bool Itself(IrExpr target) => target is IrGlobalRef { Global: var other } && other == global;
        bool Filling(IrFunction other) => IrClosures.Within(other.Body).Any(statement => Fills(statement, Itself));
        if (!global.Type.IsArray || !run.Append(start).All(other => TouchesElementsOnly(other, Itself)) || !this.OnlyRead(Itself, others, []))
          return false;

        // Filled by the function alone: no other one stores into it, nor calls a function of this one that does.
        var fillers = run.Where(Filling).ToList();
        if (fillers.Count == 0) {
          // A table it only reads: complete before the start calls it first, and stored into by nothing else.
          var statements = start.Body.Statements.ToList();
          var first = statements.FindIndex(top => this.WithCallees(this.Called(top)).Contains(function));
          return !this._module.Functions.Any(other => other != start && Filling(other)) && statements.FindLastIndex(top => IrClosures.Within(top).Any(statement => Fills(statement, Itself))) < first;
        }

        if (this._module.Functions.Any(other => !run.Contains(other) && (Filling(other)
            || IrTree.Nodes(other.Body).OfType<IrCall>().Any(call => call.Function != function.Name && fillers.Any(filler => filler.Name == call.Function)))))
          return false;

        var steps = function.Body.Statements.Select(top => (Top: top, Called: this.WithCallees(this.Called(top)))).ToList();
        var last = steps.FindLastIndex(step => IrClosures.Within(step.Top).Any(statement => Fills(statement, Itself)) || step.Called.Any(Filling));
        return !steps.Take(last + 1).Any(step => step.Called.SelectMany(called => IrTree.Nodes(called.Body)).Concat(IrTree.Nodes(step.Top)).Any(node => node is IrArrayLoad { Array: var read } && Itself(read)));
      });
    }

    /// <summary>Some functions and every function of the module they call, themselves or through another.</summary>
    private List<IrFunction> WithCallees(IEnumerable<IrFunction> functions) {
      var run = functions.Distinct().ToList();
      for (var index = 0; index < run.Count; ++index)
        run.AddRange(this.Called(run[index].Body).Distinct().Where(called => !run.Contains(called)).ToList());
      return run;
    }

    /// <summary>The functions of the module a statement calls by name.</summary>
    private IEnumerable<IrFunction> Called(IrStmt statement)
      => IrTree.Nodes(statement).OfType<IrCall>().Select(call => this.FunctionsByName().GetValueOrDefault(call.Function)).OfType<IrFunction>();

    /// <summary>Whether a function only computes: it assigns its variables and stores elements, branches, loops and calls functions of the module.</summary>
    private static bool ComputesOnly(IrFunction function)
      => ArrayOwnership.Statements(function.Body).All(statement => statement is IrBlock or IrDeclare or IrAssign or IrStore or IrExprStmt or IrIf or IrWhile or IrDoWhile or IrFor or IrSwitch or IrReturn or IrBreak or IrContinue)
        && IrTree.Nodes(function.Body).All(node => node is IrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrArrayLoad or IrArrayLength or IrBinary or IrUnary or IrConvert or IrConditional or IrStep or IrBind or IrCall or IrNewArray
          || node is IrIntrinsic intrinsic && !IrStreams.Touches(intrinsic));

    /// <summary>The functions of the module an expression may run or hands out to be run.</summary>
    private IEnumerable<string> Callable(IrExpr node) => node switch {
      IrCall call => [call.Function],
      IrMethodCall method => Implementations(method, this._classes),
      IrNew creation => [creation.Constructor.Function],
      IrFunctionRef reference => [reference.Function],
      IrBoundMethod bound => Implementations(bound.Method, this._classes).Append(bound.Method.Function),
      _ => []
    };

    /// <summary>The functions of the module that name a global, themselves or through a function they may run; a call of a function value reaches any.</summary>
    private HashSet<string> Reaching(IrGlobal global) {
      var nodes = this._module.Functions.ToDictionary(function => function.Name, function => IrTree.Nodes(function.Body).ToList(), StringComparer.Ordinal);
      var callable = nodes.ToDictionary(pair => pair.Key, pair => pair.Value.SelectMany(this.Callable).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
      var reaching = nodes.Where(pair => pair.Value.Any(node => node is IrInvoke || node is IrGlobalRef { Global: var other } && other == global)).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
      for (var before = -1; before != reaching.Count;) {
        before = reaching.Count;
        reaching.UnionWith(callable.Where(pair => pair.Value.Overlaps(reaching)).Select(pair => pair.Key).ToList());
      }

      return reaching;
    }

  }

}
