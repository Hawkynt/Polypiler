using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    private readonly Dictionary<IrLocal, string> _locals = [];
    private readonly HashSet<string> _localNames = new(StringComparer.Ordinal);
    private readonly HashSet<IrLocal> _read = [];
    private readonly List<HashSet<IrLocal>> _scopes = [];

    /// <summary>The variables a closure of the function writes, which any call may change.</summary>
    private readonly HashSet<IrLocal> _shared = [];

    /// <summary>The variables that only ever hold lists made for them.</summary>
    private readonly HashSet<IrLocal> _made = [];

    /// <summary>The appends of the function being written to lists nothing but their variable can reach yet.</summary>
    private readonly HashSet<IrStmt> _private = new(ReferenceEqualityComparer.Instance);

    /// <summary>The lists that are the slice variable itself (#3853).</summary>
    private readonly HashSet<IrLocal> _slices = [];

    /// <summary>The arrays of such lists the function returns, which are the slices themselves.</summary>
    private readonly HashSet<IrExpr> _handedOver = new(ReferenceEqualityComparer.Instance);

    /// <summary>The conversions of a float in the function being written that a test proves to be exact, and the number each converts.</summary>
    private readonly Dictionary<IrExpr, IrExpr> _exact = new(ReferenceEqualityComparer.Instance);

    /// <summary>The parameters of the function being written, which Go lets go unused.</summary>
    private IReadOnlyList<IrLocal> _parameters = [];

    private IrType _result = IrType.Void;

    /// <summary>The body of the function being written; empty for the initializers of the package.</summary>
    private IrBlock _body = new([]);

    /// <summary>Starts a function, or the initializers of the package for <see langword="null"/>: no locals yet.</summary>
    private void BeginFunction(IrFunction? function) {
      this._function = function?.Name ?? "the package";
      this._locals.Clear();
      this._localNames.Clear();
      this._read.Clear();
      this._shared.Clear();
      this._made.Clear();
      this._private.Clear();
      this._slices.Clear();
      this._handedOver.Clear();
      this._found.Clear();
      this._missing.Clear();
      this._ok = null;
      this._exact.Clear();
      this._indexes.Clear();
      this._remainders.Clear();
      this._ascii = function is null ? GoAsciiTexts.None : GoAsciiTexts.Of(function);
      this._units = function is null ? [] : UnitsOf(function);
      this._scopes.Clear();
      this._prelude = [];
      this._result = function is null ? IrType.Void : this.ResultType(function);
      this._receiver = null;
      this._enclosed = null;
      this._caught = null;
      this._yield = null;
      this._body = function?.Body ?? new([]);
      this._parameters = function?.Parameters ?? [];
      this._last = function?.Body.Statements.LastOrDefault();
      this._referenced.Clear();
      this._referenced.UnionWith(this._types.Values);
      if (function is null) {
        this._referenced.UnionWith(this._packageNames);
        return;
      }

      this.FindObjects(function);
      foreach (var node in IrTree.Nodes(function.Body))
        switch (node) {
          case IrCall call when this._functions.TryGetValue(call.Function, out var called):
            this._referenced.Add(called);
            break;
          case IrNew created when this._functions.TryGetValue(created.Constructor.Function, out var constructor):
            this._referenced.Add(this._makers.GetValueOrDefault(created.Constructor.Function, constructor));
            break;
          case IrMethodCall { Method.IsStatic: true } call when this._functions.TryGetValue(call.Method.Function, out var method):
            this._referenced.Add(method);
            break;
          case IrFunctionRef value when this._functions.TryGetValue(value.Function, out var named):
            this._referenced.Add(named);
            break;
          case IrBoundMethod { Receiver: null } bound when this._functions.TryGetValue(bound.Method.Function, out var taken):
            this._referenced.Add(taken);
            break;
          case IrConstRef reference:
            this._referenced.Add(this._constants[reference.Constant.Name]);
            break;
          case IrGlobalRef global:
            this._referenced.Add(this._globals[global.Global]);
            break;
        }

      foreach (var statement in IrTreeStatements(function.Body))
        if (statement is IrGlobalAssign assignment)
          this._referenced.Add(this._globals[assignment.Global]);

      this._made.UnionWith(GoNullness.MadeLists(function));
      this._private.UnionWith(this._handed.Appends(function));
      this._slices.UnionWith(GoSliceLists.Variables(function));
      this._handedOver.UnionWith(GoSliceLists.Returned(function, this._slices));
      foreach (var (conversion, number) in GoExactIndexes.Conversions(function))
        this._exact[conversion] = number;

      this.FindIndexes(function.Body);
      this._stepped.UnionWith(Stepped(function));

      foreach (var node in IrTree.Nodes(function.Body))
        if (node is IrLocalRef reference)
          this._read.Add(reference.Local);
        else if (node is IrLambda lambda)
          this._shared.UnionWith(lambda.Captures.Where(local => Writes(lambda.Body, local)));

      this.LeaveOutCopies(function);
    }

    /// <summary>A variable read for no other than one nothing reads is one nothing reads as well (#4434): <c>k := m</c> is not written, and Go refuses <c>m</c> then.</summary>
    private void LeaveOutCopies(IrFunction function) {
      var copies = IrTreeStatements(function.Body).Select(statement => statement switch {
        IrDeclare { Local: var local, Initializer: IrLocalRef read } => (Copy: local, Source: read.Local),
        IrAssign { Local: var local, Value: IrLocalRef read } => (Copy: local, Source: read.Local),
        _ => default
      }).Where(pair => pair.Copy is not null).ToList();
      if (copies.TrueForAll(pair => this._read.Contains(pair.Copy)))
        return;

      var reads = IrTree.Nodes(function.Body).OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary();
      while (copies.FindIndex(pair => !this._read.Contains(pair.Copy)) is >= 0 and var index) {
        var source = copies[index].Source;
        copies.RemoveAt(index);
        if (--reads[source] == 0)
          this._read.Remove(source);
      }
    }

    /// <summary>The Go name of a parameter or local, the same for the whole function, no name of the package and no other local's.</summary>
    private string LocalName(IrLocal local) {
      if (this._locals.TryGetValue(local, out var name))
        return name;

      // Go calls an error err, and error is its type.
      name = GoNaming.Free(IsError(local.Type) && local.Name == "error" ? "err" : Unhelper(GoNaming.Local(local.Name)), this.Taken);
      this._localNames.Add(name);
      this._locals[local] = name;
      return name;
    }

    /// <summary>
    /// The names of the package a function names - the functions it calls, the constants, globals and
    /// types it reads - which none of its locals may take; any other name of the package a local may
    /// shadow, as Go allows.
    /// </summary>
    private readonly HashSet<string> _referenced = new(StringComparer.Ordinal);

    /// <summary>Whether a local may not take a name.</summary>
    private bool Taken(string candidate)
      => this._localNames.Contains(candidate) || this._referenced.Contains(candidate) || GoNaming.Keywords.Contains(candidate) || GoNaming.Reserved.Contains(candidate) || (this._hasStreams && candidate == StreamPackage) || candidate == package;

    /// <summary>A name for a value the writer keeps itself.</summary>
    private string Temporary() {
      var name = GoNaming.Free("t", this.Taken);
      this._localNames.Add(name);
      return name;
    }

    /// <summary>
    /// A function with its parameters grouped by type; a trailing <c>return</c> of a function without
    /// result is left out, and one with a result that Go does not see end gets <c>panic("unreachable")</c>.
    /// </summary>
    private GoFuncDecl Function(IrFunction function) {
      this.BeginFunction(function);
      if (function.IsAsync)
        this.Refuse(FunctionUnsupportedDescriptor, "function feature 'async' cannot be emitted as Go");

      if (this._members.TryGetValue(function.Name, out var member) && member.Method is not { IsStatic: true })
        this.Receiver(function);

      var parameters = this.Parameters(function.Parameters);

      foreach (var local in function.Locals)
        this.LocalName(local);

      var results = this.Results(this.ResultType(function));
      var isIterator = IrSequences.IsIterator(function);
      if (isIterator)
        (this._result, this._produced, this._yield) = (IrType.Void, function.ReturnType.Element!, this.FreeLocal("yield"));

      this._scopes.Add([.. function.Parameters]);
      var body = new List<GoStmt>();
      // A local the body reads without declaring it is declared at the top, with its zero value.
      var declared = IrTreeDeclarations(function.Body);
      foreach (var local in function.Locals.Where(local => !declared.Contains(local) && this._read.Contains(local) && !function.Parameters.Contains(local))) {
        body.Add(this.Unset(local));
        this._scopes[^1].Add(local);
      }

      body.AddRange(this.Statements(function.Body.Statements, ends: true));
      this._scopes.Clear();
      if (isIterator)
        body = [this.Iterator(function, body)];
      else if (function.ReturnType.Representation == IrType.Void && body.Count > 0 && body[^1] is GoReturn { Results.Count: 0 })
        body.RemoveAt(body.Count - 1);

      if (function.ReturnType.Representation != IrType.Void && !Terminates(body))
        body.Add(new GoExprStmt(Call(Name("panic"), new GoString("unreachable"))));

      var goName = this._functions.TryGetValue(function.Name, out var known) ? known : GoNaming.Function(function.Name, false);
      return new GoFuncDecl(goName, new GoFuncType(parameters, results), new GoBlock(body));
    }

    /// <summary>The parameters of a function, consecutive ones of a type grouped under it.</summary>
    private IReadOnlyList<GoField> Parameters(IEnumerable<IrLocal> locals) {
      var parameters = new List<GoField>();
      foreach (var parameter in locals) {
        var name = this.LocalName(parameter);
        var type = this.ParameterTypeOf(parameter);
        if (parameters.Count > 0 && GoSyntaxRewriter.Shape(parameters[^1].FieldType) == GoSyntaxRewriter.Shape(type))
          parameters[^1] = parameters[^1] with { Names = [.. parameters[^1].Names, name] };
        else
          parameters.Add(new GoField([name], type));
      }

      return parameters;
    }

    /// <summary>The result of a function, none for one that gives nothing.</summary>
    private IReadOnlyList<GoField> Results(IrType type) => type.Representation == IrType.Void ? [] : [new GoField([], this.TypeOf(type))];

    /// <summary>Every statement of a body, the body first.</summary>
    private static IEnumerable<IrStmt> IrTreeStatements(IrStmt statement) {
      yield return statement;
      var nested = statement is IrBlock block ? block.Statements : GoBlockValues.Blocks(statement).Cast<IrStmt>();
      foreach (var inner in nested)
        foreach (var descendant in IrTreeStatements(inner))
          yield return descendant;
    }

    /// <summary>The locals a body declares.</summary>
    private static HashSet<IrLocal> IrTreeDeclarations(IrBlock body) {
      var declared = new HashSet<IrLocal>();
      void Walk(IrStmt statement) {
        if (statement is IrDeclare declaration)
          declared.Add(declaration.Local);

        if (statement is IrForEachCollection loop)
          declared.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());

        if (statement is IrForEachSequence sequence)
          declared.Add(sequence.Element);

        if (statement is IrTry attempt)
          declared.UnionWith(attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>());

        if (statement is IrBlock block) {
          foreach (var inner in block.Statements)
            Walk(inner);

          return;
        }

        foreach (var nested in GoBlockValues.Blocks(statement))
          Walk(nested);
      }

      Walk(body);
      return declared;
    }

    /// <summary>The statement that runs directly in front of the one being written; <see langword="null"/> where that is not known.</summary>
    private IrStmt? _ahead;

    /// <summary>The statements of a block in a scope of their own.</summary>
    /// <param name="statements">The statements.</param>
    /// <param name="ahead">The statement directly in front of a block that stands among others.</param>
    /// <param name="ends">Whether nothing of the Go function or function literal around the block follows it.</param>
    private List<GoStmt> Statements(IReadOnlyList<IrStmt> statements, IrStmt? ahead = null, bool ends = false) {
      this._scopes.Add([]);
      var output = new List<GoStmt>();
      for (var index = 0; index < statements.Count; ++index) {
        // Nothing reaches a return behind a statement that never ends, which go vet reports. One that reads variables stays: they may have no other use.
        if (statements[index] is IrReturn { Value: null or IrConst or IrStrConst or IrNull or IrNone } && !this.Leaves(Way.Return) && Terminates(output))
          continue;

        this._ahead = index > 0 ? statements[index - 1] : ahead;
        if (index + 1 < statements.Count && this.Counted(statements, index, output)) {
          ++index;
          continue;
        }

        if (index + 1 < statements.Count && this.LookedUp(statements, index, output, ends)) {
          ++index;
          continue;
        }

        if (this.Joined(statements, index) is var count and > 1) {
          this.AppendJoined([.. statements.Skip(index).Take(count)], output);
          index += count - 1;
          continue;
        }

        this.Statement(statements[index], output, ends && index + 1 == statements.Count);
      }

      this._scopes.RemoveAt(this._scopes.Count - 1);
      return output;
    }

    /// <summary>Writes one statement with the prelude its expressions need in front of it.</summary>
    private void Statement(IrStmt statement, List<GoStmt> output, bool ends) {
      var saved = this._prelude;
      this._prelude = [];
      this.Within(statement, 1);
      try {
        var written = this.Produce(statement, ends).ToList();
        output.AddRange(this._prelude);
        output.AddRange(written);
      } finally {
        this.Within(statement, -1);
        this._prelude = saved;
      }
    }

    private bool IsDeclared(IrLocal local) => this._scopes.Any(scope => scope.Contains(local));

    /// <summary>The Go of a statement.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="ends">Whether nothing of the Go function or function literal around it follows, so that it may defer.</param>
    private IEnumerable<GoStmt> Produce(IrStmt statement, bool ends) {
      switch (statement) {
        case IrBlock block when GoResourceScopes.ScopeOf(block) is { } attempt:
          // A name is one local's in the whole function, so the resource needs no block of its own.
          return ends ? this.Statements(block.Statements, this._ahead, true) : this.InLiteral(attempt, block.Statements);
        case IrBlock block: {
          // A block that declares nothing is no scope Go needs: its statements stand in the enclosing one.
          var inner = this.Statements(block.Statements, this._ahead, ends);
          return Declares(inner) ? [new GoBlockStmt(new GoBlock(inner))] : inner;
        }
        case IrDeclare declaration:
          return this.Declare(declaration);
        case IrAssign assignment:
          return this.Assign(assignment.Local, assignment.Value);
        case IrGlobalAssign assignment:
          return Assigned(Name(this._globals[assignment.Global]), this.Expression(this.As(assignment.Value, this.PlaceType(assignment.Global))));
        case IrStore store:
          return this.Store(store);
        case IrRefStore store:
          return this.StoreThrough(store);
        case IrFieldStore store: {
          var value = this.As(store.Value, this.PlaceType(store.Field));
          var (target, written) = this.Holder(store.Target, value);
          return [new GoAssign([new GoSelector(target, this.FieldName(store.Field))], "=", [written])];
        }
        case IrExprStmt expression:
          return this.Effect(expression.Expression);
        case IrWriteLine line:
          return [new GoExprStmt(Call(Member("fmt", "Println"), this.Expression(this.MayBeNull(line.Value) ? new IrCoalesce(this.Nullable(line.Value), new IrStrConst("")) : line.Value)))];
        case IrIf conditional:
          return this.If(conditional, ends);
        case IrWhile or IrFor when this.AppendRange(statement) is { } range:
          return [range];
        case IrWhile loop:
          return this.While(loop.Condition, loop.Body, null);
        case IrFor loop:
          return this.While(loop.Condition, loop.Body, loop.Step, this.Copies(loop));
        case IrDoWhile loop:
          return this.DoWhile(loop);
        case IrForEachCollection { Collection.Type.IsList: true } loop:
          return this.AppendAll(loop) is { } append ? [append] : this.ForEachList(loop);
        case IrForEachCollection loop:
          return this.ForEachMap(loop);
        case IrForEachSequence loop:
          return this.ForEachSequence(loop);
        case IrYield produced:
          return this.Yield(produced);
        case IrYieldFrom delegated:
          return this.YieldFrom(delegated);
        case IrYieldBreak:
          return this.Stop();
        case IrSwitch choice:
          return [this.Switch(choice)];
        case IrBreak:
          return this.Jump(Way.Break);
        case IrContinue:
          return this.Jump(Way.Continue);
        case IrReturn { Value: null }:
          return this.Leaves(Way.Return) ? this.Leave(Way.Return) : [new GoReturn([])];
        case IrReturn { Value: { } value } when this.Leaves(Way.Return):
          return this.LeaveWith(this.As(value, this._result));
        case IrReturn result:
          return this.As(result.Value, this._result) is IrConditional chosen && !this.IsLookup(chosen) ? this.ReturnChoice(chosen) : [new GoReturn([this.Expression(this.As(result.Value, this._result))])];
        case IrThrow thrown:
          return [this.Panic(thrown.Exception)];
        case IrRethrow:
          return [new GoExprStmt(Call(Name("panic"), Name(this._caught!)))];
        case IrTry attempt:
          return this.Try(attempt, ends);
        default:
          this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct '{KindOf(statement)}' cannot be emitted as Go");
          return [];
      }
    }

    /// <summary>A declaration: <c>var x T</c> for none or a constant, <c>x := value</c> otherwise; nothing but the effects of the value for a local nothing reads.</summary>
    private IEnumerable<GoStmt> Declare(IrDeclare declaration) {
      var local = declaration.Local;
      if (!this._read.Contains(local))
        return declaration.Initializer is { } dropped ? this.Effect(dropped) : [];

      // A local declared again in a scope that already has it is assigned: Go allows one declaration of a name per scope.
      if (this.IsDeclared(local) && this._scopes[^1].Contains(local))
        return declaration.Initializer is { } again ? this.Assign(local, again) : [new GoAssign([Name(this.LocalName(local))], "=", [this.Zero(this.PlaceType(local))])];

      this._scopes[^1].Add(local);
      var name = this.LocalName(local);
      if (declaration.Initializer is not { } given)
        return [this.Unset(local)];

      if (this._slices.Contains(local))
        return [new GoAssign([Name(name)], ":=", [this.MadeItems((IrCollection)given)])];

      var initializer = this.As(this.Opened(local, given), this.PlaceType(local));

      if (initializer is IrConditional choice && !this.IsLookup(choice)) {
        // The variable is zero as it is declared: only the other arm assigns it.
        var choiceStatements = this.AssignChoice(Name(name), choice, this.PlaceType(local), IsZero(choice.WhenFalse));
        return [new GoVarStmt(new GoValueSpec([name], this.TypeOf(this.PlaceType(local)), [])), .. choiceStatements];
      }

      var value = this.Expression(initializer);
      if (!this.GivesType(local, initializer, value))
        return [new GoVarStmt(new GoValueSpec([name], this.TypeOf(this.PlaceType(local)), IsZero(initializer) || initializer is IrNull or IrNone ? [] : [value]))];

      return [new GoAssign([Name(name)], ":=", [value])];
    }

    /// <summary>Whether <c>:=</c> declares a local with its type, and with a value that is no constant.</summary>
    private bool GivesType(IrLocal local, IrExpr initializer, GoExpr value)
      => !(IsUntyped(value) || value is GoIdent { Name: "true" or "false" or "nil" } || initializer is IrConstRef or IrStrConst || (NeedsDeclaredType(local.Type) && !this.IsWrittenAs(initializer, local.Type)) || this.IsPointerAsError(initializer, local.Type));

    /// <summary>The declaration of a local without a value: <c>var x T</c>, or its zero where Go would leave <c>nil</c>.</summary>
    private GoStmt Unset(IrLocal local) {
      var type = this.PlaceType(local);
      return type.IsBigInt
        ? new GoAssign([Name(this.LocalName(local))], ":=", [this.Zero(type)])
        : new GoVarStmt(new GoValueSpec([this.LocalName(local)], this.TypeOf(type), []));
    }

    private static bool IsZero(IrExpr expression) => expression is IrConst { Value: 0 } constant && !(constant.Type.IsFloat && constant.Value != 0);

    /// <summary>The zero value of a type.</summary>
    private GoExpr Zero(IrType type) => type switch {
      { Kind: IrTypeKind.Bool } => Name("false"),
      { IsNumeric: true } => new GoInt(0),
      { IsBigInt: true } => this.Big(0),
      { IsString: true } => new GoString(""),
      { IsStruct: true } => new GoComposite(this.TypeOf(type), []),
      { UnionType: { } union } when IsTaggedStruct(union) => new GoComposite(this.TypeOf(type), []),
      _ => Name("nil")
    };

    /// <summary>An assignment: <c>x++</c>, <c>x += y</c> where the value is an operator on the variable itself, <c>x = value</c> otherwise.</summary>
    private IEnumerable<GoStmt> Assign(IrLocal local, IrExpr value) {
      if (!this._read.Contains(local))
        return this.Effect(value);

      value = this.As(this.Opened(local, value), this.PlaceType(local));
      var target = Name(this.LocalName(local));
      if (value is IrConditional choice && !this.IsLookup(choice)) {
        var written = this.AssignChoice(target, choice, this.PlaceType(local)).ToList();
        return written is [GoIf { Else: null } kept] && GoSyntaxRewriter.Names(kept).Count(name => name == target.Name) == 1 ? [kept, .. this.OnlyUse(local)] : written;
      }

      if (value is IrBinary { Left: IrLocalRef reference } binary && reference.Local == local && Compound(binary) is { } op && !this.MayWrite(binary.Right, local))
        return [this.Updated(target, binary, op)];

      var assigned = this.Expression(value);
      return IsItself(target, assigned) ? this.OnlyUse(local) : [new GoAssign([target], "=", [assigned]) { GivesType = this.GivesType(local, value, assigned) }];
    }

    /// <summary><c>x = value</c>; nothing for a variable assigned to itself, which changes nothing and which <c>go vet</c> reports.</summary>
    private static IReadOnlyList<GoStmt> Assigned(GoIdent target, GoExpr value) => IsItself(target, value) ? [] : [new GoAssign([target], "=", [value])];

    /// <summary>Whether a value is the variable it is assigned to.</summary>
    private static bool IsItself(GoExpr target, GoExpr value) => value is GoIdent name && target is GoIdent same && name.Name == same.Name;

    /// <summary>
    /// <c>_ = x</c> behind an assignment of a local to itself that is not written, where nothing but such assignments
    /// reads the local: to Go the assignment was a use, and it refuses a variable without one.
    /// </summary>
    private IEnumerable<GoStmt> OnlyUse(IrLocal local) {
      static int Reads(IEnumerable<IrExpr> nodes, IrLocal local) => nodes.Count(node => node is IrLocalRef reference && reference.Local == local);
      var nodes = IrTree.Nodes(this._body).ToList();
      if (this._parameters.Contains(local) || nodes.OfType<IrLambda>().Any(lambda => lambda.Parameters.Contains(local)))
        return [];

      var own = IrTreeStatements(this._body).Concat(nodes.OfType<IrLambda>().SelectMany(lambda => IrTreeStatements(lambda.Body)))
        .OfType<IrAssign>().Where(assignment => assignment.Local == local).Sum(assignment => Reads(IrTree.Nodes(assignment.Value), local));
      return Reads(nodes, local) == own ? [new GoAssign([Name("_")], "=", [Name(this.LocalName(local))])] : [];
    }

    /// <summary>The statement of <c>x = x op y</c>: <c>x++</c>, or <c>x op= y</c> with the count of a shift masked.</summary>
    private GoStmt Updated(GoExpr target, IrBinary binary, string op) {
      if (op is "+" or "-" && binary.Right is IrConst { Value: 1 } && !binary.Type.IsFloat)
        return new GoIncDec(target, op == "+");

      var right = this.Expression(binary.Right);
      if (binary.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical) {
        var mask = binary.Type.IsLong ? 63 : 31;
        right = binary.Right is IrConst constant ? new GoInt(constant.Value & mask) : new GoBinary(right, "&", new GoInt(mask));
      }

      return new GoAssign([target], op + "=", [right]);
    }

    /// <summary>The operator of an assignment <c>x op= y</c> for a binary node, where Go's operator is the IR's.</summary>
    private string? Compound(IrBinary binary) {
      var type = binary.Type;
      if (!type.IsArithmetic)
        return null;

      return binary.Op switch {
        IrBinaryOp.Add => "+",
        IrBinaryOp.Subtract => "-",
        IrBinaryOp.Multiply when !type.IsFloat || binary.Right is not IrBinary => "*",
        IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor when type.IsInteger => OperatorOf(binary.Op),
        IrBinaryOp.ShiftLeft when type.IsInteger => "<<",
        IrBinaryOp.ShiftRight when type.IsInteger => ">>",
        IrBinaryOp.Divide or IrBinaryOp.Remainder when !type.IsSigned && type.IsInteger && binary.Right is not IrConst { Value: 0 } => OperatorOf(binary.Op),
        IrBinaryOp.Divide or IrBinaryOp.Remainder when type.IsSigned && binary.Right is IrConst { Value: not 0 and not -1 } => OperatorOf(binary.Op),
        IrBinaryOp.Divide or IrBinaryOp.Remainder when type.IsInteger && this.NeverOverflows(binary) => OperatorOf(binary.Op),
        IrBinaryOp.ShiftRightLogical when type.IsInteger && !type.IsSigned => ">>",
        IrBinaryOp.Divide when type.IsFloat => "/",
        _ => null
      } is { } op && !(type.IsFloat && binary.Right is IrBinary { Op: IrBinaryOp.Multiply }) ? op : null;
    }

    /// <summary>The conditional assigned to a place: the place assigned in the arm that runs.</summary>
    /// <param name="target">The place.</param>
    /// <param name="choice">The conditional.</param>
    /// <param name="type">The type of the place.</param>
    /// <param name="isHeld">Whether the place holds the value of the second arm already.</param>
    private IEnumerable<GoStmt> AssignChoice(GoExpr target, IrConditional choice, IrType type, bool isHeld = false) {
      var (clause, condition, ((whenTrue, truePrelude), (whenFalse, falsePrelude))) = this.Chosen(choice, () => (this.Capture(this.As(choice.WhenTrue, choice.Type)), this.Capture(this.As(choice.WhenFalse, choice.Type))));
      // An arm that keeps the variable as it is has nothing to assign: go vet reports the self-assignment.
      static bool Keeps(GoExpr target, GoExpr value, List<GoStmt> prelude) => prelude.Count == 0 && IsItself(target, value);
      if (isHeld || Keeps(target, whenFalse, falsePrelude))
        return [new GoIf(clause, condition, new GoBlock([.. truePrelude, Assigned(whenTrue, choice.WhenTrue)]), null)];

      if (Keeps(target, whenTrue, truePrelude))
        return [new GoIf(clause, Not(condition), new GoBlock([.. falsePrelude, Assigned(whenFalse, choice.WhenFalse)]), null)];

      return [new GoIf(clause, condition,
        new GoBlock([.. truePrelude, Assigned(whenTrue, choice.WhenTrue)]),
        new GoBlockStmt(new GoBlock([.. falsePrelude, Assigned(whenFalse, choice.WhenFalse)])))];

      GoAssign Assigned(GoExpr value, IrExpr arm) => this.Arm(target, value, arm, choice.Type == type ? type : null);
    }

    /// <summary>What an arm of a choice assigns to a place, marked where a variable declared with the value would have the type of the place.</summary>
    /// <param name="target">The place.</param>
    /// <param name="value">The value as it is written.</param>
    /// <param name="arm">The value.</param>
    /// <param name="type">The type of the place, or <see langword="null"/> where the choice has another.</param>
    private GoAssign Arm(GoExpr target, GoExpr value, IrExpr arm, IrType? type)
      => new([target], "=", [value]) { GivesType = type is not null && !NeedsDeclaredType(type) && !IsConstant(value) && arm is not (IrConstRef or IrStrConst) && !this.IsPointerAsError(arm, type) };

    /// <summary><c>return c ? a : b</c> as <c>if c { return a }</c> and <c>return b</c>.</summary>
    private IEnumerable<GoStmt> ReturnChoice(IrConditional choice) {
      var (clause, condition, ((whenTrue, truePrelude), (whenFalse, falsePrelude))) = this.Chosen(choice, () => (this.Capture(this.As(choice.WhenTrue, choice.Type)), this.Capture(this.As(choice.WhenFalse, choice.Type))));
      return [new GoIf(clause, condition, new GoBlock([.. truePrelude, new GoReturn([whenTrue])]), null), .. falsePrelude, new GoReturn([whenFalse])];
    }

    /// <summary>
    /// What a store into a field names and the value it stores: an object that is computed is computed before the
    /// value, and so are the array and the index of a struct that is an element.
    /// </summary>
    private (GoExpr Target, GoExpr Value) Holder(IrExpr target, IrExpr value) {
      switch (target) {
        case { Type.IsObject: true }: {
          var operands = this.Operands(target, value);
          return (operands[0], operands[1]);
        }
        case IrArrayLoad element when IsSlice(element.Array.Type): {
          var operands = this.Indexed(element.Array, this.Unclamped(element.Index), value);
          return (this.ElementAt(operands[0], operands[1]) with { Type = element.Type }, operands[2]);
        }
        case IrFieldLoad load: {
          var (holder, written) = this.Holder(load.Target, value);
          return (new GoSelector(holder, this.FieldName(load.Field)) { Type = load.Type }, written);
        }
        default:
          return (this.Struct(target), this.Expression(value));
      }
    }

    /// <summary>
    /// Whether evaluating an expression writes nothing at all: only then does <c>a[i] op= y</c> read the element, or
    /// panic for its index, as if before <c>y</c>, as the IR does.
    /// </summary>
    private bool WritesNothing(IrExpr expression)
      => !IrTree.Nodes(expression).Any(node => node is IrBlockValue) && !IrEffectQuery.Of(this._module).Expression(expression).WritesAnything;

    /// <summary>A store into an array element: <c>a[i] = v</c>, <c>a[i]++</c> or <c>a[i] += y</c> where the value is an operator on the same element.</summary>
    private IEnumerable<GoStmt> Store(IrStore store) {
      if (!IsSlice(store.Array.Type)) {
        this.Inexpressible($"Store into {store.Array.Type}");
        return [];
      }

      if (store.Value is IrBinary { Left: IrArrayLoad element } binary && element.Array is IrLocalRef or IrConstRef or IrGlobalRef
        && element.Array == store.Array && this.Unclamped(element.Index) is var index && IsPlain(index) && index == this.Unclamped(store.Index) && Compound(binary) is { } op && this.WritesNothing(binary.Right)
        && binary.Op is not IrBinaryOp.ShiftLeft and not IrBinaryOp.ShiftRight and not IrBinaryOp.ShiftRightLogical) {
        var place = (GoIndex)this.Load(element);
        if (op is "+" or "-" && binary.Right is IrConst { Value: 1 } && !binary.Type.IsFloat)
          return [new GoIncDec(place, op == "+")];

        return [new GoAssign([place], op + "=", [this.Expression(binary.Right)])];
      }

      var operands = this.Indexed(store.Array, this.Unclamped(store.Index), this.As(store.Value, this.ArrayType(store.Array).Element!));
      return [new GoAssign([this.ElementAt(operands[0], operands[1])], "=", [operands[2]])];
    }

    /// <summary>
    /// An expression evaluated for its effect: a call or a step as a statement of its own, any other
    /// expression that may trap as an assignment to <c>_</c>, one that can neither trap nor change
    /// anything not at all (Go refuses an expression statement that is no call).
    /// </summary>
    private IEnumerable<GoStmt> Effect(IrExpr expression) {
      switch (expression) {
        case IrStep step when step.Target is IrLocalRef or IrGlobalRef || step.Target is IrArrayLoad { Array.Type: var stepped } && IsSlice(stepped): {
          var target = step.Target is IrArrayLoad element ? this.Load(element) : this.Expression(step.Target);
          return [this.Stepped(step, target)];
        }
        case IrCall { Function: var called } call when !this._functions.ContainsKey(called) && IrExceptionClass.ConstructorOf(called) is { } library:
          return this.Initialized(call, library);
        case IrCall or IrMethodCall or IrInvoke or IrThrowExpression or IrCursor { Op: IrCursorOp.MoveNext }:
        case IrIntrinsic change when ChangesElements(change) || IsStreamCall(change):
          return [new GoExprStmt(this.Unread(expression))];
        case IrConst or IrStrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrRefLoad:
          return [];
        case IrConditional choice:
          return this.EffectOf(choice);
        case IrIntrinsic { Op: IrIntrinsicOp.StreamRestrict } restricted:
          return this.Effect(restricted.Arguments[0]);
        case IrCollection operation when (this.MapChange(operation) ?? this.ListChange(operation)) is { } change:
          return change;
        case IrHost operation when this.HostChange(operation) is { } change:
          return change;
      }

      var value = this.Unread(expression);
      if (expression is IrNew && value is GoCall && !IsError(expression.Type))
        return [new GoExprStmt(value)];

      if (value is GoCall { Callee: GoIdent { Name: var name } } && this._byName.ContainsKey(name))
        return [new GoExprStmt(value)];

      return IsUntyped(value) || value is GoIdent ? [] : [new GoAssign([Name("_")], "=", [value])];
    }

    /// <summary>A value nothing uses: a string that may be <c>null</c> as the pointer it is, since reading through it would panic (#4690).</summary>
    private GoExpr Unread(IrExpr value) => this.Expression(this.IsPointer(value) ? this.Nullable(value) : value);

    /// <summary>
    /// An <c>if</c>, with <c>else if</c> for an else branch that is one more <c>if</c> whose condition
    /// needs no statements; where the then branch cannot fall through, the else branch follows the
    /// <c>if</c> outdented, as Go is written, unless it declares a name the enclosing block could have.
    /// </summary>
    private IEnumerable<GoStmt> If(IrIf conditional, bool ends) {
      if (this.KeyTestOf(conditional.Condition) is { } test)
        return this.LookUp(conditional, test, ends);

      var condition = this.Expression(conditional.Condition);
      var then = this.Statements(conditional.Then.Statements, ends: ends);
      if (conditional.Else is not { } otherwise)
        return [new GoIf(null, condition, new GoBlock(then), null)];

      if (Terminates(then)) {
        var outdented = this.Statements(otherwise.Statements, ends: ends);
        if (!Declares(outdented))
          return [new GoIf(null, condition, new GoBlock(then), null), .. outdented];
      }

      if (otherwise.Statements is [IrIf chained]) {
        if (this.KeyTestOf(chained.Condition) is not null || this.Capture(chained.Condition).Prelude.Count == 0) {
          var saved = this._prelude;
          this._prelude = [];
          this._scopes.Add([]);
          var inner = this.If(chained, ends).ToList();
          this._scopes.RemoveAt(this._scopes.Count - 1);
          var ahead = this._prelude;
          this._prelude = saved;
          if (inner is [GoIf elseIf] && ahead.Count == 0)
            return [new GoIf(null, condition, new GoBlock(then), elseIf)];
        }
      }

      var elseStatements = this.Statements(otherwise.Statements, ends: ends);
      return [new GoIf(null, condition, new GoBlock(then), elseStatements.Count == 0 ? null : new GoBlockStmt(new GoBlock(elseStatements)))];
    }

    /// <summary>A choice evaluated for its effect (#3068): an <c>if</c> with what the alternatives do, the test alone where neither does anything.</summary>
    private IEnumerable<GoStmt> EffectOf(IrConditional choice) {
      var (then, otherwise) = (this.Statements([new IrExprStmt(choice.WhenTrue)]), this.Statements([new IrExprStmt(choice.WhenFalse)]));
      if (then.Count == 0 && otherwise.Count == 0)
        return this.Effect(choice.Condition);

      var condition = this.Expression(choice.Condition);
      return then.Count == 0
        ? [new GoIf(null, Not(condition), new GoBlock(otherwise), null)]
        : [new GoIf(null, condition, new GoBlock(then), otherwise.Count == 0 ? null : new GoBlockStmt(new GoBlock(otherwise)))];
    }

    /// <summary>Whether statements declare a name in their own scope.</summary>
    private static bool Declares(IEnumerable<GoStmt> statements) => statements.Any(statement => statement is GoVarStmt or GoAssign { Op: ":=" });

    /// <summary>
    /// A loop that tests before every pass: <c>for c { … }</c>, <c>for { … }</c> for a condition that is
    /// always true; with a step <c>for ; c; step { … }</c>, or the step at the end of the body where no
    /// <c>continue</c> skips it. A condition that needs statements stands at the top of a <c>for { … }</c>.
    /// Beside a step, or with a step that is no simple statement while a <c>continue</c> would skip it, the loop is <c>for first := true; ; first = false</c>
    /// with the step and the test at its top.
    /// </summary>
    private IEnumerable<GoStmt> While(IrExpr conditionIr, IrBlock bodyIr, IrBlock? stepIr, IReadOnlyList<GoStmt>? copies = null) {
      var (condition, prelude) = this.Capture(conditionIr);
      var always = conditionIr is IrConst { Value: not 0 };
      List<GoStmt> body = [.. copies ?? [], .. this.Statements(bodyIr.Statements)];
      var step = stepIr is null ? [] : this.Statements(stepIr.Statements);
      var continues = Continues(bodyIr);
      if (prelude.Count == 0) {
        GoExpr? test = always ? null : condition;
        if (step.Count == 0)
          return [new GoFor(null, test, null, new GoBlock(body))];

        if (step is [GoIncDec or GoAssign { Op: not ":=" } or GoExprStmt] && test is not null)
          return [new GoFor(null, test, step[0], new GoBlock(body))];

        if (!continues)
          // The step writes the variables of the loop, not their copies of the pass.
          return [new GoFor(null, test, null, new GoBlock(copies is { Count: > 0 } ? [new GoBlockStmt(new GoBlock(body)), .. step] : [.. body, .. step]))];
      }

      if (step.Count == 0)
        return [new GoFor(null, null, null, new GoBlock([.. prelude, .. this.Exit(condition, always), .. body]))];

      var first = Name(this.Temporary());
      List<GoStmt> top = [new GoIf(null, new GoUnary("!", first), new GoBlock(step), null), .. prelude, .. this.Exit(condition, always)];
      return [new GoFor(new GoAssign([first], ":=", [Name("true")]), null, new GoAssign([first], "=", [Name("false")]), new GoBlock([.. top, .. body]))];
    }

    /// <summary><c>if !c { break }</c>, or nothing for a condition that is always true.</summary>
    private IEnumerable<GoStmt> Exit(GoExpr condition, bool always)
      => always ? [] : [new GoIf(null, Not(condition), new GoBlock([new GoBranch("break")]), null)];

    /// <summary>
    /// A loop that runs its body before the first test: <c>for { body; if !c { break } }</c>, or, where a
    /// <c>continue</c> of the body has to reach the test, <c>for first := true; ; first = false</c> with
    /// the test at the top of every pass but the first.
    /// </summary>
    private IEnumerable<GoStmt> DoWhile(IrDoWhile loop) {
      var body = this.Statements(loop.Body.Statements);
      var (condition, prelude) = this.Capture(loop.Condition);
      var always = loop.Condition is IrConst { Value: not 0 };
      if (!Continues(loop.Body))
        return [new GoFor(null, null, null, new GoBlock([.. body, .. prelude, .. this.Exit(condition, always)]))];

      var first = Name(this.Temporary());
      var test = new GoIf(null, new GoUnary("!", first), new GoBlock([.. prelude, .. this.Exit(condition, always)]), null);
      return [new GoFor(new GoAssign([first], ":=", [Name("true")]), null, new GoAssign([first], "=", [Name("false")]), new GoBlock([test, .. body]))];
    }

    /// <summary>Whether a <c>continue</c> of the body, outside its inner loops, continues the loop.</summary>
    private static bool Continues(IrBlock body) {
      bool Walk(IrStmt statement) => statement switch {
        IrContinue => true,
        IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
        IrBlock block => block.Statements.Any(Walk),
        _ => IrTree.Blocks(statement).Any(Walk)
      };

      return body.Statements.Any(Walk);
    }

    /// <summary>
    /// A counted loop <c>for i := a; c; step { … }</c>: the declaration before an <c>IrFor</c> becomes its
    /// init clause when the condition needs no statements and the step is one simple statement.
    /// </summary>
    private bool Counted(IReadOnlyList<IrStmt> statements, int index, List<GoStmt> output) {
      var (local, initializer, declare) = statements[index] switch {
        IrDeclare { Initializer: { } value } declaration => (declaration.Local, value, true),
        IrAssign assignment => (assignment.Local, assignment.Value, false),
        _ => (null!, null!, false)
      };
      if (local is null || !this._read.Contains(local) || initializer is IrConditional)
        return false;

      // A declared counter moves into the clause only when nothing after the loop reads it.
      if (declare && statements.Skip(index + 2).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef reference && reference.Local == local))
        return false;

      if (!declare && !this.IsDeclared(local))
        return false;

      IrExpr condition;
      IReadOnlyList<IrStmt> body;
      IrStmt step;
      switch (statements[index + 1]) {
        case IrFor { Step.Statements: [var only] } loop:
          (condition, body, step) = (loop.Condition, loop.Body.Statements, only);
          break;
        case IrWhile { Body.Statements: [.., var trailing] } loop when Steps(trailing, local) && !Continues(loop.Body):
          (condition, body, step) = (loop.Condition, loop.Body.Statements.Take(loop.Body.Statements.Count - 1).ToList(), trailing);
          break;
        default:
          return false;
      }

      if (declare && (this.AppendAll(local, initializer, condition, body, step) ?? this.AppendRange(local, initializer, condition, body, step)
        ?? this.CopyAll(local, initializer, condition, body, step)) is { } whole) {
        output.Add(whole);
        return true;
      }

      // The assignment stays, and the loop is written on its own.
      if (!declare && this.AppendRange(statements[index + 1]) is not null)
        return false;

      // The last statement of a while may read a variable of the body, which the clause of the loop does not see.
      var declared = IrTreeDeclarations(new IrBlock(body));
      if (IrTree.Nodes(step).Any(node => node is IrLocalRef reference && declared.Contains(reference.Local)))
        return false;

      // A closure of the body that captures the counter sees one variable for every pass in the IR unless
      // the loop lists it as a variable of its own per pass: Go's for clause gives every pass its own from 1.22.
      // Before, and for a variable of the pass beside the counter, the body makes a copy (#3729).
      var isOfTheClause = declare && this.Has(GoCapabilities.PerIterationLoopVariables);
      var counted = statements[index + 1] as IrFor;
      if (Captured(body, local) && counted?.PerIteration.Contains(local) != true)
        return false;

      if (IrTree.Nodes(condition).Any(node => node is IrConditional or IrStep or IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr }))
        return false;

      var saved = this._prelude;
      this._prelude = [];
      try {
        var value = this.Expression(initializer);
        var (_, conditionPrelude) = this.Capture(condition);
        if (this._prelude.Count > 0 || conditionPrelude.Count > 0)
          return false;

        this._scopes.Add(declare ? [local] : []);
        var name = Name(this.LocalName(local));
        var post = this.Statements([step]);
        if (post is not [GoIncDec or GoAssign { Op: not ":=" }] || this._prelude.Count > 0) {
          this._scopes.RemoveAt(this._scopes.Count - 1);
          return false;
        }

        var init = declare ? new GoAssign([name], ":=", [this.Typed(value, local.Type)]) : Assigned(name, value).SingleOrDefault();
        var test = this.Expression(condition);
        this.Within(statements[index + 1], 1);
        List<GoStmt> written = [.. counted is null ? [] : this.Copies(counted, isOfTheClause ? local : null), .. this.Statements(body)];
        this.Within(statements[index + 1], -1);
        this._scopes.RemoveAt(this._scopes.Count - 1);
        var always = condition is IrConst { Value: not 0 };
        output.Add(declare && this.Ranged(local, initializer, condition, body, step, written) is { } ranged ? ranged : new GoFor(init, always ? null : test, post[0], new GoBlock(written)));
        return true;
      } finally {
        this._prelude = saved;
      }
    }

    /// <summary>
    /// <c>i := i</c> at the top of the body for every variable of the pass (<see cref="IrFor.PerIteration"/>) that a
    /// closure captures and that is not of the clause Go gives every pass itself (#3729). The copy stands for the
    /// variable only as long as nothing in the pass writes it and the condition and the step make no closure of it.
    /// </summary>
    private IReadOnlyList<GoStmt> Copies(IrFor loop, IrLocal? ofTheClause = null) {
      var copies = new List<GoStmt>();
      IReadOnlyList<IrStmt> around = [new IrExprStmt(loop.Condition), .. loop.Step.Statements];
      foreach (var local in loop.PerIteration.Where(local => local != ofTheClause)) {
        var isCaptured = Captured(loop.Body.Statements, local);
        if (Captured(around, local) || (isCaptured && (Writes(loop.Body, local) || this._shared.Contains(local))))
          this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'per-iteration loop variable {local.Name} captured by a closure' cannot be emitted as Go in profile '{profile.Name}'");
        else if (isCaptured)
          copies.Add(new GoAssign([Name(this.LocalName(local))], ":=", [Name(this.LocalName(local))]));
      }

      return copies;
    }

    /// <summary>Whether a closure of some statements captures a local.</summary>
    private static bool Captured(IEnumerable<IrStmt> statements, IrLocal local)
      => statements.SelectMany(IrTree.Nodes).OfType<IrLambda>().Any(lambda => lambda.Captures.Contains(local));

    /// <summary>Whether a statement steps a local: an assignment to it or a step of it.</summary>
    private static bool Steps(IrStmt statement, IrLocal local) => statement switch {
      IrAssign assignment => assignment.Local == local,
      IrExprStmt { Expression: IrStep { Target: IrLocalRef reference } } => reference.Local == local,
      _ => false
    };

    /// <summary>A switch on an integer: one clause per section, no <c>fallthrough</c>, the <c>break</c> that ends a section left out.</summary>
    private GoSwitch Switch(IrSwitch choice) {
      var value = this.Expression(choice.Value);
      var clauses = new List<GoCaseClause>();
      foreach (var section in choice.Sections) {
        var statements = section.Body.Statements;
        if (statements.Count > 0 && statements[^1] is IrBreak)
          statements = [.. statements.Take(statements.Count - 1)];

        var body = this.Statements(statements);
        IReadOnlyList<GoExpr>? labels = section.IsDefault ? null : [.. section.Labels.Select(label => this.Literal(choice.Value.Type, label))];
        clauses.Add(new GoCaseClause(labels, body));
      }

      return new GoSwitch(null, value, clauses);
    }

    /// <summary>
    /// Whether statements end in a terminating statement (The Go Programming Language Specification,
    /// "Terminating statements"), after which Go needs no <c>return</c>.
    /// </summary>
    private static bool Terminates(IReadOnlyList<GoStmt> statements) => statements.Count > 0 && Terminates(statements[^1]);

    private static bool Terminates(GoStmt statement) => statement switch {
      GoReturn => true,
      GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: "panic" } } } => true,
      GoBlockStmt block => Terminates(block.Body.Statements),
      GoIf { Else: { } otherwise } conditional => Terminates(conditional.Then.Statements) && Terminates(otherwise),
      GoFor { Condition: null } loop => !Breaks(loop.Body.Statements, null),
      GoSwitch choice => choice.Clauses.Any(clause => clause.Values is null)
        && choice.Clauses.All(clause => Terminates(clause.Body) && !Breaks(clause.Body, null)),
      GoLabeled labeled => Terminates(labeled.Statement),
      _ => false
    };

    /// <summary>Whether statements hold a <c>break</c> of the statement they are in: one without a label outside inner loops and switches.</summary>
    private static bool Breaks(IEnumerable<GoStmt> statements, string? label) => statements.Any(statement => statement switch {
      GoBranch { Keyword: "break", Label: null } => true,
      GoBranch { Keyword: "break" } branch => branch.Label == label,
      GoBlockStmt block => Breaks(block.Body.Statements, label),
      GoIf conditional => Breaks(conditional.Then.Statements, label) || (conditional.Else is { } otherwise && Breaks([otherwise], label)),
      GoLabeled labeled => Breaks([labeled.Statement], label),
      _ => false
    });

  }

}
