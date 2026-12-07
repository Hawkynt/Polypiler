using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Rewrites a try that yields into IR the verifier takes (#1883). An iterator function suspends in no
/// try that has a catch clause and in no catch clause (C#'s CS1626 and CS1631), yet Python yields in
/// both, and so does ECMA-262. The rewrite keeps the meaning without that form:
/// <list type="bullet">
/// <item>The body runs inside <c>do { … } while (false)</c>. Every run of its statements that does not
/// yield is guarded by a try of its own, whose catch clause keeps the exception in a local and breaks
/// out; a declaration in a run is declared before the run's try, so that the statements after it see
/// the local. The conditions and steps of the statements that yield - <c>if</c>, <c>while</c>, a counted
/// <c>for</c>, a loop over a sequence (stepped through a cursor), <c>yield</c>, <c>yield from</c>, a try
/// with a <c>finally</c> block only - are guarded the same way; a loop left by a guard breaks out once more.</item>
/// <item>A <c>break</c> or <c>continue</c> of the body that leaves for a loop outside the try is carried
/// past the wrapper by a flag.</item>
/// <item>The exception kept is thrown again inside a try with the original catch clauses, which only
/// note the clause that selects it; that clause's statements then run outside every catch clause, a
/// rethrow among them throwing the exception kept. So the clauses select in their order, see the same
/// object, and may yield.</item>
/// </list>
/// A catch clause with a filter - it would run after the <c>finally</c> blocks inside the try instead of
/// before them - a yield in a <c>finally</c> block, and a switch, a <c>using</c> or a loop over a
/// collection that yields leave the try as it is; the verifier then rejects it as before.
/// </summary>
public static class IteratorTries {

  /// <summary>The body of an iterator function with every try that yields rewritten; the same block where none does.</summary>
  /// <param name="body">The body.</param>
  /// <param name="fresh">Makes a new local of the function from a name and a type.</param>
  /// <returns>The body rewritten, or <paramref name="body"/> itself.</returns>
  public static IrBlock Lower(IrBlock body, Func<string, IrType, IrLocal> fresh) => new Rewriter(fresh).Block(body);

  /// <summary>Whether a statement yields, here or in a statement it holds.</summary>
  public static bool Yields(IrStmt statement)
    => statement is IrYield or IrYieldFrom || IrTree.Blocks(statement).Any(block => block.Statements.Any(Yields));

  private static readonly IrType Caught = IrType.Object(IrExceptionClass.Exception);

  private static IrExpr Ref(IrLocal local) => new IrLocalRef(local);

  private static IrExpr Int(long value) => new IrConst(IrType.I32, value);

  private static IrExpr Is(IrLocal local, long value) => new IrBinary(IrBinaryOp.Equal, Ref(local), Int(value));

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  /// <summary>Whether evaluating an expression can throw nothing and change nothing: a constant or a local.</summary>
  private static bool Simple(IrExpr expression) => expression is IrConst or IrStrConst or IrLocalRef or IrNull;

  private sealed class Rewriter(Func<string, IrType, IrLocal> fresh) {

    /// <summary>A block with its tries rewritten, inner ones first; the same block where nothing changed.</summary>
    public IrBlock Block(IrBlock block) {
      var statements = block.Statements.Select(this.Statement).ToList();
      return statements.SequenceEqual(block.Statements) ? block : new IrBlock(statements);
    }

    private IrStmt Statement(IrStmt statement) {
      var blocks = IrTree.Blocks(statement);
      if (blocks.Count == 0 || statement is IrBlock)
        return statement is IrBlock inner ? this.Block(inner) : statement;

      var rewritten = blocks.Select(this.Block).ToList();
      var rebuilt = rewritten.SequenceEqual(blocks) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rewritten);
      return rebuilt is IrTry { Catches.Count: > 0 } attempt && Yields(attempt) && new TryRewrite(fresh, attempt).Rewrite() is { } done ? done : rebuilt;
    }

  }

  /// <summary>The rewrite of one try that has catch clauses and yields.</summary>
  private sealed class TryRewrite(Func<string, IrType, IrLocal> fresh, IrTry attempt) {

    private readonly IrLocal _error = fresh("caught", Caught);

    private IrLocal? _exit;

    /// <summary>The statements that stand for the try, or <see langword="null"/> where it holds a shape the rewrite leaves alone.</summary>
    public IrStmt? Rewrite() {
      if (attempt.Catches.Any(clause => clause.Filter is not null) || (attempt.Finally?.Statements.Any(Yields) ?? false))
        return null;

      if (this.Sequence(attempt.Body.Statements, true) is not { } body)
        return null;

      List<IrStmt> result = [new IrDeclare(this._error, new IrNull(Caught))];
      if (this._exit is { } exit)
        result.Add(new IrDeclare(exit, Int(0)));

      result.Add(new IrDoWhile(new IrBlock(body), new IrConst(IrType.Bool, 0)));
      result.Add(new IrIf(Not(new IrIsNull(Ref(this._error))), new IrBlock(this.Dispatch()), null));
      if (this._exit is { } flag) {
        result.Add(new IrIf(Is(flag, 1), new IrBlock([new IrBreak()]), null));
        result.Add(new IrIf(Is(flag, 2), new IrBlock([new IrContinue()]), null));
      }

      IrStmt rewritten = new IrBlock(result);
      return attempt.Finally is { } final ? new IrTry(new IrBlock([rewritten]), [], final) : rewritten;
    }

    /// <summary>
    /// The exception kept, thrown again inside a try with the original catch clauses, each of which notes
    /// that it selected it and holds it in its local; the statements of the clause that did, after it.
    /// </summary>
    private List<IrStmt> Dispatch() {
      var selected = fresh("selected", IrType.I32);
      List<IrStmt> result = [new IrDeclare(selected, Int(0))];
      var clauses = new List<IrCatch>();
      var handlers = new List<IrStmt>();
      foreach (var (clause, index) in attempt.Catches.Select((clause, index) => (clause, index + 1))) {
        List<IrStmt> notes = [new IrAssign(selected, Int(index))];
        IrLocal? held = null;
        if (clause.Local is { } local) {
          result.Add(new IrDeclare(local, new IrNull(local.Type)));
          held = fresh(local.Name, local.Type);
          notes.Add(new IrAssign(local, Ref(held)));
        }

        clauses.Add(new IrCatch(clause.Class, held, null, new IrBlock(notes)));
        handlers.Add(new IrIf(Is(selected, index), this.Rethrown(clause.Body), null));
      }

      result.Add(new IrTry(new IrBlock([new IrThrow(Ref(this._error))]), clauses, null));
      result.AddRange(handlers);
      return result;
    }

    /// <summary>A clause's statements with each rethrow of the exception it caught a throw of the exception kept.</summary>
    private IrBlock Rethrown(IrBlock block) {
      var statements = block.Statements.Select(this.Rethrown).ToList();
      return statements.SequenceEqual(block.Statements) ? block : new IrBlock(statements);
    }

    private IrStmt Rethrown(IrStmt statement) => statement switch {
      IrRethrow => new IrThrow(Ref(this._error)),
      // A rethrow in a catch clause of a try inside the clause rethrows what that clause caught.
      IrTry inner => inner with { Body = this.Rethrown(inner.Body), Finally = inner.Finally is { } final ? this.Rethrown(final) : null },
      IrBlock block => this.Rethrown(block),
      _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(this.Rethrown)]),
      _ => statement
    };

    /// <summary>
    /// Statements of the body: each run that does not yield guarded, each statement that does rebuilt;
    /// <see langword="null"/> where one of them is a shape the rewrite leaves alone. <paramref name="top"/>
    /// is true outside every loop of the body, where a <c>break</c> or <c>continue</c> leaves the try.
    /// </summary>
    private List<IrStmt>? Sequence(IReadOnlyList<IrStmt> statements, bool top) {
      var result = new List<IrStmt>();
      var run = new List<IrStmt>();
      foreach (var statement in statements) {
        if (!Yields(statement)) {
          run.Add(statement);
          continue;
        }

        result.AddRange(this.Run(run, top));
        run.Clear();
        if (this.Rebuilt(statement, top) is not { } rebuilt)
          return null;

        result.AddRange(rebuilt);
      }

      result.AddRange(this.Run(run, top));
      return result;
    }

    /// <summary>
    /// A run of statements that do not yield, guarded: its declarations before the try, its exception
    /// kept, its jumps out of the try carried by the flag.
    /// </summary>
    private List<IrStmt> Run(List<IrStmt> run, bool top) {
      if (run.Count == 0)
        return [];

      var declared = new List<IrStmt>();
      var guarded = new List<IrStmt>();
      foreach (var statement in run) {
        var jumped = top ? this.Carried(statement) : statement;
        if (jumped is IrDeclare declaration) {
          declared.Add(new IrDeclare(declaration.Local, null));
          if (declaration.Initializer is { } value)
            guarded.Add(new IrAssign(declaration.Local, value));
        } else {
          guarded.Add(jumped);
        }
      }

      if (!Ends(guarded[^1]))
        return [.. declared, .. this.Guarded(guarded)];

      // A run that never completes keeps its exception without a break of its own, so the check after it can be reached.
      var error = fresh("error", Caught);
      return [.. declared, new IrTry(new IrBlock(guarded), [new IrCatch(IrExceptionClass.Exception, error, null, new IrBlock([new IrAssign(this._error, Ref(error))]))], null), this.Propagated()];
    }

    /// <summary>Whether a statement never completes: a jump, a throw, or a block that ends in one.</summary>
    private static bool Ends(IrStmt statement) => statement switch {
      IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue => true,
      IrBlock { Statements.Count: > 0 } block => Ends(block.Statements[^1]),
      _ => false
    };

    /// <summary>Statements inside a try whose catch clause keeps the exception and leaves the innermost loop.</summary>
    private List<IrStmt> Guarded(List<IrStmt> statements) {
      if (statements.Count == 0)
        return [];

      var error = fresh("error", Caught);
      return [new IrTry(new IrBlock(statements), [new IrCatch(IrExceptionClass.Exception, error, null, new IrBlock([new IrAssign(this._error, Ref(error)), new IrBreak()]))], null)];
    }

    /// <summary>A value computed into a fresh local by a guarded assignment, or the value itself where it cannot throw.</summary>
    private (List<IrStmt> Setup, IrExpr Value) Computed(string name, IrExpr value) {
      if (Simple(value))
        return ([], value);

      var local = fresh(name, value.Type);
      return ([new IrDeclare(local, null), .. this.Guarded([new IrAssign(local, value)])], Ref(local));
    }

    /// <summary>The check after a rebuilt loop: an exception kept leaves the loop around it, or the wrapper.</summary>
    private IrStmt Propagated() => new IrIf(Not(new IrIsNull(Ref(this._error))), new IrBlock([new IrBreak()]), null);

    private List<IrStmt>? Rebuilt(IrStmt statement, bool top) {
      switch (statement) {
        case IrYield { Value: var value }:
          var (setup, yielded) = this.Computed("yielded", value);
          return [.. setup, new IrYield(yielded)];
        case IrYieldFrom { Sequence: var sequence }:
          return this.Stepped(sequence, null, null);
        case IrForEachSequence loop:
          return this.Stepped(loop.Sequence, loop.Element, loop.Body);
        case IrBlock block:
          return this.Sequence(block.Statements, top) is { } inner ? [new IrBlock(inner)] : null;
        case IrIf conditional: {
          var (test, condition) = this.Computed("condition", conditional.Condition);
          if (this.Sequence(conditional.Then.Statements, top) is not { } then)
            return null;

          List<IrStmt>? otherwise = null;
          if (conditional.Else is { } elseBlock && (otherwise = this.Sequence(elseBlock.Statements, top)) is null)
            return null;

          return [.. test, new IrIf(condition, new IrBlock(then), otherwise is null ? null : new IrBlock(otherwise))];
        }
        case IrWhile loop:
          return this.Sequence(loop.Body.Statements, false) is { } body
            ? [new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([.. this.Exit(loop.Condition), .. body])), this.Propagated()]
            : null;
        case IrFor loop when loop.Step.Statements.All(Counted):
          return this.Sequence(loop.Body.Statements, false) is { } passes
            ? [new IrFor(new IrConst(IrType.Bool, 1), new IrBlock([.. this.Exit(loop.Condition), .. passes]), loop.Step), this.Propagated()]
            : null;
        case IrDoWhile { Condition: IrConst { Value: 0 } } loop:
          return this.Sequence(loop.Body.Statements, false) is { } once ? [new IrDoWhile(new IrBlock(once), loop.Condition), this.Propagated()] : null;
        case IrTry { Catches.Count: 0, Finally: { } final } nested when !final.Statements.Any(Yields):
          if (this.Sequence(nested.Body.Statements, top) is not { } protectedPart)
            return null;

          // No jump leaves a finally block: an exception it throws is kept, and the check after leaves.
          var error = fresh("error", Caught);
          var guardedFinal = new IrTry(final, [new IrCatch(IrExceptionClass.Exception, error, null, new IrBlock([new IrAssign(this._error, Ref(error))]))], null);
          return [new IrTry(new IrBlock(protectedPart), [], new IrBlock([guardedFinal])), this.Propagated()];
        default:
          return null;
      }
    }

    /// <summary>The guarded test of a loop's condition and the break where it is false.</summary>
    private List<IrStmt> Exit(IrExpr condition) {
      if (condition is IrConst { Value: not 0 })
        return [];

      var (test, value) = this.Computed("condition", condition);
      return [.. test, new IrIf(Not(value), new IrBlock([new IrBreak()]), null)];
    }

    /// <summary>A loop over a sequence through a cursor whose every step is guarded; with no body, <c>yield from</c>.</summary>
    private List<IrStmt>? Stepped(IrExpr sequence, IrLocal? element, IrBlock? body) {
      List<IrStmt> passes;
      var cursor = fresh("cursor", IrType.Cursor(sequence.Type.Element!));
      var current = IrCursors.Of(IrCursorOp.Current, Ref(cursor));
      if (body is null) {
        passes = [new IrYield(current)];
      } else if (this.Sequence(body.Statements, false) is { } inner) {
        passes = [new IrDeclare(element!, current), .. inner];
      } else {
        return null;
      }

      var more = fresh("more", IrType.Bool);
      return [
        new IrDeclare(cursor, null),
        .. this.Guarded([new IrAssign(cursor, IrCursors.Of(IrCursorOp.Open, sequence))]),
        new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([
          new IrDeclare(more, null),
          .. this.Guarded([new IrAssign(more, IrCursors.Of(IrCursorOp.MoveNext, Ref(cursor)))]),
          new IrIf(Not(Ref(more)), new IrBlock([new IrBreak()]), null),
          .. passes])),
        this.Propagated()];
    }

    /// <summary>
    /// A statement of a run outside every loop of the body, with each <c>break</c> and <c>continue</c> that
    /// leaves the try setting the flag and leaving the wrapper instead.
    /// </summary>
    private IrStmt Carried(IrStmt statement) {
      switch (statement) {
        case IrBreak:
          return this.Jump(1);
        case IrContinue:
          return this.Jump(2);
        case IrWhile or IrDoWhile or IrFor or IrForEachSequence or IrForEachCollection:
          return statement;
        case IrSwitch choice: {
          // A break in a switch leaves the switch; a continue leaves the try, and the check after the switch the wrapper.
          var jumps = this._jumps;
          var rewritten = choice with { Sections = [.. choice.Sections.Select(section => section with { Body = this.Continued(section.Body) })] };
          return this._jumps == jumps ? rewritten : new IrBlock([rewritten, new IrIf(Is(this._exit!, 2), new IrBlock([new IrBreak()]), null)]);
        }
        case IrBlock block:
          return new IrBlock([.. block.Statements.Select(this.Carried)]);
        default:
          var blocks = IrTree.Blocks(statement);
          return blocks.Count == 0 ? statement : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => new IrBlock([.. inner.Statements.Select(this.Carried)]))]);
      }
    }

    private IrBlock Continued(IrBlock block) => new([.. block.Statements.Select(statement => statement switch {
      IrContinue => this.Jump(2),
      IrWhile or IrDoWhile or IrFor or IrForEachSequence or IrForEachCollection => statement,
      IrBlock inner => this.Continued(inner),
      _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(this.Continued)]),
      _ => statement
    })]);

    /// <summary>How many jumps out of the try the flag carries so far.</summary>
    private int _jumps;

    private IrBlock Jump(long kind) {
      this._exit ??= fresh("leaves", IrType.I32);
      this._jumps++;
      return new IrBlock([new IrAssign(this._exit, Int(kind)), new IrBreak()]);
    }

    /// <summary>Whether a step of a counted loop cannot throw: a local set to itself plus or minus a constant.</summary>
    private static bool Counted(IrStmt step)
      => step is IrAssign { Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef counter, Right: IrConst } } assignment && counter.Local == assignment.Local;

  }

}
