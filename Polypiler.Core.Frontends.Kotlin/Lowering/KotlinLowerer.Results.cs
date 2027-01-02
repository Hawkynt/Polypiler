using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>kotlin.Result&lt;T&gt;</c> as a value (#3513): a class of the module for each type of value, which holds
/// the value or the exception, made by <c>Result.success</c> and <c>Result.failure</c> and read by the members
/// the subset has.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Results

  /// <summary>The classes of the results, by the type of their value.</summary>
  private readonly Dictionary<IrType, Container> _results = [];

  /// <summary>The type of an exception a failure holds.</summary>
  private static IrType Failure => IrType.Optional(IrExceptionClass.Reference);

  /// <summary>
  /// The class of the results of a type of value: the value, nullable where the type is not, so a failure
  /// holds none, and the exception, none for a success. Made once for the type.
  /// </summary>
  private Container ResultClass(IrType value, KNode at) {
    if (this._results.TryGetValue(value, out var made))
      return made;

    if (value == IrType.Void || !value.IsOptional && !value.IsOptionalUnderlying)
      throw Refuse(KotlinFrontend.Type, at, $"a Result of {this.Spelled(value)} is outside the imported subset");

    var unknown = new KTypeRef("?", [], false) { At = at.At };
    var container = this.LibraryClass("Result_" + TypeKey(value), [("value", unknown, value.IsOptional ? value : IrType.Optional(value)), ("failure", unknown, Failure)], at);
    this._results[value] = container;
    return container;
  }

  /// <summary>The type of the value of a type of results, or <see langword="null"/> for any other type.</summary>
  private IrType? ResultValue(IrType type)
    => this._results.FirstOrDefault(pair => type == IrType.Object(pair.Value.Type!)) is { Value: not null } found ? found.Key : null;

  /// <summary>The type <c>Result&lt;T&gt;</c> names.</summary>
  private IrType ResultTypeOf(KTypeRef type) {
    var argument = type.Arguments[0];
    if (Unqualified(argument.Name) == "Char" && !argument.Nullable)
      throw Refuse(KotlinFrontend.Type, argument, "a Result of Char is outside the imported subset: its value would be a number");

    return IrType.Object(this.ResultClass(this.TypeOf(argument), type).Type!);
  }

  /// <summary>Whether a name stands for <c>kotlin.Result</c>: no local, no class of the program of the name.</summary>
  private bool IsResultName(string name) => name is "Result" && this.Scope.Find(name) is null && this.TypeNamed(name) is null;

  /// <summary><c>Result.success(v)</c> and <c>Result.failure(e)</c>; <see langword="null"/> for any other call.</summary>
  private IrExpr? ResultStatic(KMember member, KCall call, IrType? expected) {
    if (member.Receiver is not KName { Name: var owner } || !this.IsResultName(owner))
      return null;

    if (member.Name is not ("success" or "failure"))
      throw Refuse(KotlinFrontend.Function, call, $"Result.{member.Name} is outside the imported subset");

    if (call.Arguments is not [var argument] || argument is KNamedArgument or KSpread || call.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, call, $"Result.{member.Name} of other than one argument is outside the imported subset");

    if (call.TypeArguments.Count > 1)
      throw Refuse(KotlinFrontend.Function, call, $"Result.{member.Name} takes one type argument");

    var wanted = (expected?.IsOptional == true ? expected.Underlying! : expected) is { } type ? this.ResultValue(type) : null;
    var value = call.TypeArguments is [var written] ? this.ResultTypeOf(new KTypeRef("Result", [written], false) { At = written.At }) is var made ? this.ResultValue(made) : null : wanted;
    if (member.Name == "success") {
      var held = this.Expression(argument, value);
      if (value is null && this.IsChar(held))
        throw Refuse(KotlinFrontend.Type, argument, "a Result of Char is outside the imported subset: its value would be a number");

      value ??= held.Type;
      var container = this.ResultClass(value, call);
      var stored = this.Coerce(held, container.Fields[0].Type, argument);
      return new IrNew(IrType.Object(container.Type!), container.Type!.Constructors[0], [stored, new IrNone(Failure)]);
    }

    if (value is null)
      throw Refuse(KotlinFrontend.Type, call, "Result.failure where the type of its value is not known: write Result.failure<T>(e)");

    var exception = this.Value(this.Expression(argument, IrExceptionClass.Reference));
    if (exception.Type.ClassType is not { } thrown || !IrExceptionClass.IsException(thrown))
      throw Refuse(KotlinFrontend.Type, argument, $"Result.failure of {this.An(exception)}, which is no exception");

    var failed = this.ResultClass(value, call);
    return new IrNew(IrType.Object(failed.Type!), failed.Type!.Constructors[0], [new IrNone(failed.Fields[0].Type), this.Coerce(exception, Failure, argument)]);
  }

  /// <summary>The exception a result holds, none for a success.</summary>
  private IrExpr ResultFailure(IrExpr result) => new IrFieldLoad(result, this.ContainerOf(result.Type)!.Fields[1]);

  /// <summary>Whether a result is a success.</summary>
  private IrExpr ResultSucceeded(IrExpr result) => new IrIsNone(this.ResultFailure(result));

  /// <summary>The value of a result a test proved a success, of the type of its value.</summary>
  private IrExpr ResultHeld(IrExpr result, IrType value) {
    var held = new IrFieldLoad(result, this.ContainerOf(result.Type)!.Fields[0]);
    return value.IsOptional ? held : new IrUnwrap(held) { IsTested = true };
  }

  /// <summary>The exception of a result a test proved a failure.</summary>
  private IrExpr ResultThrown(IrExpr result) => new IrUnwrap(this.ResultFailure(result)) { IsTested = true };

  /// <summary><c>isSuccess</c> and <c>isFailure</c> of a result.</summary>
  private IrExpr ResultProperty(IrExpr receiver, KMember member) => member.Name switch {
    "isSuccess" => this.ResultSucceeded(receiver),
    "isFailure" => new IrUnary(IrUnaryOp.LogicalNot, this.ResultSucceeded(receiver)),
    _ => throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of a Result is outside the imported subset")
  };

  /// <summary>The members of a result that take a lambda, which <see cref="ResultLambdaCall"/> takes before the library's functions of a lambda do.</summary>
  private static readonly HashSet<string> _resultLambdas = new(System.StringComparer.Ordinal) {
    "fold", "map", "mapCatching", "onSuccess", "onFailure", "recover", "recoverCatching"
  };

  /// <summary>
  /// A call of a member of a result whose name a function of the library with a lambda has too, <c>fold</c>
  /// and <c>map</c>: <see langword="null"/> where the program has no results or the receiver is none.
  /// </summary>
  private IrExpr? ResultLambdaCall(KMember member, KCall call, IrType? expected) {
    if (this._results.Count == 0 || !_resultLambdas.Contains(member.Name) || this.ProbedType(member.Receiver) is not { } probed
      || this.ResultValue(probed.IsOptional ? probed.Underlying! : probed) is null)
      return null;

    if (member.Safe || probed.IsOptional)
      throw Refuse(KotlinFrontend.Function, member, $"?.{member.Name} of a nullable Result is outside the imported subset");

    return this.ResultCall(this.Expression(member.Receiver, null), member, call, expected);
  }

  /// <summary>
  /// A call of a member of a result: <c>getOrNull</c>, <c>exceptionOrNull</c>, <c>getOrThrow</c>,
  /// <c>getOrDefault</c>, <c>getOrElse { }</c> and <c>fold(onSuccess, onFailure)</c>. Every other member is
  /// refused by its name.
  /// </summary>
  private IrExpr ResultCall(IrExpr receiver, KMember member, KCall call, IrType? expected) {
    if (call.Arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"a named or spread argument of {member.Name} of a Result is outside the imported subset");

    var arguments = call.Trailing is null ? call.Arguments : [.. call.Arguments, call.Trailing];
    var result = this.Once(receiver, "result");
    var value = this.ResultValue(result.Type)!;
    switch (member.Name, arguments.Count) {
      case ("getOrNull", 0):
        return new IrFieldLoad(result, this.ContainerOf(result.Type)!.Fields[0]);
      case ("exceptionOrNull", 0):
        return this.ResultFailure(result);
      case ("getOrThrow", 0):
        return new IrConditional(this.ResultSucceeded(result), this.ResultHeld(result, value), new IrThrowExpression(value, this.ResultThrown(result)));
      case ("getOrDefault", 1) when call.Trailing is null: {
        var fallback = this.Once(this.Coerce(this.Expression(call.Arguments[0], value), value, call.Arguments[0]), "fallback");
        return new IrConditional(this.ResultSucceeded(result), this.ResultHeld(result, value), fallback);
      }
      case ("getOrElse", 1) when arguments[0] is KLambda handler:
        return this.ResultBranches(result, value, member, null, handler, expected);
      case ("fold", 2) when arguments[0] is KLambda success && arguments[1] is KLambda failure:
        return this.ResultBranches(result, value, member, success, failure, expected);
      default:
        throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of a Result is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>getOrElse { e -> … }</c>, the value or the lambda of the exception, and <c>fold(onSuccess, onFailure)</c>,
  /// one lambda of the two: an <c>if</c> before the statement, each lambda inlined in its branch.
  /// </summary>
  private IrExpr ResultBranches(IrExpr result, IrType value, KMember member, KLambda? success, KLambda failure, IrType? expected) {
    IrType type;
    if (success is null) {
      type = value;
    } else if (expected is not null && expected != IrType.Void) {
      type = expected;
    } else {
      var (left, right) = (this.InferResult(success, [value], "fold"), this.InferResult(failure, [IrExceptionClass.Reference], "fold"));
      type = left == right ? left : expected ?? throw Refuse(KotlinFrontend.Type, member, $"fold whose lambdas give {this.An(left)} and {this.An(right)} is outside the imported subset");
    }

    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var target = type == IrType.Void ? null : this.NewLocal("folded", type);
    if (target is not null)
      statements.Add(new IrDeclare(target, null));

    List<IrStmt> Branch(KLambda? lambda, IrExpr argument) {
      var into = new List<IrStmt>();
      if (lambda is null) {
        into.Add(new IrAssign(target!, argument));
        return into;
      }

      var produced = this.Inline(lambda, success is null ? "getOrElse" : "fold", [argument], type, into);
      if (target is not null)
        into.Add(new IrAssign(target, new IrLocalRef(produced!)));

      return into;
    }

    var then = Branch(success, this.ResultHeld(result, value));
    var otherwise = Branch(failure, this.ResultThrown(result));
    statements.Add(new IrIf(this.ResultSucceeded(result), new IrBlock(then), new IrBlock(otherwise)));
    this.Restore(saved, statements);
    return target is null ? Unit : new IrLocalRef(target);
  }

  #endregion

}
