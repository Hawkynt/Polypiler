using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Exceptions and their handlers (#3032). An exception of the library is an error; a panic carries its text
  // or, thrown again, the error itself. The body of a try is a function literal plyTry runs, which gives the
  // panic as an error, so the clauses stand in the function itself. A finally block is deferred. Only what
  // leaves such a literal other than by its end - a return, a break, a continue - needs a variable: the
  // literal returns, and the statement behind the try goes on with it.
  private sealed partial class Writer {

    /// <summary>A way to leave a statement other than by its end or an exception.</summary>
    private enum Way { Return, Break, Continue }

    /// <summary>A function literal that stands for a block of the function: what leaves it, and how that is told behind it.</summary>
    /// <param name="outer">The literal around it, or <see langword="null"/>.</param>
    /// <param name="ways">The ways out of the block.</param>
    private sealed class Enclosed(Enclosed? outer, IReadOnlyList<Way> ways) {

      public Enclosed? Outer { get; } = outer;

      public IReadOnlyList<Way> Ways { get; } = ways;

      /// <summary>The variable that holds the value to return, the one of the literal around it where that has one.</summary>
      public string? Result { get; set; }

      /// <summary>The variable that tells the way taken; <see langword="null"/> where only one leads out of the block.</summary>
      public string? Flag { get; set; }

      /// <summary>The loops around the statement being written, inside the literal.</summary>
      public int Loops { get; set; }

      /// <summary>The loops and switches around the statement being written, inside the literal.</summary>
      public int Breakables { get; set; }

      /// <summary>What <see cref="Flag"/> holds once a way is taken: its number, or <c>true</c> where there is only one.</summary>
      public GoExpr Taken(Way way) => this.Ways.Count == 1 ? Name("true") : new GoInt(this.Ways.ToList().IndexOf(way) + 1);

      /// <summary>The test behind the literal for a way.</summary>
      public GoExpr Took(Way way) => this.Ways.Count == 1 ? Name(this.Flag!) : new GoBinary(Name(this.Flag!), "==", this.Taken(way));

    }

    /// <summary>The innermost function literal around the statement being written that stands for a block.</summary>
    private Enclosed? _enclosed;

    /// <summary>The variable of the exception the clause being written caught.</summary>
    private string? _caught;

    /// <summary>The last statement of the function being written, whose <c>finally</c> block the function itself may defer.</summary>
    private IrStmt? _last;

    private static bool IsError(IrType type) => type.IsObject && type.ClassType is { } known && IrExceptionClass.IsLibrary(known);

    /// <summary>Counts the loop or switch a statement is around what is written in it, or takes it away again.</summary>
    private void Within(IrStmt statement, int change) {
      if (this._enclosed is not { } enclosed)
        return;

      if (IsLoop(statement))
        enclosed.Loops += change;

      if (IsLoop(statement) || statement is IrSwitch)
        enclosed.Breakables += change;
    }

    private static bool IsLoop(IrStmt statement) => statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection;

    /// <summary>Whether a <c>return</c>, <c>break</c> or <c>continue</c> written here leaves a function literal that stands for a block.</summary>
    private bool Leaves(Way way) => this._enclosed is { } enclosed && way switch {
      Way.Break => enclosed.Breakables == 0,
      Way.Continue => enclosed.Loops == 0,
      _ => true
    };

    /// <summary>The statements that leave the innermost literal by a way, whose value, if any, the result variable has.</summary>
    private IEnumerable<GoStmt> Leave(Way way) => this._enclosed!.Flag is { } flag
      ? [new GoAssign([Name(flag)], "=", [this._enclosed.Taken(way)]), new GoReturn([])]
      : [new GoReturn([])];

    /// <summary>A <c>break</c> or <c>continue</c> where it stands.</summary>
    private IEnumerable<GoStmt> Jump(Way way) => this.Leaves(way) ? this.Leave(way) : [new GoBranch(way == Way.Break ? "break" : "continue")];

    /// <summary>A <c>return</c> with a value from inside a literal: the value is stored, then the literal left.</summary>
    private IEnumerable<GoStmt> LeaveWith(IrExpr value) {
      var target = Name(this._enclosed!.Result!);
      return [.. value is IrConditional choice ? this.AssignChoice(target, choice) : [new GoAssign([target], "=", [this.Expression(value)])], .. this.Leave(Way.Return)];
    }

    /// <summary>The ways out of a block, in the order of <see cref="Way"/>.</summary>
    private static List<Way> WaysOut(params IEnumerable<IrBlock> blocks) {
      var ways = new SortedSet<Way>();
      void Walk(IrStmt statement, bool inLoop, bool inBreakable) {
        switch (statement) {
          case IrReturn:
            ways.Add(Way.Return);
            return;
          case IrBreak when !inBreakable:
            ways.Add(Way.Break);
            return;
          case IrContinue when !inLoop:
            ways.Add(Way.Continue);
            return;
          case IrBlock block:
            foreach (var inner in block.Statements)
              Walk(inner, inLoop, inBreakable);

            return;
        }

        var (loop, breakable) = (inLoop || IsLoop(statement), inBreakable || IsLoop(statement) || statement is IrSwitch);
        foreach (var inner in IrTree.Blocks(statement))
          Walk(inner, loop, breakable);
      }

      foreach (var block in blocks)
        Walk(block, false, false);

      return [.. ways];
    }

    /// <summary>Whether a statement may come to its end; <see langword="true"/> where that is not plain to see.</summary>
    private static bool Ends(IrStmt statement) => statement switch {
      IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue => false,
      IrBlock block => block.Statements.All(Ends),
      IrIf { Else: { } otherwise } branch => Ends(branch.Then) || Ends(otherwise),
      IrTry attempt => Ends(attempt.Body) || attempt.Catches.Any(clause => Ends(clause.Body)),
      _ => true
    };

    /// <summary>Starts a literal: the variables it needs are declared in front of it.</summary>
    private Enclosed Enclose(IReadOnlyList<Way> ways, bool ends, List<GoStmt> output) {
      var enclosed = new Enclosed(this._enclosed, ways) { Result = this._enclosed?.Result };
      if (ways.Contains(Way.Return) && this._result.Representation != IrType.Void && enclosed.Result is null) {
        enclosed.Result = this.FreeLocal("result");
        output.Add(new GoVarStmt(new GoValueSpec([enclosed.Result], this.TypeOf(this._result), [])));
      }

      if (ways.Count > 1 || (ways.Count == 1 && ends)) {
        enclosed.Flag = this.FreeLocal(ways.Count > 1 ? "way" : ways[0] switch { Way.Return => "returned", Way.Break => "broke", _ => "continued" });
        output.Add(new GoVarStmt(new GoValueSpec([enclosed.Flag], Name(ways.Count > 1 ? "int" : "bool"), [])));
      }

      return enclosed;
    }

    private string FreeLocal(string wanted) {
      var name = GoNaming.Free(wanted, this.Taken);
      this._localNames.Add(name);
      return name;
    }

    /// <summary>The body of a function literal: what a writer gives inside it, without the <c>return</c> it ends with.</summary>
    private GoFuncLit Literal(Enclosed? enclosed, Func<IEnumerable<GoStmt>> write) {
      var outer = this._enclosed;
      this._enclosed = enclosed;
      var body = write().ToList();
      this._enclosed = outer;
      if (body.Count > 0 && body[^1] is GoReturn { Results.Count: 0 })
        body.RemoveAt(body.Count - 1);

      return new GoFuncLit(new GoFuncType([], []), new GoBlock(body));
    }

    /// <summary>What goes on behind a literal that was left by one of its ways.</summary>
    private List<GoStmt> Behind(Enclosed enclosed) {
      IEnumerable<GoStmt> Go(Way way) => way != Way.Return ? this.Jump(way)
        : this.Leaves(way) ? this.Leave(way)
        : [new GoReturn(enclosed.Result is { } result ? [Name(result)] : [])];
      return enclosed.Flag is null ? [.. enclosed.Ways.SelectMany(Go)] : [.. enclosed.Ways.Select(way => new GoIf(null, enclosed.Took(way), new GoBlock([.. Go(way)]), null))];
    }

    /// <summary>A <c>try</c>: its <c>finally</c> block deferred by the function where nothing of the function follows, otherwise by a literal around it; its body run by <c>plyTry</c>.</summary>
    private IEnumerable<GoStmt> Try(IrTry attempt) {
      if (attempt.Finally is not { Statements.Count: > 0 } final)
        return attempt.Catches.Count > 0 ? this.Handled(attempt) : this.Produce(attempt.Body);

      var handled = attempt with { Finally = null };
      var deferred = new GoDefer(new GoCall(this.Literal(null, () => this.Statements(final.Statements)), []));
      if (this._enclosed is null && ReferenceEquals(attempt, this._last))
        return [deferred, .. attempt.Catches.Count > 0 ? this.Handled(handled) : this.Statements(attempt.Body.Statements)];

      var output = new List<GoStmt>();
      var enclosed = this.Enclose(WaysOut([attempt.Body, .. attempt.Catches.Select(clause => clause.Body)]), Ends(handled), output);
      output.Add(new GoExprStmt(new GoCall(this.Literal(enclosed, () => [deferred, .. this.Try(handled)]), [])));
      return [.. output, .. this.Behind(enclosed)];
    }

    /// <summary>A <c>try</c> with clauses and no <c>finally</c> block: <c>if err := plyTry(func() { … }); err != nil { … }</c>.</summary>
    private IEnumerable<GoStmt> Handled(IrTry attempt) {
      var output = new List<GoStmt>();
      var enclosed = this.Enclose(WaysOut(attempt.Body), Ends(attempt.Body), output);
      var body = this.Literal(enclosed, () => this.Statements(attempt.Body.Statements));
      foreach (var clause in attempt.Catches) {
        if (!ReferenceEquals(clause.Class, IrExceptionClass.Exception))
          this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'catch of {clause.Class.Name}' cannot be emitted as Go");

        if (!IrExceptionFilter.MayRunLate(attempt, clause))
          this.Refuse(ControlUnsupportedDescriptor, "control-flow construct 'exception filter that has to run before the finally blocks' cannot be emitted as Go");
      }

      // Without a statement nothing can fail.
      if (body.Body.Statements.Count == 0)
        return [];

      var caught = attempt.Catches is [{ Local: { } only, Body: var single }] && !Reassigns(single, only) ? this.LocalName(only) : this.FreeLocal("err");
      var handler = this.Clauses(attempt.Catches, 0, caught);
      var call = Call(this.Helper(GoHelpers.Try), body);
      var behind = this.Behind(enclosed);
      // Without a flag the body never comes to its end, so what follows it does so wherever no clause ran.
      var always = enclosed.Flag is null && behind.Count > 0;
      if (handler.Count == 0)
        return always
          ? [.. output, new GoIf(null, new GoBinary(call, "==", Name("nil")), new GoBlock(behind), null)]
          : [.. output, new GoAssign([Name("_")], "=", [call]), .. behind];

      var otherwise = always && !Terminates(handler);
      return [
        .. output,
        new GoIf(new GoAssign([Name(caught)], ":=", [call]), new GoBinary(Name(caught), "!=", Name("nil")), new GoBlock(handler), otherwise ? new GoBlockStmt(new GoBlock(behind)) : null),
        .. otherwise ? [] : behind
      ];
    }

    private static bool Reassigns(IrBlock body, IrLocal local)
      => IrTreeStatements(body).Any(statement => statement is IrAssign assignment && assignment.Local == local) || IrTree.Nodes(body).Any(node => node is IrBind bind && bind.Local == local);

    /// <summary>The clauses from one on, for the exception a variable holds: the first whose filter holds runs, and where none is left the exception goes on.</summary>
    private List<GoStmt> Clauses(IReadOnlyList<IrCatch> clauses, int index, string caught) {
      if (index == clauses.Count)
        return [new GoExprStmt(Call(Name("panic"), Name(caught)))];

      var clause = clauses[index];
      var output = new List<GoStmt>();
      this._scopes.Add([]);
      if (clause.Local is { } local) {
        this._scopes[^1].Add(local);
        this._objects.Add(local);
        if (!Reassigns(clause.Body, local))
          this._locals[local] = caught;
        else if (this._read.Contains(local))
          output.Add(new GoAssign([Name(this.LocalName(local))], ":=", [Name(caught)]));
      }

      var outer = this._caught;
      this._caught = caught;
      if (clause.Filter is not { } filter) {
        output.AddRange(this.Statements(clause.Body.Statements));
      } else {
        var (condition, prelude) = this.Capture(filter);
        var body = this.Statements(clause.Body.Statements);
        var rest = this.Clauses(clauses, index + 1, caught);
        output.AddRange(prelude);
        if (Terminates(body) && !Declares(rest))
          output.AddRange([new GoIf(null, condition, new GoBlock(body), null), .. rest]);
        else
          output.Add(new GoIf(null, condition, new GoBlock(body), rest is [GoIf { Init: null } next] ? next : new GoBlockStmt(new GoBlock(rest))));
      }

      this._caught = outer;
      this._scopes.RemoveAt(this._scopes.Count - 1);
      return output;
    }

    /// <summary>The message of an exception of the library where it is made: the one given, or the text of its class where none or <c>null</c> is.</summary>
    private IrExpr MessageOf(IrNew created) {
      var type = created.Type.ClassType!;
      return created.Arguments is not [{ Type.IsString: true } given, ..] ? new IrStrConst(IrExceptionClass.DefaultMessage(type))
        : this.MayBeNull(given) ? new IrCoalesce(this.Nullable(given), new IrStrConst(IrExceptionClass.DefaultMessage(type)))
        : given;
    }

    /// <summary>
    /// The panic of a thrown exception: the message of one made in place as its text, computed where it is no
    /// constant (#2968); any other the error it is, which has to be one.
    /// </summary>
    private GoStmt Panic(IrExpr exception) {
      while (exception is IrCast { Value: var derived } && IsError(derived.Type))
        exception = derived;

      GoExpr thrown;
      if (exception is IrNew created && IsError(created.Type))
        thrown = this.Expression(this.MessageOf(created));
      else if (IsError(exception.Type))
        thrown = this.IsObject(exception) ? this.Expression(exception) : Call(this.Helper(GoHelpers.NotNilError), this.Expression(exception));
      else
        thrown = this.Inexpressible("throw of " + KindOf(exception));

      if (exception is IrNew { Arguments: [_, var inner, ..] } && inner is not (IrLocalRef or IrNull or IrConst))
        this.Inexpressible("an inner exception that is computed");

      return new GoExprStmt(Call(Name("panic"), thrown));
    }

    /// <summary>The operations of exceptions of the library; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Exceptions(IrExpr expression) {
      switch (expression) {
        case IrNew created when IsError(created.Type):
          if (created.Arguments is [_, not (IrLocalRef or IrNull or IrConst), ..])
            return this.Inexpressible("an inner exception that is computed");

          return new GoCall(Member("errors", "New"), [this.Expression(this.MessageOf(created))]) { Type = created.Type };
        case IrFieldLoad load when IsError(load.Target.Type):
          return ReferenceEquals(load.Field, IrExceptionClass.Message)
            ? new GoCall(new GoSelector(this.Expression(load.Target), "Error"), []) { Type = IrType.String }
            : this.Inexpressible($"{load.Field.Name} of an exception");
        case IrTypeTest test when IsError(test.Value.Type) && test.Target.ClassType is { } target && test.Value.Type.ClassType!.DerivesFrom(target):
          return IsSome(this.Expression(test.Value));
        case IrCast or IrAsCast when IrTree.Operands(expression) is [var value] && IsError(value.Type) && expression.Type.ClassType is { } to && value.Type.ClassType!.DerivesFrom(to):
          return this.Expression(value) with { Type = expression.Type };
        default:
          return null;
      }
    }

  }

}
