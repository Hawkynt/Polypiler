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

      /// <summary>Whether the literal is a pass of a loop over a sequence (#3686), which gives whether the loop goes on.</summary>
      public bool IsPass { get; set; }

      /// <summary>What <see cref="Flag"/> holds once a way is taken: its number, or <c>true</c> where there is only one.</summary>
      public GoExpr Taken(Way way) => this.Ways.Count == 1 ? Name("true") : new GoInt(this.Ways.ToList().IndexOf(way) + 1);

      /// <summary>The test behind the literal for a way.</summary>
      public GoExpr Took(Way way) => this.Ways.Count == 1 ? Name(this.Flag!) : new GoBinary(Name(this.Flag!), "==", this.Taken(way));

    }

    /// <summary>The innermost function literal around the statement being written that stands for a block.</summary>
    private Enclosed? _enclosed;

    /// <summary>The variable of the exception the clause being written caught.</summary>
    private string? _caught;

    /// <summary>The method of Go's <c>error</c>, which gives the message.</summary>
    private const string ErrorMethod = "Error";

    /// <summary>The field of an exception class of the module that holds the message, by the class that derives from the library's.</summary>
    private readonly Dictionary<IrClassType, string> _messages = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a type is one of an exception of the library, whose Go type is <c>error</c>.</summary>
    private static bool IsError(IrType type) => type.IsObject && type.ClassType is { } known && IsLibraryException(known);

    private static bool IsLibraryException(IrClassType type) => IrExceptionClass.IsLibrary(type) && IrExceptionClass.IsException(type);

    /// <summary>Whether a type is an exception class of the module (#2960), a struct with the method <c>Error</c> held through a pointer.</summary>
    private bool IsOwnError(IrType type) => type.IsObject && type.ClassType is { } known && this.IsWritten(known) && IrExceptionClass.IsException(known);

    /// <summary>Whether a load reads what every exception has: its message, its inner exception.</summary>
    private static bool IsOfLibraryException(IrFieldLoad load) => IsError(load.Target.Type) || (load.Target.Type.ClassType is { } type && type.Lineage.Any(ancestor => IrExceptionClass.IsLibrary(ancestor) && ancestor.Owns(load.Field)));

    /// <summary>
    /// An exception of the module as an <c>error</c>: the pointer to its own class, which is the pointer at hand
    /// where nothing derives from its class. <c>nil</c> stays <c>nil</c>, where Go would make an error of a pointer that is.
    /// </summary>
    private GoExpr AsError(IrExpr value) {
      while (value is IrCast { Value: var derived } && this.IsOwnError(derived.Type))
        value = derived;

      var from = value.Type.ClassType!;
      var written = this.Expression(value);
      if (value is IrNew || value is IrNull)
        return written;

      GoExpr Whole(GoExpr reference) => this._bases.Contains(from)
        ? new GoTypeAssert(Call(new GoSelector(reference, this._dynamicObjects[RootOf(from)])), Name("error"))
        : reference;
      return this.IsObject(value) ? Whole(written) : this.ReferenceHelper($"ply{this._types[from]}AsError", from, IrExceptionClass.Exception, reference => [
        new GoIf(null, new GoBinary(reference, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null),
        new GoReturn([Whole(reference)])
      ], written);
    }

    /// <summary>The call of a constructor of the library with which one of the module begins: it stores the message.</summary>
    private IEnumerable<GoStmt> Initialized(IrCall call, IrConstructor constructor) {
      var type = call.Arguments[0].Type.ClassType!;
      IrExpr[] arguments = [.. call.Arguments.Skip(1)];
      var owner = IrExceptionClass.All.First(known => known.Constructors.Contains(constructor));
      if (ReferenceEquals(constructor, IrExceptionClass.IoErrorOfKind) || HasComputedInner(arguments))
        return [new GoExprStmt(this.Inexpressible(HasComputedInner(arguments) ? ComputedInner : "the kind of an IoError"))];

      // Exception words its message with the class of the object, which only the object knows where others derive from this one.
      var named = ReferenceEquals(owner, IrExceptionClass.Exception);
      if (named && this._bases.Contains(type) && (arguments.Length == 0 || this.MayBeNull(arguments[0])))
        return [new GoExprStmt(this.Inexpressible($"the message of an object made without one, by '{type.Name}' or a class derived from it"))];

      return [new GoAssign([new GoSelector(this.Expression(call.Arguments[0]), this._messages[RootOf(type)])], "=", [this.Expression(this.MessageOf(named ? type : owner, arguments))])];
    }

    private const string ComputedInner = "an inner exception that is computed";

    /// <summary>Whether the arguments of a constructor hold an inner exception whose evaluation could be observed: Go keeps none.</summary>
    private static bool HasComputedInner(IReadOnlyList<IrExpr> arguments) => arguments is [_, not (IrLocalRef or IrNull or IrConst), ..];

    /// <summary>Counts the loop or switch a statement is around what is written in it, or takes it away again.</summary>
    private void Within(IrStmt statement, int change) {
      if (this._enclosed is not { } enclosed)
        return;

      if (IsLoop(statement))
        enclosed.Loops += change;

      if (IsLoop(statement) || statement is IrSwitch)
        enclosed.Breakables += change;
    }

    private static bool IsLoop(IrStmt statement) => statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence;

    /// <summary>Whether a <c>return</c>, <c>break</c> or <c>continue</c> written here leaves a function literal that stands for a block.</summary>
    private bool Leaves(Way way) => this._enclosed is { } enclosed && way switch {
      Way.Break => enclosed.Breakables == 0,
      Way.Continue => enclosed.Loops == 0,
      _ => true
    };

    /// <summary>The statements that leave the innermost literal by a way, whose value, if any, the result variable has.</summary>
    private IEnumerable<GoStmt> Leave(Way way) {
      var enclosed = this._enclosed!;
      // A break and a continue of a loop over a sequence need no variable: they are what the pass gives.
      var end = new GoReturn(enclosed.IsPass ? [Name(way == Way.Continue ? "true" : "false")] : []);
      return enclosed.Flag is { } flag && !(enclosed.IsPass && way != Way.Return) ? [new GoAssign([Name(flag)], "=", [enclosed.Taken(way)]), end] : [end];
    }

    /// <summary>A <c>break</c> or <c>continue</c> where it stands.</summary>
    private IEnumerable<GoStmt> Jump(Way way) => this.Leaves(way) ? this.Leave(way) : [new GoBranch(way == Way.Break ? "break" : "continue")];

    /// <summary>A <c>return</c> with a value from inside a literal: the value is stored, then the literal left.</summary>
    private IEnumerable<GoStmt> LeaveWith(IrExpr value) {
      var target = Name(this._enclosed!.Result!);
      return [.. value is IrConditional choice ? this.AssignChoice(target, choice, choice.Type) : [new GoAssign([target], "=", [this.Expression(value)])], .. this.Leave(Way.Return)];
    }

    /// <summary>The ways out of a block, in the order of <see cref="Way"/>.</summary>
    private static List<Way> WaysOut(params IEnumerable<IrBlock> blocks) {
      var ways = new SortedSet<Way>();
      void Walk(IrStmt statement, bool inLoop, bool inBreakable) {
        switch (statement) {
          case IrReturn or IrYield or IrYieldFrom or IrYieldBreak:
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
      IrReturn or IrYieldBreak or IrThrow or IrRethrow or IrBreak or IrContinue => false,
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

    /// <summary>A <c>try</c>: its <c>finally</c> block deferred by the function or literal around it where nothing of that follows, otherwise by a literal of its own; its body run by <c>plyTry</c>.</summary>
    private IEnumerable<GoStmt> Try(IrTry attempt, bool ends) {
      if (attempt.Finally is not { Statements.Count: > 0 } final)
        return attempt.Catches.Count > 0 ? this.Handled(attempt) : this.Produce(attempt.Body, ends);

      if (!ends)
        return this.InLiteral(attempt, [attempt]);

      var deferred = this.Deferred(attempt, final);
      return [deferred, .. attempt.Catches.Count > 0 ? this.Handled(attempt with { Finally = null }) : this.Statements(attempt.Body.Statements, ends: true)];
    }

    /// <summary>Statements in a function literal called at once, which defers the <c>finally</c> block of the <c>try</c> they end with.</summary>
    private List<GoStmt> InLiteral(IrTry attempt, IReadOnlyList<IrStmt> statements) {
      var output = new List<GoStmt>();
      var enclosed = this.Enclose(WaysOut([attempt.Body, .. attempt.Catches.Select(clause => clause.Body)]), Ends(attempt with { Finally = null }), output);
      output.Add(new GoExprStmt(new GoCall(this.Literal(enclosed, () => this.Statements(statements, ends: true)), [])));
      return [.. output, .. this.Behind(enclosed)];
    }

    /// <summary>
    /// The <c>defer</c> of a <c>finally</c> block: <c>defer r.Close()</c> where it only calls a method of a local
    /// nothing in the <c>try</c> assigns (#3653), behind <c>if r != nil</c> where it tests one that may be <c>nil</c>;
    /// a function literal for any other. Go evaluates the receiver at the <c>defer</c>, so an untested <c>nil</c> would panic there.
    /// </summary>
    private GoStmt Deferred(IrTry attempt, IrBlock final) {
      if (GoResourceScopes.CleanupOf(final) is { } cleanup && !this.IsWrittenIn(attempt, cleanup.Resource)) {
        // Behind its own test the receiver always is an object (#3855); the defer stands in front of it, so what is tested counts.
        var isObject = this.IsObject(cleanup.Held is { } test ? IrTree.Nodes(test).First(node => node is IrLocalRef read && read.Local == cleanup.Resource) : cleanup.Call.Target!);
        if (isObject || cleanup.Held is not null) {
          var held = isObject ? null : this.Expression(cleanup.Held!);
          if (!isObject)
            this._objects.Add(cleanup.Resource);

          var direct = new GoDefer(this.MethodCall(cleanup.Call));
          if (!isObject)
            this._objects.Remove(cleanup.Resource);

          return held is null ? direct : new GoIf(null, held, new GoBlock([direct]), null);
        }
      }

      return new GoDefer(new GoCall(this.Literal(null, () => this.Statements(final.Statements, ends: true)), []));
    }

    /// <summary>Whether something in a <c>try</c> or its clauses may write a local: an assignment, a closure or what has its address.</summary>
    private bool IsWrittenIn(IrTry attempt, IrLocal local)
      => local.IsReference || this._shared.Contains(local) || this._body.Statements.SelectMany(IrTree.Nodes).SelectMany(IrReferences.Passed).Contains(local)
        || attempt.Catches.Select(clause => clause.Body).Prepend(attempt.Body).Any(body => Reassigns(body, local));

    /// <summary>A <c>try</c> with clauses and no <c>finally</c> block: <c>if err := plyTry(func() { … }); err != nil { … }</c>.</summary>
    private IEnumerable<GoStmt> Handled(IrTry attempt) {
      var output = new List<GoStmt>();
      var enclosed = this.Enclose(WaysOut(attempt.Body), Ends(attempt.Body), output);
      var body = this.Literal(enclosed, () => this.Statements(attempt.Body.Statements, ends: true));
      foreach (var clause in attempt.Catches) {
        if (!ReferenceEquals(clause.Class, IrExceptionClass.Exception) && !this.IsWritten(clause.Class) && !IsAskedFor(clause.Class))
          this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'catch of {clause.Class.Name}' cannot be emitted as Go");

        if (!MayFilterLate(attempt, clause))
          this.Refuse(ControlUnsupportedDescriptor, "control-flow construct 'exception filter that has to run before the finally blocks' cannot be emitted as Go");
      }

      // Without a statement nothing can fail.
      if (body.Body.Statements.Count == 0)
        return [];

      var caught = attempt.Catches is [{ Local: { } only, Body: var single, Class.IsLibrary: true }] && !Reassigns(single, only) ? this.LocalName(only) : this.FreeLocal("err");
      var indexes = this._asksForClasses ? this.IndexesOf(attempt.Body) : [];
      foreach (var clause in attempt.Catches)
        if (clause.Local is { } local && !Reassigns(clause.Body, local))
          this._indexesOfCaught[local] = indexes;

      var handler = this.Clauses(attempt.Catches, 0, caught, indexes);
      var call = Call(this.TryHelper(), body);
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

    /// <summary>
    /// Whether a filter gives the same after the <c>finally</c> blocks inside the <c>try</c>: as every target
    /// has it, a type test of the exception caught, which has no effect and whose answer no block changes, and
    /// a field of it that nothing writes once the exception is made (#4466).
    /// </summary>
    private bool MayFilterLate(IrTry attempt, IrCatch clause) {
      bool IsCaught(IrExpr value) => value is IrLocalRef { Local: var tested } && tested == clause.Local;
      IrExpr Decided(IrExpr expression) => expression switch {
        IrTypeTest test when IsCaught(test.Value) => new IrConst(IrType.Bool, 1),
        IrFieldLoad { Field: var field } load when IsCaught(load.Target) && this.IsWrittenOnlyWhenMade(clause.Class, field) => new IrLocalRef(new IrLocal(field.Name, field.Type)),
        _ => IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Decided)]) : expression
      };
      return IrExceptionFilter.MayRunLate(attempt, clause.Filter is { } filter ? clause with { Filter = Decided(filter) } : clause);
    }

    /// <summary>
    /// Whether nothing but the constructors of its class writes a field, each into its own object and with no <c>try</c>
    /// and no closure, which could write behind a throw of the object itself.
    /// </summary>
    private bool IsWrittenOnlyWhenMade(IrClassType type, IrField field) {
      var constructors = type.OwnerOf(field)!.Constructors.Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
      return this._module.Functions.All(function => {
        var nodes = IrTree.Nodes(function.Body).ToList();
        if (nodes.Any(node => node is IrStep { Target: IrFieldLoad { Field: var stepped } } && ReferenceEquals(stepped, field) || node is IrRef { Place: IrFieldLoad { Field: var passed } } && ReferenceEquals(passed, field)))
          return false;

        var statements = AllStatements(function.Body).ToList();
        var stores = statements.OfType<IrFieldStore>().Where(store => ReferenceEquals(store.Field, field)).ToList();
        return stores.Count == 0 || (constructors.Contains(function.Name) && !statements.Any(statement => statement is IrTry) && !nodes.Any(node => node is IrLambda)
          && stores.All(store => store.Target is IrLocalRef { Local: var own } && own == function.Parameters[0]));
      });
    }

    private static bool Reassigns(IrBlock body, IrLocal local)
      => IrTreeStatements(body).Any(statement => statement is IrAssign assignment && assignment.Local == local) || IrTree.Nodes(body).Any(node => node is IrBind bind && bind.Local == local);

    /// <summary>The clauses from one on, for the exception a variable holds: the first whose filter holds runs, and where none is left the exception goes on.</summary>
    private List<GoStmt> Clauses(IReadOnlyList<IrCatch> clauses, int index, string caught, HashSet<IrClassType> indexes) {
      if (index == clauses.Count)
        return [new GoExprStmt(Call(Name("panic"), Name(caught)))];

      var clause = clauses[index];
      if (this.IsWritten(clause.Class))
        return this.ClauseOfClass(clauses, index, caught, indexes);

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
      GoExpr? isOfClass = null;
      if (IsAskedFor(clause.Class) && (isOfClass = this.IsOfClass(clause.Class, Name(caught), indexes)) is null)
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'catch of {clause.Class.Name} {UntoldIndex}' cannot be emitted as Go");

      if (clause.Filter is null && isOfClass is null) {
        output.AddRange(this.Statements(clause.Body.Statements));
      } else {
        var (filter, prelude) = clause.Filter is { } given ? this.Capture(given) : (null, []);
        var condition = isOfClass is null ? filter! : filter is null ? isOfClass : new GoBinary(isOfClass, "&&", filter) { Type = IrType.Bool };
        var body = this.Statements(clause.Body.Statements);
        var rest = this.Clauses(clauses, index + 1, caught, indexes);
        output.AddRange(prelude);
        if (body.Count == 0 && filter is null)
          output.Add(new GoIf(null, new GoUnary("!", condition), new GoBlock(rest), null));
        else if (Terminates(body) && !Declares(rest))
          output.AddRange([new GoIf(null, condition, new GoBlock(body), null), .. rest]);
        else
          output.Add(new GoIf(null, condition, new GoBlock(body), rest is [GoIf { Init: null } next] ? next : new GoBlockStmt(new GoBlock(rest))));
      }

      this._caught = outer;
      this._scopes.RemoveAt(this._scopes.Count - 1);
      return output;
    }

    /// <summary>
    /// A clause for a class of the module: <c>if e, ok := err.(*T); ok { … }</c>, of a class others derive from
    /// <c>if e := plyErrorAsT(err); e != nil { … }</c>. No trap and no exception of the library is of such a class,
    /// so the test misses none.
    /// </summary>
    private List<GoStmt> ClauseOfClass(IReadOnlyList<IrCatch> clauses, int index, string caught, HashSet<IrClassType> indexes) {
      var clause = clauses[index];
      this._scopes.Add([]);
      var bound = Name("_");
      if (clause.Local is { } local) {
        this._scopes[^1].Add(local);
        if (this._read.Contains(local))
          bound = Name(this.LocalName(local));

        if (!Reassigns(clause.Body, local))
          this._objects.Add(local);
      }

      GoStmt? init;
      GoExpr condition;
      if (!this._bases.Contains(clause.Class)) {
        var ok = Name(this.FreeLocal("ok"));
        (init, condition) = (new GoAssign([bound, ok], ":=", [new GoTypeAssert(Name(caught), new GoStar(Name(this._types[clause.Class])))]), ok);
      } else {
        var converted = this.Downcast(IrExceptionClass.Exception, clause.Class, Name(caught));
        (init, condition) = bound.Name == "_" ? (null, IsSome(converted)) : (new GoAssign([bound], ":=", [converted]), IsSome(bound));
      }

      var output = new List<GoStmt>();
      var outer = this._caught;
      this._caught = caught;
      if (clause.Filter is { } filter) {
        var (holds, prelude) = this.Capture(filter);
        output.AddRange(prelude);
        // The statements run for an exception of any class, for which the variable is not there yet.
        if (prelude.Count > 0 && IrTree.Nodes(filter).Any(node => node is IrLocalRef reference && reference.Local == clause.Local))
          this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'exception filter of a catch of {clause.Class.Name} that needs statements' cannot be emitted as Go");

        condition = new GoBinary(condition, "&&", holds) { Type = IrType.Bool };
      }

      var body = this.Statements(clause.Body.Statements);
      this._caught = outer;
      this._scopes.RemoveAt(this._scopes.Count - 1);
      var rest = this.Clauses(clauses, index + 1, caught, indexes);
      if (body.Count == 0 && condition is GoIdent tested)
        return [new GoIf(init, new GoUnary("!", tested), new GoBlock(rest), null)];

      return Terminates(body) && !Declares(rest)
        ? [.. output, new GoIf(init, condition, new GoBlock(body), null), .. rest]
        : [.. output, new GoIf(init, condition, new GoBlock(body), rest is [GoIf next] ? next : new GoBlockStmt(new GoBlock(rest)))];
    }

    /// <summary>The message of an exception where it is made: the one given, or the text of its class where none or <c>null</c> is.</summary>
    private IrExpr MessageOf(IrClassType type, IReadOnlyList<IrExpr> arguments)
      => arguments is not [{ Type.IsString: true } given, ..] ? new IrStrConst(IrExceptionClass.DefaultMessage(type))
        : this.MayBeNull(given) ? new IrCoalesce(this.Nullable(given), new IrStrConst(IrExceptionClass.DefaultMessage(type)))
        : given;

    /// <summary>
    /// The panic of a thrown exception: the message of one made in place as its text, computed where it is no
    /// constant (#2968); any other the error it is, which has to be one.
    /// </summary>
    private GoStmt Panic(IrExpr exception) {
      while (exception is IrCast { Value: var derived } && (IsError(derived.Type) || this.IsOwnError(derived.Type)))
        exception = derived;

      GoExpr thrown;
      if (exception is IrNew created && IsError(created.Type))
        thrown = this.ErrorOfClass(created.Type.ClassType!, this.Expression(this.MessageOf(created.Type.ClassType!, created.Arguments)));
      else if (this.IsOwnError(exception.Type))
        thrown = this.IsObject(exception) ? this.AsError(exception) : Call(this.Helper(GoHelpers.NotNilError), this.AsError(exception));
      else if (IsError(exception.Type))
        thrown = this.IsObject(exception) ? this.Expression(exception) : Call(this.Helper(GoHelpers.NotNilError), this.Expression(exception));
      else
        thrown = this.Inexpressible("throw of " + KindOf(exception));

      if (exception is IrNew { Arguments: var given } && IsError(exception.Type) && HasComputedInner(given))
        this.Inexpressible(ComputedInner);

      return new GoExprStmt(Call(Name("panic"), thrown));
    }

    /// <summary>The operations of exceptions of the library; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Exceptions(IrExpr expression) {
      switch (expression) {
        case IrNew created when IsError(created.Type):
          if (HasComputedInner(created.Arguments))
            return this.Inexpressible(ComputedInner);

          var message = this.Expression(this.MessageOf(created.Type.ClassType!, created.Arguments));
          return new GoCall(this._asksForClasses ? Name("error") : Member("errors", "New"), [this.ErrorOfClass(created.Type.ClassType!, message)]) { Type = created.Type };
        case IrTypeTest or IrAsCast or IrCast when AskedFor(expression) is { } asked:
          return this.AskForClass(expression, asked);
        case IrFieldLoad load when IsOfLibraryException(load):
          return ReferenceEquals(load.Field, IrExceptionClass.Message)
            ? new GoCall(new GoSelector(this.Expression(load.Target), ErrorMethod), []) { Type = IrType.String }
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
