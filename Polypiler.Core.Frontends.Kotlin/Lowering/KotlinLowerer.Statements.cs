using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>The statements of a block in a scope of their own, appended.</summary>
  private void Block(KBlock block, List<IrStmt> into) => this.Scoped(() => {
    foreach (var statement in block.Statements) {
      this.Statement(statement, into);
      // Nothing runs after a variable whose value throws, and what reads it has no value to read.
      if (statement is KVariable { Initializer: { } value } && this.Raises(value))
        break;
    }

    return 0;
  });

  /// <summary>A body - a block or one statement - as a block of the IR, in a scope of its own.</summary>
  private IrBlock Body(KNode body) {
    var statements = new List<IrStmt>();
    if (body is KBlock block)
      this.Block(block, statements);
    else
      this.Scoped(() => {
        this.Statement((KStatement)body, statements);
        return 0;
      });

    return new IrBlock(statements);
  }

  private void Statement(KStatement statement, List<IrStmt> into) {
    var outer = this.EnterSource(statement);
    try {
      this.LowerStatement(statement, into);
    } finally {
      this._source = outer;
    }
  }

  /// <summary>A statement lowered in the source it stands in.</summary>
  private void LowerStatement(KStatement statement, List<IrStmt> into) {
    switch (statement) {
      case KBlock block:
        this.Block(block, into);
        break;
      case KVariable { Delegate: not null } delegated:
        throw Refuse(KotlinFrontend.Function, delegated, $"the local delegated property '{delegated.Name}' is outside the imported subset");
      case KVariable variable:
        this.Declare(variable, into);
        break;
      case KDestructuring destructuring:
        this.Destructure(destructuring, into);
        break;
      case KAssignment assignment:
        this.Assignment(assignment, into);
        break;
      case KExpressionStatement { Expression: var expression }:
        this.ExpressionStatement(expression, into);
        break;
      case KWhile loop:
        this.While(loop, into);
        break;
      case KDoWhile loop:
        this.DoWhile(loop, into);
        break;
      case KFor loop:
        this.For(loop, into);
        break;
      case KBreak or KContinue:
        this.Jump(statement, into);
        break;
      case KReturn result:
        this.Returned(result, into);
        break;
      case Spliced spliced:
        spliced.Emit(into);
        break;
      case KLocalClass:
        // Declared with the classes of the file, before any body is lowered.
        break;
      default:
        this.DeclareLocalFunction(((KLocalFunction)statement).Function, into);
        break;
    }
  }

  /// <summary>
  /// <c>val</c> or <c>var</c>: a local of the declared type, or of the type of its value; a value of
  /// an <c>if</c> or a <c>when</c> with statements in its branches is assigned in each branch.
  /// </summary>
  /// <summary><c>val (a, b) = value</c>: the value once, then each name its <c>componentN()</c>, in order.</summary>
  private void Destructure(KDestructuring destructuring, List<IrStmt> into) {
    if (this.DestructureMatch(destructuring, into))
      return;

    var value = this.Expression(destructuring.Initializer, null);
    if (value.Type.IsList) {
      this.DestructureList(destructuring, this.Value(value), into);
      return;
    }

    if (this.ContainerOf(value.Type) is not { } container)
      throw Refuse(KotlinFrontend.Type, destructuring, $"the destructuring of {this.An(value)} is outside the imported subset");

    var whole = this.Once(value, "destructured");
    for (var index = 0; index < destructuring.Names.Count; ++index) {
      if (destructuring.Names[index] == "_")
        continue;

      if (this.IsTuple(container)) {
        if (index >= container.Fields.Count)
          throw Refuse(KotlinFrontend.Function, destructuring, $"a {container.Name} has no component{index + 1}()");

        var field = container.Fields[index];
        var named = this.NewLocal(destructuring.Names[index], field.Type);
        this.Flush(into);
        into.Add(new IrDeclare(named, new IrFieldLoad(whole, field)));
        this.Scope.Add(destructuring.Names[index], new Variable(named, destructuring.Mutable));
        continue;
      }

      var component = $"component{index + 1}";
      if (!container.Methods.TryGetValue(component, out var methods))
        throw Refuse(KotlinFrontend.Function, destructuring, $"the class '{container.Name}' has no function '{component}'");

      var part = this.UserCall(component, methods, new KCall(new KName(component) { At = destructuring.At }, [], null) { At = destructuring.At }, whole);
      var local = this.NewLocal(destructuring.Names[index], part.Type);
      this.Flush(into);
      into.Add(new IrDeclare(local, part));
      this.Scope.Add(destructuring.Names[index], new Variable(local, destructuring.Mutable));
    }
  }

  /// <summary>
  /// <c>val (a, b) = list</c> (#4136): the list once, then each name <c>componentN()</c>, which is <c>get(N - 1)</c> and
  /// throws <c>IndexOutOfBoundsException</c> past the end. The library declares <c>component1()</c> to
  /// <c>component5()</c> of a <c>List</c>, so six names or more are refused, as kotlinc refuses them.
  /// </summary>
  private void DestructureList(KDestructuring destructuring, IrExpr value, List<IrStmt> into) {
    if (destructuring.Names.Count > ListComponents)
      throw Refuse(KotlinFrontend.Function, destructuring, $"a List has no component{ListComponents + 1}()");

    var list = this.Once(value, "destructured");
    for (var index = 0; index < destructuring.Names.Count; ++index) {
      if (destructuring.Names[index] == "_")
        continue;

      var local = this.NewLocal(destructuring.Names[index], value.Type.Element!);
      var element = this.ListElement(list, Integer(index));
      this.Flush(into);
      into.Add(new IrDeclare(local, element));
      this.Scope.Add(destructuring.Names[index], new Variable(local, destructuring.Mutable));
    }
  }

  /// <summary>How many <c>componentN()</c> functions the library declares for a <c>List</c>.</summary>
  private const int ListComponents = 5;

  private void Declare(KVariable variable, List<IrStmt> into) {
    var declared = variable.Type is { } type ? this.TypeOf(type) : null;
    if (variable.Initializer is null) {
      if (declared is null)
        throw Refuse(KotlinFrontend.Function, variable, $"the variable '{variable.Name}' has neither a type nor a value");

      var uninitialised = this.NewLocal(variable.Name, declared);
      into.Add(new IrDeclare(uninitialised, null));
      // A val without its value is assigned once later, which Kotlin's definite assignment checked.
      this.Scope.Add(variable.Name, new Variable(uninitialised, true));
      this.MarkChar(uninitialised, variable.Type);
      return;
    }

    if (this.Raises(variable.Initializer)) {
      this.ExpressionStatement(variable.Initializer, into);
      return;
    }

    if (this.DeclareOperatingSystemName(variable, variable.Initializer, into))
      return;

    if (this.Branching(variable.Initializer) && (declared ?? this.BranchType(variable.Initializer)) is { } branchType) {
      var target = this.NewLocal(variable.Name, branchType);
      into.Add(new IrDeclare(target, null));
      this.Assigned(variable.Initializer, target, into);
      this.Scope.Add(variable.Name, new Variable(target, variable.Mutable));
      this.MarkChar(target, variable.Type, variable.Initializer);
      return;
    }

    var value = this.Expression(variable.Initializer, declared);
    if (this.IsUnit(value))
      throw Refuse(KotlinFrontend.Function, variable, "Unit as a value is outside the imported subset");

    var local = this.NewLocal(variable.Name, declared ?? value.Type);
    this.RememberRegexLocal(local, value, variable.Mutable);
    value = this.Coerce(value, local.Type, variable.Initializer);
    this.Flush(into);
    into.Add(new IrDeclare(local, value));
    this.Scope.Add(variable.Name, new Variable(local, variable.Mutable));
    this.MarkChar(local, variable.Type, variable.Initializer);
    if (variable.Type is null && this.IsChar(value))
      this._charLocals.Add(local);
  }

  /// <summary>Whether a value is an <c>if</c> or a <c>when</c> whose branches hold more than one expression, or a <c>try</c>, which lowers to statements.</summary>
  private bool Branching(KExpression value) => (this.Caught(value) ?? value) switch {
    KIf { Else: not null } conditional => IsStatements(conditional.Then) || IsStatements(conditional.Else)
      || conditional.Else is KExpressionStatement { Expression: var inner } && inner is KIf or KWhen && this.Branching(inner),
    KWhen or KTry => true,
    _ => false
  };

  private static bool IsStatements(KNode? branch)
    => branch is KBlock { Statements.Count: not 1 } or KBlock { Statements: [not KExpressionStatement] } or KReturn or KBreak or KContinue;

  /// <summary>The type of the value of a branching <c>if</c> or <c>when</c>: the nearest supertype its branches of objects share, else that of its first branch that has one.</summary>
  private IrType? BranchType(KExpression value) {
    value = this.Caught(value) ?? value;
    var branches = value switch {
      KIf conditional => new[] { conditional.Then, conditional.Else! },
      KWhen choice => [.. choice.Entries.Select(entry => entry.Body)],
      KTry attempt => [attempt.Body, .. attempt.Catches],
      _ => []
    };
    // A branch of null anywhere makes the value nullable: if (c) x else null.
    var nullable = branches.Any(branch => Last(branch) is KNull);
    var found = new List<IrType>();
    foreach (var branch in branches) {
      if (Last(branch) is not { } last || Throws(last) || last is KJumpExpression)
        continue;

      // A branch of null makes the value nullable; its type is that of another branch.
      if (last is KNull) {
        nullable = true;
        continue;
      }

      // Typing the last expression must leave nothing behind: no local, no statement.
      var type = this.Probe(() => this.Scoped(() => {
        // The branches of a when that declares its subject read it.
        if (value is KWhen { Subject: KWhenVariable subject })
          this.Subject(subject);

        // A catch clause's block sees the exception, of the class every exception derives from.
        if (branch is KCatch { Name.Length: > 0 } clause)
          this.Scope.Add(clause.Name, new Variable(this.NewLocal(clause.Name, IrExceptionClass.Reference), false));

        if ((branch is KCatch caught ? caught.Body : branch) is KBlock block)
          foreach (var statement in block.Statements.Take(block.Statements.Count - 1))
            if (statement is KVariable variable)
              this.Declare(variable, []);

        // A branch that ends in branches has the type of theirs, which see the variables it declares (#4787).
        return this.Branching(last) ? this.BranchType(last) : this.GivenType(last);
      }));
      if (type is null)
        continue;

      found.Add(type);
      if (this.Branching(last))
        continue;


      // Branches of objects have the nearest supertype they share (#2921); other branches the first one's type.
      if (!type.IsObject && !(type.IsOptional && type.Underlying!.IsObject)) {
        // A later branch may still be null where the first is not (#4639).
        nullable |= !type.IsOptional && branches.SkipWhile(other => !ReferenceEquals(other, branch)).Skip(1).Any(other => this.BranchMayGiveNull(value, other));
        break;
      }
    }

    if (found.Count == 0)
      return null;

    var plain = found.Select(type => type.IsOptional ? type.Underlying! : type).ToList();
    var common = plain.All(type => type.IsObject) ? this.CommonType(plain) : plain[0];
    if (!plain.All(type => type.IsAssignableTo(common)))
      common = plain[0];

    var optional = found.FirstOrDefault(type => type.IsOptional);
    var result = optional is null ? common : optional.Underlying == common ? optional : IrType.Optional(common, optional.Missing);
    return nullable && !result.IsOptional ? Nullable(result, value) : result;
  }

  /// <summary>Whether a branch of a branching value, taken alone, may give <c>null</c>; one whose type waits for that of another tells nothing.</summary>
  private bool BranchMayGiveNull(KExpression value, KNode branch) {
    var nothing = new KBlock([new KBreak(null) { At = value.At }]) { At = value.At };
    KExpression alone = value switch {
      KIf conditional => conditional with { Then = branch, Else = nothing },
      KWhen choice => choice with { Entries = [.. choice.Entries.Where(entry => ReferenceEquals(entry.Body, branch))] },
      _ => (KTry)value with { Body = nothing, Catches = [(KCatch)branch] }
    };
    try {
      return this.BranchType(alone) is { IsOptional: true };
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>Whether an expression always throws: <c>throw e</c>, <c>error(message)</c>.</summary>
  private static bool Throws(KExpression value) => value is KThrowExpression or KCall { Callee: KName { Name: "error" }, Arguments.Count: 1 };

  /// <summary>
  /// Whether a value always throws where it stands as a whole statement's, so that the statement is the throw (#4503):
  /// <c>throw e</c>, or the library's <c>error(message)</c>, not a function of the program of that name.
  /// </summary>
  private bool Raises(KExpression value) => value is KThrowExpression
    || Throws(value) && this.Probe(() => this.Expression(value, IrType.I32)) is IrThrowExpression;

  /// <summary>The expression a branch ends with, or <see langword="null"/>.</summary>
  private static KExpression? Last(KNode branch) => branch switch {
    KCatch clause => Last(clause.Body),
    KBlock { Statements: [.., KExpressionStatement { Expression: var last }] } => last,
    KBlock { Statements: [.., KReturn or KBreak or KContinue] } => new KJumpExpression(new KBreak(null)),
    KExpressionStatement { Expression: var single } => single,
    KReturn or KBreak or KContinue => new KJumpExpression(new KBreak(null)),
    _ => null
  };

  /// <summary>
  /// An <c>if</c> or a <c>when</c> whose value goes to a local: each branch's statements, then the
  /// assignment of its last expression; a branch that ends in a jump or a throw assigns nothing.
  /// </summary>
  private void Assigned(KExpression value, IrLocal target, List<IrStmt> into) {
    value = this.Caught(value) ?? value;
    void Branch(KNode branch, List<IrStmt> statements) => this.Scoped(() => {
      var block = branch as KBlock ?? new KBlock([(KStatement)branch]);
      foreach (var statement in block.Statements.Take(block.Statements.Count - 1))
        this.Statement(statement, statements);

      switch (block.Statements.LastOrDefault()) {
        case KExpressionStatement { Expression: var last } when this.Branching(last):
          this.Assigned(last, target, statements);
          break;
        case KExpressionStatement { Expression: var raise } when Throws(raise):
          this.ExpressionStatement(raise, statements);
          break;
        case KExpressionStatement { Expression: var last }:
          var lowered = this.Coerce(this.Expression(last, target.Type), target.Type, last);
          this.Flush(statements);
          statements.Add(new IrAssign(target, lowered));
          break;
        case { } other:
          this.Statement(other, statements);
          break;
        default:
          throw Refuse(KotlinFrontend.Control, branch, "an empty branch has no value");
      }

      return 0;
    });

    switch (value) {
      case KIf conditional: {
        var condition = this.Condition(conditional.Condition);
        this.Flush(into);
        var then = new List<IrStmt>();
        var otherwise = new List<IrStmt>();
        this.Narrowed(this.Proven(conditional.Condition, true), () => Branch(conditional.Then, then));
        this.Narrowed(this.Proven(conditional.Condition, false), () => Branch(conditional.Else!, otherwise));
        into.Add(new IrIf(condition, new IrBlock(then), new IrBlock(otherwise)));
        break;
      }
      case KWhen choice:
        this.When(choice, into, (body, statements) => Branch(body, statements), value: true);
        break;
      case KTry attempt:
        into.Add(this.Try(attempt, Branch));
        break;
    }
  }

  /// <summary>The call of the statement being lowered, whose value nothing reads; <see langword="null"/> elsewhere.</summary>
  private KCall? _discarded;

  /// <summary>Whether an expression is lowered where its value is dropped, so the name <c>Unit</c> may stand there.</summary>
  private bool _dropping;

  /// <summary>An expression evaluated for its effect: a call, an increment, a branching statement, a <c>println</c>.</summary>
  private void ExpressionStatement(KExpression expression, List<IrStmt> into) {
    switch (expression) {
      case KIf conditional: {
        var condition = this.Condition(conditional.Condition);
        this.Flush(into);
        var then = this.Narrowed(this.Proven(conditional.Condition, true), () => this.Body(conditional.Then));
        IrBlock? otherwise = conditional.Else is { } branch ? this.Narrowed(this.Proven(conditional.Condition, false), () => this.Body(branch)) : null;
        into.Add(new IrIf(condition, then, otherwise is { Statements.Count: 0 } ? null : otherwise));
        // if (x !is T) return: what follows holds x to be a T, until the block ends.
        if (otherwise is null && then.Statements is [.., IrReturn or IrThrow or IrBreak or IrContinue])
          this._narrowings.AddRange(this.Proven(conditional.Condition, false));

        return;
      }
      case KWhen choice:
        this.When(choice, into, (body, statements) => statements.AddRange(this.Body(body).Statements), value: false);
        return;
      case KTry attempt:
        into.Add(this.Try(attempt, (body, statements) => statements.AddRange(this.Body(body).Statements)));
        return;
      case KCall or KMember when (Ignored(expression) ?? this.Caught(expression)) is { } attempt:
        this.ExpressionStatement(attempt, into);
        return;
      case KThrowExpression raise:
        var exception = this.Expression(raise.Value, null);
        this.Flush(into);
        into.Add(new IrThrow(exception));
        return;
      case KCall { Callee: KName { Name: "error" }, Arguments: [_] } when this.Probe(() => this.Expression(expression, null)) is IrThrowExpression:
        var thrown = (IrThrowExpression)this.Expression(expression, null);
        this.Flush(into);
        into.Add(new IrThrow(thrown.Exception));
        return;
      case KPostfix { Operator: "++" or "--", Operand: KName global } when this.Scope.Find(global.Name) is null:
        this.Assignment(new KAssignment(global, ((KPostfix)expression).Operator[0] + "=", new KInteger(1, false, false) { At = expression.At }) { At = expression.At }, into);
        return;
      case KPrefix { Operator: "++" or "--", Operand: KName global } when this.Scope.Find(global.Name) is null:
        this.Assignment(new KAssignment(global, ((KPrefix)expression).Operator[0] + "=", new KInteger(1, false, false) { At = expression.At }) { At = expression.At }, into);
        return;
      case KPostfix { Operator: "++" or "--", Operand: KMember property }:
        this.Assignment(new KAssignment(property, ((KPostfix)expression).Operator[0] + "=", new KInteger(1, false, false) { At = expression.At }) { At = expression.At }, into);
        return;
      case KPrefix { Operator: "++" or "--", Operand: KMember property }:
        this.Assignment(new KAssignment(property, ((KPrefix)expression).Operator[0] + "=", new KInteger(1, false, false) { At = expression.At }) { At = expression.At }, into);
        return;
      case KPostfix { Operator: "++" or "--", Operand: KIndex element } postfix when this.IsListElement(element):
        this.ElementStep(element, postfix.Operator == "++", true, false, into);
        return;
      case KPrefix { Operator: "++" or "--", Operand: KIndex element } prefix when this.IsListElement(element):
        this.ElementStep(element, prefix.Operator == "++", false, false, into);
        return;
      case KPostfix { Operator: "++" or "--" } or KPrefix { Operator: "++" or "--" }:
        var step = this.Expression(expression, null);
        this.Flush(into);
        into.Add(new IrExprStmt(step));
        return;
      case KCall { Callee: KName { Name: "println" or "print" } } call:
        this.Print(call, into);
        return;
      case KCall { Callee: KName { Name: ("require" or "check") and var named } } call when call.Arguments.Count == 1 && !this.DeclaresFunction(named):
        this.Requirement(call, into);
        return;
      case KCall { Callee: KName { Name: ("requireNotNull" or "checkNotNull") and var named } } call
        when call.Arguments.Count == 1 && call.Arguments[0] is not (KNamedArgument or KSpread) && !this.DeclaresFunction(named):
        this.RequiredStatement(call, into);
        return;
      case KCall { Callee: KName { Name: "repeat" }, Trailing: { } body } call when call.Arguments.Count == 1:
        this.Repeat(call, body, into);
        return;
    }

    // A call whose value nothing reads may lower to a plainer form (#2775).
    var discarded = this._discarded;
    this._discarded = expression as KCall;
    var dropping = this._dropping;
    this._dropping = expression is KName; // not what stands inside it: the argument of a dropped call is kept
    IrExpr lowered;
    try {
      lowered = this.Expression(expression, null);
    } finally {
      this._discarded = discarded;
      this._dropping = dropping;
    }

    this.Flush(into);
    if (lowered is IrThrowExpression raised)
      into.Add(new IrThrow(raised.Exception));
    else if (lowered is not (IrConst or IrLocalRef or IrStrConst or IrConstRef or IrGlobalRef))
      into.Add(new IrExprStmt(lowered));
  }

  /// <summary><c>println(text)</c>: the line of a string, or of the text Kotlin gives a value; <c>print</c> has no line of its own in the IR.</summary>
  private void Print(KCall call, List<IrStmt> into) {
    if (((KName)call.Callee).Name == "print")
      throw Refuse(KotlinFrontend.Function, call, "print without a line break has no form in the IR, which writes lines");

    var text = call.Arguments.Count switch {
      0 => new IrStrConst(""),
      1 => this.Text(this.Expression(call.Arguments[0], null), call.Arguments[0]),
      _ => throw Refuse(KotlinFrontend.Function, call, "println takes one argument")
    };
    this.Flush(into);
    into.Add(new IrWriteLine(text));
  }

  /// <summary>
  /// <c>require(condition)</c> and <c>check(condition)</c>, with the message of a trailing lambda:
  /// the throw of an <c>IllegalArgumentException</c> or an <c>IllegalStateException</c> where the
  /// condition fails, with Kotlin's messages <c>Failed requirement.</c> and <c>Check failed.</c>.
  /// </summary>
  private void Requirement(KCall call, List<IrStmt> into) {
    var require = ((KName)call.Callee).Name == "require";
    var condition = this.Condition(call.Arguments[0]);
    IrExpr message = new IrStrConst(require ? "Failed requirement." : "Check failed.");
    if (call.Trailing is { Parameters.Count: 0, Body: [KExpressionStatement { Expression: var text }] })
      message = this.Text(this.Expression(text, IrType.String), text);
    else if (call.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, call, $"the message of {(require ? "require" : "check")} is one expression");

    this.Flush(into);
    var type = require ? IrExceptionClass.ArgumentException : IrExceptionClass.InvalidOperationException;
    into.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, condition), new IrBlock([new IrThrow(this.NewException(type, message))]), null));
  }

  /// <summary><c>repeat(n) { … }</c>: a loop over <c>0 until n</c> whose variable is the lambda's parameter, <c>it</c> by default; with a <c>return@repeat</c> or a return to its label, the action inlined in each pass, which the return leaves.</summary>
  private void Repeat(KCall call, KLambda body, List<IrStmt> into) {
    if (body.Parameters.Count > 1)
      throw Refuse(KotlinFrontend.Function, body, "the action of repeat takes one parameter, the index");

    // A return to the action leaves one pass (#3418): the action is then inlined as the lambda of forEach is.
    var label = body.Label ?? "repeat";
    if (KotlinAstWalker.Descendants(body).Any(pair => pair.Node is KReturn { Label: var target } && target == label)) {
      var range = new KBinary(new KInteger(0, false, false) { At = call.At }, "until", call.Arguments[0]) { At = call.At };
      this.Each(range, into, (value, _, statements) => this.Inline(body, "repeat", [value], IrType.Void, statements));
      return;
    }

    var name = body.Parameters.Count == 1 ? body.Parameters[0].Name : "it";
    var loop = new KFor(null, name, new KBinary(new KInteger(0, false, false) { At = call.At }, "until", call.Arguments[0]) { At = call.At }, new KBlock(body.Body) { At = body.At }) { At = call.At };
    this.For(loop, into);
  }

  /// <summary>The return of a value: a branching value returned from each branch.</summary>
  private void Return(KExpression value, List<IrStmt> into) {
    var result = this.ResultType;
    if (result == IrType.Void) {
      this.ExpressionStatement(value, into);
      into.Add(new IrReturn(null));
      return;
    }

    if (this.Branching(value)) {
      var target = this.NewLocal("result", result);
      into.Add(new IrDeclare(target, null));
      this.Assigned(value, target, into);
      into.Add(new IrReturn(new IrLocalRef(target)));
      return;
    }

    if (value is KJumpExpression || this.Raises(value)) {
      this.ExpressionStatement(value, into);
      return;
    }

    var lowered = this.Coerce(this.Expression(value, result), result, value);
    this.Flush(into);
    into.Add(new IrReturn(lowered));
  }

  /// <summary>A condition, which must be a truth value.</summary>
  private IrExpr Condition(KExpression condition) {
    var lowered = this.Value(this.Expression(condition, IrType.Bool));
    return lowered.Type == IrType.Bool ? lowered : throw Refuse(KotlinFrontend.Control, condition, $"a condition of the type {this.Spelled(lowered)}, where Kotlin takes a Boolean");
  }

  #region Assignments

  private void Assignment(KAssignment assignment, List<IrStmt> into) {
    // v = error("…") is the throw (#4503), after the receiver and the index of the place, which Kotlin evaluates first.
    if (this.Raises(assignment.Value))
      this.After(PlaceOperands(assignment.Target), () => {
        this.ExpressionStatement(assignment.Value, into);
        return 0;
      });
    else
      this.StoredInOrder(assignment, into);
  }

  private void StoredInOrder(KAssignment assignment, List<IrStmt> into) => this.Ordered([.. PlaceOperands(assignment.Target), assignment.Value], () => {
    this.AssignmentInOrder(assignment, into);
    return 0;
  });

  private void AssignmentInOrder(KAssignment assignment, List<IrStmt> into) {
    var op = assignment.Operator == "=" ? null : assignment.Operator[..^1];
    if (op is not null && (this.CollectionAdd(assignment, into) || this.OperatorAssign(assignment, op, into)))
      return;

    if (op is null && this.FactoryPropertyStore(assignment, into))
      return;

    switch (assignment.Target) {
      case KName name: {
        var (type, store) = this.Place(name);
        IrExpr value;
        if (op is null && this.Branching(assignment.Value) && this.Scope.Find(name.Name) is { } variable) {
          this.Assigned(assignment.Value, variable.Local, into);
          return;
        }

        value = op is null
          ? this.Coerce(this.Expression(assignment.Value, type), type, assignment.Value)
          : this.Compound(op, this.Expression(name, null), assignment.Value, type, assignment);
        this.Flush(into);
        into.Add(store(value));
        return;
      }
      case KIndex index: {
        var array = this.Expression(index.Receiver, null);
        if (this.OperatorStore(index, array, op, assignment, into))
          return;

        if (index.Rest.Count > 0)
          throw Refuse(KotlinFrontend.Memory, index, $"{index.Rest.Count + 1} indices of {this.An(array)}, which takes one");

        if (array.Type.IsCollection) {
          this.CollectionStore(assignment, index, array, op, into);
          return;
        }

        if (array.Type.IsString)
          throw Refuse(KotlinFrontend.Memory, index, "a string cannot be changed: Kotlin's String has no set operator");

        if (!array.Type.IsArray)
          throw Refuse(KotlinFrontend.Memory, index, $"the indexed assignment of {this.An(array)}");

        var element = array.Type.Element!;
        var position = this.Coerce(this.Expression(index.Index, IrType.I32), IrType.I32, index.Index);
        IrExpr value;
        if (op is null) {
          value = this.Coerce(this.Expression(assignment.Value, element), element, assignment.Value);
        } else {
          // The array and the index are evaluated once, before the value, as Kotlin's get and set see them.
          array = this.Once(array, "array");
          position = this.Once(position, "index");
          value = this.Compound(op, new IrArrayLoad(array, position), assignment.Value, element, assignment);
        }

        this.Flush(into);
        into.Add(new IrStore(array, position, value));
        return;
      }
      case KMember member when this.MemberPlace(member, once: op is not null) is var (type, store, load): {
        var value = op is null
          ? this.Coerce(this.Expression(assignment.Value, type), type, assignment.Value)
          : this.Compound(op, load(), assignment.Value, type, assignment);
        this.Flush(into);
        into.Add(store(value));
        return;
      }
      default:
        throw Refuse(KotlinFrontend.Control, assignment, "the assignment to anything but a variable, a property or an array element is outside the imported subset");
    }
  }

  /// <summary>The variable or property a name assigns: its type and the statement that stores a value.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store) Place(KName name) {
    if (this.Scope.Find(name.Name) is { } variable) {
      if (!variable.Mutable)
        throw Refuse(KotlinFrontend.Function, name, $"'{name.Name}' is a val and cannot be reassigned");

      return (variable.Local.Type, value => new IrAssign(variable.Local, value));
    }

    // A property of a receiver of any type comes before those of the class around and the file (#3145).
    if (this.PropertyOfReceiver(name, name.Name) is { } through)
      return this.MemberPlace(through, once: false) is var (type, store, _)
        ? (type, store)
        : throw Refuse(KotlinFrontend.Function, name, $"the assignment to '{name.Name}' of the receiver of the lambda is outside the imported subset");

    if (this.ReceiverHas(name) is not null)
      throw Refuse(KotlinFrontend.Function, name, $"the assignment to '{name.Name}' of the receiver of an extension is outside the imported subset");

    if (this.PropertyPlace(name) is { } place)
      return place;

    throw Refuse(KotlinFrontend.Function, name, $"the variable '{name.Name}' is not declared");
  }

  /// <summary><c>x op= value</c>: <c>x = x op value</c>, whose type must be the variable's - Kotlin has no narrowing compound assignment.</summary>
  private IrExpr Compound(string op, IrExpr current, KExpression value, IrType type, KNode at) {
    // The value read before a jump of the operand's is the one Kotlin combines, whatever runs up to there (#3567).
    if (this.JumpsOut(value))
      current = new IrLocalRef(this.Frozen(current, "current"));

    var combined = (current.Type.IsObject ? this.OperatorBinary(current, op, value, at) : null) ?? this.Operator(current, op, this.Expression(value, type), at);
    if (combined.Type != type)
      throw Refuse(KotlinFrontend.Scalar, at, $"'{op}=' gives {this.An(combined)}, which the {this.Spelled(type)} it assigns cannot hold without a conversion");

    return combined;
  }

  #endregion

}
