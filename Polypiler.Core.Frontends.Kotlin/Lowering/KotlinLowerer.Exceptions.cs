using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Exceptions

  /// <summary>
  /// The exception classes of Kotlin and <c>java.lang</c> a catch clause may name, each with the classes
  /// of the IR's library it selects and those it leaves alone (<c>docs/reference/exceptions.md</c>,
  /// "Kotlin"). A class selects an exception of the IR whose class derives from one of the first and from
  /// none of the second: an <c>IllegalArgumentException</c> is also a <c>NumberFormatException</c>, which
  /// the IR's <c>FormatException</c> is, but not an argument out of range, which an index of the IR's
  /// collections throws and Kotlin reports as an <c>IndexOutOfBoundsException</c>. A class that shares its
  /// IR class with another - <c>ArrayIndexOutOfBoundsException</c>, <c>StringIndexOutOfBoundsException</c>,
  /// <c>ConcurrentModificationException</c> - has no row: its catch would catch the other's exceptions
  /// (<c>docs/architecture/KOTLIN-FRONTEND.md</c>, "Exceptions as .NET types", #2600).
  /// An array created with a negative size traps as the IR's overflow, which the frontend raises for
  /// nothing else, Kotlin's integers wrapping: <c>NegativeArraySizeException</c> selects the
  /// <c>OverflowException</c>, and <c>ArithmeticException</c>, which the JVM's class is no subclass of,
  /// leaves it alone (#2722).
  /// </summary>
  private static readonly Dictionary<string, (IrClassType[] Selects, IrClassType[] Except)> _catchable = new(StringComparer.Ordinal) {
    ["Throwable"] = ([IrExceptionClass.Exception], []),
    ["Exception"] = ([IrExceptionClass.Exception], []),
    ["RuntimeException"] = ([IrExceptionClass.Exception], [IrExceptionClass.IoError]),
    ["ArithmeticException"] = ([IrExceptionClass.ArithmeticException], [IrExceptionClass.OverflowException]),
    ["NegativeArraySizeException"] = ([IrExceptionClass.OverflowException], []),
    ["IllegalArgumentException"] = ([IrExceptionClass.ArgumentException, IrExceptionClass.FormatException], [IrExceptionClass.ArgumentOutOfRangeException]),
    ["NumberFormatException"] = ([IrExceptionClass.FormatException], []),
    ["IllegalStateException"] = ([IrExceptionClass.InvalidOperationException], []),
    ["UnsupportedOperationException"] = ([IrExceptionClass.NotSupportedException], []),
    ["IndexOutOfBoundsException"] = ([IrExceptionClass.IndexOutOfRangeException, IrExceptionClass.ArgumentOutOfRangeException], []),
    ["NullPointerException"] = ([IrExceptionClass.NullReferenceException], []),
    ["ClassCastException"] = ([IrExceptionClass.InvalidCastException], []),
    ["NoSuchElementException"] = ([IrExceptionClass.KeyNotFoundException], []),
    ["IOException"] = ([IrExceptionClass.IoError], []),
    ["FileNotFoundException"] = ([IrExceptionClass.IoError], [])
  };

  /// <summary>
  /// The kinds of <c>IoError</c> a catch clause selects, for a class of <c>java.io</c> that is one kind of
  /// failure (#2720): <c>FileNotFoundException</c>, which <c>FileInputStream</c> and <c>FileOutputStream</c>
  /// throw for a missing file, a directory and a file without the permission.
  /// </summary>
  private static readonly Dictionary<string, IrIoErrorKind[]> _ioKinds = new(StringComparer.Ordinal) {
    ["FileNotFoundException"] = [IrIoErrorKind.NotFound, IrIoErrorKind.IsADirectory, IrIoErrorKind.PermissionDenied]
  };

  /// <summary>
  /// The classes of the IR's library, each after every class that derives from it: the order in which
  /// the catch clauses of an <see cref="IrTry"/> tell them apart.
  /// </summary>
  private static readonly IrClassType[] _exceptionOrder = [.. IrExceptionClass.All.OrderByDescending(type => type.Lineage.Count())];

  /// <summary>The exception classes of the module and of the IR's library, each after every class that derives from it (#2699).</summary>
  private IEnumerable<IrClassType> ExceptionOrder()
    => this._types.OfType<IrClassType>().Where(type => !type.IsLibrary && IrExceptionClass.IsException(type)).Concat(_exceptionOrder).OrderByDescending(type => type.Lineage.Count());

  /// <summary>
  /// <c>try</c> as a statement, or as a value where <paramref name="branch"/> assigns the last expression
  /// of a block: the body, the catch clauses that tell the classes of the IR apart as Kotlin's do, and the
  /// finally block.
  /// </summary>
  private IrTry Try(KTry attempt, Action<KBlock, List<IrStmt>> branch) {
    var body = new List<IrStmt>();
    this.Scoped(() => {
      branch(attempt.Body, body);
      return 0;
    });

    var clauses = attempt.Catches.Select(this.Selection).ToList();
    var kinds = attempt.Catches.Select(clause => this.TypeNamed(clause.Type.Name) is null ? _ioKinds.GetValueOrDefault(ExceptionName(clause.Type.Name)) : null).ToList();
    var catches = new List<IrCatch>();
    IrCatch Handler(IrClassType type, KCatch clause, IrIoErrorKind[]? only) => this.Scoped(() => {
      // A clause runCatching stands for names no exception.
      // The variable has the class the clause names, as Kotlin types it, where the class caught is
      // another the clause selects: a cast to a class of the module derived from it is then one of
      // related classes (#2699).
      var declared = this.CaughtType(clause);
      var named = clause.Name.Length > 0 && declared != type;
      var local = this.NewLocal(clause.Name.Length > 0 && !named ? clause.Name : "caught", IrType.Object(type));
      var statements = new List<IrStmt>();
      if (named) {
        var variable = this.NewLocal(clause.Name, IrType.Object(declared));
        statements.Add(new IrDeclare(variable, new IrLocalRef(local)));
        this.Scope.Add(clause.Name, new Variable(variable, false));
      } else if (clause.Name.Length > 0) {
        this.Scope.Add(clause.Name, new Variable(local, false));
      }

      branch(clause.Body, statements);
      return new IrCatch(type, local, only is null ? null : KindFilter(local, only), new IrBlock(statements));
    });

    foreach (var type in this.ExceptionOrder()) {
      var handler = clauses.FindIndex(selects => selects(type));
      if (handler >= 0 && kinds.Any(only => only is not null) && type.DerivesFrom(IrExceptionClass.IoError)) {
        // A clause of some kinds of IoError (#2720) and those after it that select the class, in order,
        // up to the first that takes every kind.
        for (var index = handler; index < clauses.Count; ++index) {
          if (!clauses[index](type))
            continue;

          var only = kinds[index];
          catches.Add(Handler(type, attempt.Catches[index], only));
          if (only is null)
            break;
        }

        continue;
      }

      var inherited = type.Base is { } parent ? clauses.FindIndex(selects => selects(parent)) : -1;
      if (handler == inherited)
        continue;

      if (handler < 0) {
        // A class no clause selects whose base one does: past the base's clause, as Kotlin does.
        catches.Add(new IrCatch(type, null, null, new IrBlock([new IrRethrow()])));
        continue;
      }

      catches.Add(Handler(type, attempt.Catches[handler], null));
    }

    IrBlock? @finally = null;
    if (attempt.Finally is { } last) {
      if (Leaves(last, 0) is { } jump)
        throw Refuse(KotlinFrontend.Control, jump, "a jump out of a finally block, which replaces the result or the exception, is outside the imported subset");

      @finally = this.Body(last);
    }

    return new IrTry(new IrBlock(body), catches, @finally);
  }

  /// <summary>
  /// The class of the variable of a catch clause: a class of the module the clause names, the one class
  /// of the IR's library a class of Kotlin selects, or the IR's <c>Exception</c> for one that selects
  /// several (#2699).
  /// </summary>
  private IrClassType CaughtType(KCatch clause)
    => this.TypeNamed(clause.Type.Name)?.Type is { } own ? own
      : this.SelectedErrors(ExceptionName(clause.Type.Name)) is { } errors ? errors is [var error] ? error : IrExceptionClass.Exception
      : _catchable[ExceptionName(clause.Type.Name)].Selects is [var only] ? only : IrExceptionClass.Exception;

  /// <summary>Whether the kind of a caught <c>IoError</c> is one of some kinds.</summary>
  private static IrExpr KindFilter(IrLocal caught, IrIoErrorKind[] kinds)
    => kinds.Select(kind => (IrExpr)new IrBinary(IrBinaryOp.Equal, new IrFieldLoad(new IrLocalRef(caught), IrExceptionClass.Kind), new IrConst(IrType.I32, (int)kind)))
      .Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

  /// <summary>Which classes of the IR's library a catch clause selects.</summary>
  private Func<IrClassType, bool> Selection(KCatch clause) {
    var type = clause.Type;
    if (type.Nullable || type.Arguments.Count > 0 || type.IsFunction)
      throw Refuse(KotlinFrontend.Type, type, $"a catch of {type.Name}, which is no exception class");

    // An exception class of the module selects itself and the classes that derive from it (#2699).
    if (this.TypeNamed(type.Name) is { } container)
      return container.Type is { } own && IrExceptionClass.IsException(own)
        ? candidate => candidate.DerivesFrom(own)
        : throw Refuse(KotlinFrontend.Type, type, $"a catch of the class {type.Name} of the module, which is no exception class");

    if (this.SelectedErrors(ExceptionName(type.Name)) is { } errors)
      return candidate => errors.Any(candidate.DerivesFrom);

    if (!_catchable.TryGetValue(ExceptionName(type.Name), out var selection))
      throw Refuse(KotlinFrontend.Type, type, $"a catch of {type.Name}, an exception class the imported subset does not have");

    // The errors of an initializer are no Exception, only a Throwable (#3968).
    var errorsToo = ExceptionName(type.Name) == "Throwable";
    return candidate => selection.Selects.Any(candidate.DerivesFrom) && !selection.Except.Any(candidate.DerivesFrom) && (errorsToo || !this.IsInitializerError(candidate));
  }

  /// <summary>The first jump that leaves a block - a return, or a break or continue of a loop outside it - or <see langword="null"/>.</summary>
  private static KNode? Leaves(KNode node, int loops) => node switch {
    KReturn { Label: null } result => result,
    KBreak { Label: not null } or KContinue { Label: not null } => node,
    KBreak or KContinue when loops == 0 => node,
    KLocalFunction => null,
    KWhile or KDoWhile or KFor => KotlinAstWalker.Children(node).Select(child => Leaves(child, loops + 1)).FirstOrDefault(found => found is not null),
    _ => KotlinAstWalker.Children(node).Select(child => Leaves(child, loops)).FirstOrDefault(found => found is not null)
  };

  /// <summary>A <c>try</c> that stands inside an expression: a lambda of no parameters, called where it stands, whose body returns the value.</summary>
  private IrExpr TryValue(KTry attempt, IrType? expected) {
    var type = expected ?? this.BranchType(attempt)
      ?? throw Refuse(KotlinFrontend.Control, attempt, "a try whose every branch throws has no value");
    var lambda = new KLambda([], [new KExpressionStatement(attempt) { At = attempt.At }]) { At = attempt.At };
    var function = this.LambdaValue(lambda, IrType.Function(new IrFunctionType([], type)));
    return new IrInvoke(type, function, []);
  }

  /// <summary>
  /// <c>runCatching { … }</c> as the <c>try</c> it stands for, which catches every exception: followed by
  /// <c>getOrNull()</c>, <c>getOrDefault(value)</c> of a value without an effect (<see cref="Effectless"/>), <c>getOrElse { … }</c>,
  /// <c>isSuccess</c> or <c>isFailure</c>; <see langword="null"/> for any other expression.
  /// </summary>
  private KTry? Caught(KExpression expression) {
    switch (expression) {
      case KCall { Callee: KMember { Receiver: KCall { Callee: KName { Name: "runCatching" }, Arguments: [], Trailing: { Parameters: [] } } run, Name: var name, Safe: false } } call:
        switch (name, call.Arguments, call.Trailing) {
          case ("getOrNull", [], null):
            return Everything(run, "", OneExpression(new KNull { At = call.At }), call);
          case ("getOrDefault", [var fallback], null) when this.Effectless(fallback):
            return Everything(run, "", OneExpression(fallback), call);
          case ("getOrElse", [], { Parameters.Count: <= 1 } handler):
            return Everything(run, handler.Parameters is [var parameter] ? parameter.Name : "it", new KBlock(handler.Body) { At = handler.At }, call);
          default:
            return null;
        }
      case KMember { Receiver: KCall { Callee: KName { Name: "runCatching" }, Arguments: [], Trailing: { Parameters: [] } } run, Name: "isSuccess" or "isFailure", Safe: false } member: {
        var success = member.Name == "isSuccess";
        var body = new KBlock([.. run.Trailing!.Body, new KExpressionStatement(new KBoolean(success) { At = member.At }) { At = member.At }]) { At = run.Trailing.At };
        return Everything(run with { Trailing = run.Trailing with { Body = body.Statements } }, "", OneExpression(new KBoolean(!success) { At = member.At }), member);
      }
      default:
        return null;
    }
  }

  /// <summary>
  /// Whether evaluating a value has no effect and cannot throw - a literal, an empty collection of the library, a name or
  /// a member that is read where it is stored: then evaluating it only where the block fails, as the <c>catch</c> of
  /// <see cref="Caught"/> does, is the same as Kotlin's evaluating the argument of <c>getOrDefault</c> always.
  /// </summary>
  private bool Effectless(KExpression value) => value switch {
    KInteger or KFloat or KBoolean or KString or KNull or KChar or KPrefix { Operator: "-", Operand: KInteger or KFloat } => true,
    KCall { Callee: KName { Name: "emptyList" or "emptySet" or "emptyMap" }, Arguments: [], Trailing: null } => true,
    KName or KMember => this.ReadsOnly(value),
    _ => false
  };

  /// <summary>Whether a name or a member is a stored value: a getter, a lazy or a delegated property is lowered to a call or to statements.</summary>
  private bool ReadsOnly(KExpression value) {
    static bool Stored(IrExpr read) => read switch {
      IrConst or IrStrConst or IrConstRef or IrLocalRef or IrGlobalRef => true,
      IrFieldLoad field => Stored(field.Target),
      _ => false
    };
    try {
      return this.Probe(() => {
        var pending = this._pending.Count;
        return Stored(this.Expression(value, null)) && this._pending.Count == pending;
      });
    } catch (KotlinRefusal) {
      // A value the subset refuses is refused where it is lowered.
      return true;
    }
  }

  /// <summary>
  /// <c>runCatching { … }.getOrDefault(value)</c> of a value that may have an effect (#3393): the block and the value
  /// it falls back to; <see langword="null"/> for any other expression. Kotlin evaluates the value as the argument it
  /// is, after the block and also where the block succeeds, so <see cref="EagerDefault"/> lowers it on both ways out.
  /// </summary>
  private (KCall Run, KExpression Fallback)? Defaulted(KExpression expression)
    => expression is KCall { Callee: KMember { Receiver: KCall { Callee: KName { Name: "runCatching" }, Arguments: [], Trailing: { Parameters: [] } } run, Name: "getOrDefault", Safe: false }, Arguments: [var fallback and not KNamedArgument], Trailing: null }
      && !this.Effectless(fallback)
      ? (run, fallback)
      : null;

  /// <summary>The number of the <c>getOrDefault</c> lowered by <see cref="EagerDefault"/>, which names its locals apart.</summary>
  private int _eagerDefaults;

  /// <summary>
  /// <c>runCatching { body }.getOrDefault(value)</c> where the value may have an effect, as the lambda called where it
  /// stands of <c>var failed = false; val result: T = try { body } catch (_: Throwable) { failed = true; value };
  /// if (!failed) { val unused: T = value }; result</c>: the value once on either way out, after the block, and an
  /// exception it throws leaves the expression, as Kotlin's argument does.
  /// </summary>
  private IrExpr EagerDefault(KCall run, KExpression fallback, KCall call, IrType? expected) {
    var at = call.At;
    var number = ++this._eagerDefaults;
    var (failed, result, unused) = ($"runCatching_failed{number}", $"runCatching_result{number}", $"runCatching_unused{number}");
    KName Name(string name) => new(name) { At = at };
    var handler = new KBlock([new KAssignment(Name(failed), "=", new KBoolean(true) { At = at }) { At = at }, new KExpressionStatement(fallback) { At = fallback.At }]) { At = at };
    var attempt = Everything(run, "", handler, call);
    var type = expected ?? this.BranchType(attempt)
      ?? throw Refuse(KotlinFrontend.Control, call, "a runCatching whose block always throws has no type for getOrDefault: declare the type of the value");
    KTypeRef Typed() {
      var reference = new KTypeRef("defaulted", [], false) { At = at };
      this._preset[reference] = type;
      return reference;
    }

    var check = new KIf(new KPrefix("!", Name(failed)) { At = at }, new KBlock([new KVariable(false, unused, Typed(), fallback) { At = fallback.At }]) { At = at }, null) { At = at };
    KStatement[] body = [
      new KVariable(true, failed, new KTypeRef("Boolean", [], false) { At = at }, new KBoolean(false) { At = at }) { At = at },
      new KVariable(false, result, Typed(), attempt) { At = at },
      new KExpressionStatement(check) { At = at },
      new KExpressionStatement(Name(result)) { At = at }
    ];
    var function = this.LambdaValue(new KLambda([], body) { At = at }, IrType.Function(new IrFunctionType([], type)));
    return new IrInvoke(type, function, []);
  }

  /// <summary>
  /// <c>runCatching { … }</c> as a statement, whose result nobody reads: a <c>try</c> that catches every
  /// exception and does nothing with it; <see langword="null"/> for any other expression.
  /// </summary>
  private static KTry? Ignored(KExpression expression)
    => expression is KCall { Callee: KName { Name: "runCatching" }, Arguments: [], Trailing: { Parameters: [] } } run
      ? Everything(run, "", new KBlock([]) { At = run.At }, run)
      : null;

  /// <summary>The <c>try</c> of the lambda of <c>runCatching</c> whose one clause catches every exception, under a name or none, and runs a block.</summary>
  private static KTry Everything(KCall run, string name, KBlock handler, KExpression at) {
    var body = new KBlock(run.Trailing!.Body) { At = run.Trailing.At };
    var everything = new KTypeRef("Throwable", [], false) { At = at.At };
    return new KTry(body, [new KCatch(name, everything, handler) { At = at.At }], null) { At = at.At };
  }

  /// <summary>A block of one expression.</summary>
  private static KBlock OneExpression(KExpression value) => new([new KExpressionStatement(value) { At = value.At }]) { At = value.At };

  /// <summary>
  /// <c>e.message</c> of an exception: the message it was made with, or the library's text where it was made without one;
  /// an <c>ExceptionInInitializerError</c> has none (#3968). <c>e.cause</c>: the exception it was made with, or none.
  /// </summary>
  private IrExpr? ExceptionMember(IrExpr receiver, KMember member) {
    if (receiver.Type.ClassType is not { } type || !IrExceptionClass.IsException(type))
      return null;

    switch (member.Name) {
      case "message": {
        if (this._initializerErrors is not { } errors || !errors.Initializer.DerivesFrom(type))
          return new IrSome(new IrFieldLoad(receiver, IrExceptionClass.Message));

        var none = new IrNone(IrType.Optional(IrType.String));
        if (ReferenceEquals(type, errors.Initializer))
          return none;

        var value = this.Once(receiver, "exception");
        return new IrConditional(new IrTypeTest(value, IrType.Object(errors.Initializer)), none, new IrSome(new IrFieldLoad(value, IrExceptionClass.Message)));
      }
      case "cause": {
        var cause = this.Once(new IrFieldLoad(receiver, IrExceptionClass.InnerException), "cause");
        return new IrConditional(new IrIsNull(cause), new IrNone(IrType.Optional(cause.Type)), new IrSome(cause));
      }
      default:
        return null;
    }
  }

  #endregion

}
