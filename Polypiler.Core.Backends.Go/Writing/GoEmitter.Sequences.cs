using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Lazy sequences (#3686). A sequence is an iterator function of Go, iter.Seq[T]: called with yield, it gives
  // yield one value after another and stops where yield is false. An iterator function of the IR returns one, so every
  // enumeration runs its body anew. From Go 1.23 a loop over a sequence is a range clause; below, its body is the
  // function literal the sequence calls, and what leaves the loop is told as it is out of a try (GoEmitter.Exceptions.cs).
  private sealed partial class Writer {

    /// <summary>The parameter that takes the values of the iterator being written; <see langword="null"/> in any other function.</summary>
    private string? _yield;

    /// <summary>The type of the values of the iterator being written.</summary>
    private IrType _produced = IrType.Void;

    /// <summary>The sequence a loop runs through where it is made, which nothing else can reach.</summary>
    private IrExpr? _inPlace;

    /// <summary>What code that runs beside a suspended iterator may change, by the list and whether an element counts.</summary>
    private readonly Dictionary<(IrType List, bool Elements), bool> _changedBetween = [];

    /// <summary>Whether a function of the module opens or steps a cursor, once it was asked.</summary>
    private bool? _stepsCursors;

    /// <summary>The type of a sequence: <c>iter.Seq[T]</c>, and below Go 1.23 the function type that is.</summary>
    private GoExpr SequenceTypeOf(IrType element) => this.Has(GoCapabilities.RangeOverFunc)
      ? new GoInstance(Member("iter", "Seq"), [this.TypeOf(element)])
      : this.IteratorType("yield", element);

    private GoFuncType IteratorType(string yield, IrType element) => new([new GoField([yield], new GoFuncType([new GoField([], this.TypeOf(element))], [new GoField([], Name("bool"))]))], []);

    /// <summary>
    /// The body of an iterator function: the literal it returns. A parameter the body writes is a variable of the
    /// literal, so that every enumeration starts with the arguments of the call.
    /// </summary>
    private GoReturn Iterator(IrFunction function, List<GoStmt> body) {
      if (body.Count > 0 && body[^1] is GoReturn)
        body.RemoveAt(body.Count - 1);

      var own = function.Parameters.Where(parameter => this._read.Contains(parameter) && (Writes(function.Body, parameter) || this._shared.Contains(parameter) || WritesFields(function.Body, parameter)));
      return new GoReturn([new GoFuncLit(this.IteratorType(this._yield!, this._produced), new GoBlock([.. own.Select(parameter => Name(this.LocalName(parameter))).Select(name => new GoAssign([name], ":=", [name])), .. body]))]);
    }

    /// <summary>Whether a block writes a field of the struct a variable holds.</summary>
    private static bool WritesFields(IrBlock body, IrLocal local) {
      if (!local.Type.IsStruct)
        return false;

      bool IsPart(IrExpr place) => place is IrFieldLoad load ? IsPart(load.Target) : place is IrLocalRef holder && holder.Local == local;
      return IrTreeStatements(body).Any(statement => statement is IrFieldStore store && IsPart(store.Target))
        || IrTree.Nodes(body).Any(node => (node is IrStep step && IsPart(step.Target)) || (node is IrRef reference && IsPart(reference.Place)));
    }

    /// <summary>The last statement of the function that is written.</summary>
    private IrStmt? _last;

    /// <summary>Whether a statement is the last thing its iterator does, also as the last one of a block that is.</summary>
    private bool IsLast(IrStmt statement) {
      var last = this._last;
      while (last is IrBlock { Statements: [.., var inner] })
        last = inner;

      return this._enclosed is null && ReferenceEquals(statement, last);
    }

    /// <summary>The end of the iterator, from wherever it is.</summary>
    private IEnumerable<GoStmt> Stop() => this.Leaves(Way.Return) ? this.Leave(Way.Return) : [new GoReturn([])];

    /// <summary>A value: <c>if !yield(v) { return }</c>, without the test where nothing follows.</summary>
    private IEnumerable<GoStmt> Yield(IrYield produced) {
      var goesOn = Call(Name(this._yield!), this.Expression(this.As(produced.Value, this._produced)));
      return [this.IsLast(produced) ? new GoExprStmt(goesOn) : new GoIf(null, new GoUnary("!", goesOn), new GoBlock([.. this.Stop()]), null)];
    }

    /// <summary>The values of another sequence: that sequence with the same <c>yield</c> where nothing follows, otherwise a loop that yields each.</summary>
    private IEnumerable<GoStmt> YieldFrom(IrYieldFrom delegated) {
      if (this.IsLast(delegated) && delegated.Sequence is not IrArraySequence)
        return [new GoExprStmt(new GoCall(this.LoopedOver(delegated.Sequence), [Name(this._yield!)]))];

      var name = this.FreeLocal("v");
      var element = new IrLocal(name, delegated.Sequence.Type.Element!);
      this._locals[element] = name;
      this._read.Add(element);
      return this.ForEachSequence(new IrForEachSequence(element, delegated.Sequence, new IrBlock([new IrYield(new IrLocalRef(element))])));
    }

    /// <summary>A loop over a sequence: a range clause; below Go 1.23 the call of the sequence with the body.</summary>
    private IEnumerable<GoStmt> ForEachSequence(IrForEachSequence loop) {
      var element = this._read.Contains(loop.Element) ? Name(this.LocalName(loop.Element)) : null;
      if (loop.Sequence is IrArraySequence { Array: var array }) {
        var items = this.SliceOf(array);
        var pass = this.Pass(loop);
        if (element is not null && !this.Has(GoCapabilities.PerIterationLoopVariables) && Captured(loop.Body.Statements, loop.Element))
          pass.Insert(0, new GoAssign([element], ":=", [element]));

        return [element is null ? new GoRange(null, null, false, items, new GoBlock(pass)) : new GoRange(Name("_"), element, true, items, new GoBlock(pass))];
      }

      var sequence = this.LoopedOver(loop.Sequence);
      if (this.Has(GoCapabilities.RangeOverFunc))
        return [new GoRange(element, null, element is not null, sequence, new GoBlock(this.Pass(loop)))];

      var output = new List<GoStmt>();
      var enclosed = this.Enclose([.. WaysOut(loop.Body).Where(way => way == Way.Return)], true, output);
      enclosed.IsPass = true;
      var outer = this._enclosed;
      this._enclosed = enclosed;
      var body = this.Pass(loop);
      this._enclosed = outer;
      if (!Terminates(body))
        body.Add(new GoReturn([Name("true")]));

      var parameter = new GoField([element?.Name ?? "_"], this.TypeOf(loop.Element.Type));
      output.Add(new GoExprStmt(new GoCall(sequence, [new GoFuncLit(new GoFuncType([parameter], [new GoField([], Name("bool"))]), new GoBlock(body))])));
      return [.. output, .. this.Behind(enclosed)];
    }

    /// <summary>The statements of a pass, the element declared around them.</summary>
    private List<GoStmt> Pass(IrForEachSequence loop) {
      this._scopes.Add([loop.Element]);
      var body = this.Statements(loop.Body.Statements);
      this._scopes.RemoveAt(this._scopes.Count - 1);
      return body;
    }

    /// <summary>The sequence of a loop: one made there is enumerated once, so a generator object needs no state between loops.</summary>
    private GoExpr LoopedOver(IrExpr sequence) {
      var outer = this._inPlace;
      this._inPlace = sequence;
      var written = this.Expression(sequence);
      this._inPlace = outer;
      return written;
    }

    /// <summary>
    /// The generator object a call gives, which every loop over it goes on with: a coroutine of the package <c>iter</c>
    /// behind the sequence. Go has none below 1.23. A sequence that starts anew needs nothing.
    /// </summary>
    private GoExpr Kept(IrExpr call, GoExpr written) {
      if (call.Type is not { IsLazySequence: true, Restartable: false } || call is not (IrCall or IrMethodCall or IrInvoke) || ReferenceEquals(call, this._inPlace))
        return written;

      return this.Has(GoCapabilities.RangeOverFunc) ? this.CallHelper(GoHelpers.SinglePass, call.Type, written) : this.Inexpressible("a generator object that is kept or passed on");
    }

    /// <summary>The elements of an array as a sequence that is a value.</summary>
    private GoExpr ArraySequence(IrArraySequence sequence) {
      var items = this.SliceOf(sequence.Array);
      return (this.Has(GoCapabilities.RangeOverFunc) ? Call(Member("slices", "Values"), items) : this.CallHelper(GoHelpers.Values, sequence.Type, items)) with { Type = sequence.Type };
    }

    /// <summary>The slice a sequence goes through. No array of it holds a string that may be <c>null</c> (GoNullness.Elements.cs).</summary>
    private GoExpr SliceOf(IrExpr array) => this.Measured(array, this.Expression(array));

    /// <summary>Whether a block may change a list of a type: itself, in what it calls, or in what runs while it waits for the next value or for its consumer.</summary>
    private bool MayChange(IrBlock block, IrType list, bool elements, bool isWalked) => (IrSequences.Suspends(block) && this.MayChangeBetween(list, elements)) || this.MayChange(IrTree.Nodes(block), list, elements, isWalked);

    /// <summary>
    /// Whether what runs beside a suspended iterator of the module may change a list of a type: the body of any loop over
    /// a sequence, or of any iterator, and everything where the module steps cursors, which stay open between two statements
    /// of any function. A list no other variable can reach yet is changed by its own function alone, which waits.
    /// </summary>
    private bool MayChangeBetween(IrType list, bool elements) {
      if (this._changedBetween.TryGetValue((list, elements), out var known))
        return known;

      // All of it is asked here: a sequence inside it adds nothing.
      this._changedBetween[(list, elements)] = false;
      this._stepsCursors ??= this._module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrCursor));
      // Another run of the function the loop is in may hold the very list as its own: nothing is left out for the loop.
      var ofOthers = this._ofOthers;
      this._ofOthers = [];
      var changes = this._module.Functions.Any(function => {
        var statements = AllStatements(function.Body).ToList();
        IEnumerable<IrStmt> beside = this._stepsCursors.Value || IrSequences.IsIterator(function) ? statements : statements.OfType<IrForEachSequence>().SelectMany(loop => AllStatements(loop.Body));
        return this.MayChange(beside.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes), list, elements, true);
      });
      this._ofOthers = ofOthers;
      return this._changedBetween[(list, elements)] = changes;
    }

    /// <summary>Every statement of a block, those of the closures in it as well.</summary>
    private static IEnumerable<IrStmt> AllStatements(IrBlock block) => IrTreeStatements(block).SelectMany(statement => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>().SelectMany(lambda => AllStatements(lambda.Body)).Prepend(statement));

  }

}
