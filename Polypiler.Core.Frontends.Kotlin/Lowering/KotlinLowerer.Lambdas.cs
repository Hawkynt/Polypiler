using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Function types and lambdas. A lambda that is a value - stored, passed to a function of the module,
/// returned - is an <see cref="IrLambda"/> that captures the variables it uses, as Kotlin captures
/// them: by reference, so that a <c>var</c> it changes is changed for the function too. A lambda that
/// is the argument of one of the standard library's inline functions - <c>forEach</c>, <c>map</c>,
/// <c>let</c> and the others - is lowered where it stands, inside the loop of the function, as kotlinc
/// inlines it: a <c>return</c> in it returns from the enclosing function, <c>return@label</c> ends
/// the pass of the lambda, and a <c>break</c> or <c>continue</c> leaves the loop the lambda stands in.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>
  /// A lambda the statements are inside of: the label <c>return@label</c> names it by, the type of its
  /// result, and how a return from it is lowered. An inline lambda assigns its result to
  /// <see cref="Target"/> and leaves <see cref="Exit"/>, the one-pass loop around its body; a lambda
  /// that is a value returns from its <see cref="IrLambda"/>.
  /// </summary>
  private sealed class LambdaFrame(string? label, IrType result, bool inline) {

    public string? Label { get; } = label;

    /// <summary>Whether it is the body of a local function of a member, whose plain <c>return</c> returns from it (#2709).</summary>
    public bool LocalFunction { get; init; }

    public IrType Result { get; } = result;

    public bool Inline { get; } = inline;

    public IrLocal? Target { get; set; }

    public Loop? Exit { get; set; }

    /// <summary>The values of the labelled returns to the lambda while <see cref="InferResult"/> probes its type (#3419), which their type waits for.</summary>
    public List<KExpression?>? Probed { get; init; }

  }

  /// <summary>A statement the lowering puts into a loop it builds through <see cref="For"/>: the body of an inlined lambda.</summary>
  private sealed record Spliced(Action<List<IrStmt>> Emit) : KStatement;

  private readonly List<LambdaFrame> _lambdas = [];

  /// <summary>The value of a call whose result is <c>Unit</c>: a constant, which a statement drops.</summary>
  private static readonly IrExpr Unit = new IrConst(IrType.I32, 0);

  /// <summary>The name of the variable of a loop of the library, one Kotlin cannot spell, so that the lambda inside sees the names of its own scope.</summary>
  private const string EachName = "each_";

  /// <summary>The type of the result a <c>return</c> returns: that of the innermost lambda that is a value, else that of the function.</summary>
  private IrType ResultType => this._lambdas.LastOrDefault(frame => !frame.Inline)?.Result ?? this._function?.Result ?? IrType.Void;

  /// <summary><c>(A, B) -&gt; R</c>: the IR's function type; <c>Unit</c> is a result of nothing.</summary>
  private IrType FunctionType(KTypeRef type) {
    // A receiver is the first parameter, R.(A) -> T the function (R, A) -> T, as Kotlin lets either be the other.
    var parameters = (type.Receiver is { } receiver ? type.Arguments.SkipLast(1).Prepend(receiver) : type.Arguments.SkipLast(1)).Select(parameter => {
      var lowered = this.TypeOf(parameter);
      return lowered == IrType.Void ? throw Refuse(KotlinFrontend.Type, parameter, "a parameter of the type Unit is outside the imported subset") : lowered;
    }).ToList();
    return IrType.Function(new IrFunctionType(parameters, this.TypeOf(type.Arguments[^1])));
  }

  /// <summary>The signature a value of a type is called with: that of a function type, of a nullable function type the one it holds.</summary>
  private static IrFunctionType? SignatureOf(IrType? type) => (type is { IsOptional: true } ? type.Underlying : type)?.Signature;

  #region Lambdas as values

  /// <summary>
  /// A lambda as a value: the parameters of the function type it is expected as - one unnamed one is
  /// <c>it</c> - or the types it declares, and the last expression of its body as the result.
  /// </summary>
  private IrExpr LambdaValue(KLambda lambda, IrType? expected, bool localFunction = false) {
    var full = SignatureOf(expected);
    // A lambda with a receiver takes it first, as this; its own parameters are the others.
    var receiver = lambda.WithReceiver && full is { Parameters: [var first, ..] } ? first : null;
    var signature = receiver is null ? full : new IrFunctionType([.. full!.Parameters.Skip(1)], full.Result);
    var types = this.ParameterTypes(lambda, signature);
    var result = signature?.Result ?? this.InferResult(lambda, types);
    var (locals, flags, loops, pending) = (this._locals.ToList(), this._flags.ToList(), this._loops.ToList(), this._pending.ToList());
    this._locals.Clear();
    this._flags.Clear();
    this._loops.Clear();
    this._pending.Clear();
    var frame = new LambdaFrame(lambda.Label, result, inline: false) { LocalFunction = localFunction };
    this._lambdas.Add(frame);
    try {
      return this.Scoped(() => {
        var self = receiver is null ? null : this.NewLocal("receiver", receiver, declare: false);
        // Among the receivers of run, apply, with or a builder around it, of an extension or another such lambda, the lambda's is the innermost (#3145, #4518).
        var nested = self is not null && (this._builders.Count > 0 || this._extending);
        using var seen = this.Receiving(nested ? null : self);
        if (nested)
          this.Nest(lambda, self!);

        using var nesting = new Nesting(this._builders, nested);
        var parameters = this.BindParameters(lambda, types, declare: false);
        if (self is not null)
          parameters.Insert(0, self);

        var body = new List<IrStmt>();
        this.LambdaBody(lambda, frame, body, value => {
          if (result == IrType.Void) {
            this.ExpressionStatement(value, body);
          } else {
            this.Return(value, body);
          }
        });
        body.InsertRange(0, this._flags.Select(flag => (IrStmt)new IrDeclare(flag, new IrConst(IrType.Bool, 0))));
        if (result != IrType.Void && !Terminates(body))
          throw Refuse(KotlinFrontend.Function, lambda, "a lambda with a result ends without one");

        return (IrExpr)IrLambda.Of(parameters, result, [.. this._locals], new IrBlock(body));
      });
    } finally {
      this._lambdas.RemoveAt(this._lambdas.Count - 1);
      this._locals.Clear();
      this._flags.Clear();
      this._loops.Clear();
      this._pending.Clear();
      this._locals.AddRange(locals);
      this._flags.AddRange(flags);
      this._loops.AddRange(loops);
      this._pending.AddRange(pending);
    }
  }

  /// <summary>
  /// The receiver of a lambda with one as the <c>this</c> of its body, until disposed: its members are
  /// seen without a receiver, as those of an extension's are, after the locals around the lambda,
  /// which win over them as kotlinc lets them; the members of the class around the lambda come after them.
  /// Nothing changes where there is no receiver.
  /// </summary>
  private Receiver Receiving(IrLocal? self) {
    var saved = new Receiver(this, this._this, this._extending, this._extended, this._dispatch);
    if (self is not null) {
      this._this = self;
      this._extending = true;
      this._extended = this.ContainerOf(self.Type);
      // In a member of a class its instance is the next implicit receiver, which the lambda captures (#4410). The receiver of an extension
      // or of a lambda around this one comes before it and is out of the lambda's reach, so the class's members, which come after it, are too.
      this._dispatch = saved.Extends || !this.KnowsMembers(self) ? null : saved.Self;
    }

    return saved;
  }

  /// <summary>The receiver of the body around a lambda with one, restored when it ends.</summary>
  private readonly struct Receiver(KotlinLowerer lowerer, IrLocal? self, bool extending, Container? extended, IrLocal? dispatch) : IDisposable {

    /// <summary>The <c>this</c> of the body around.</summary>
    public IrLocal? Self => self;

    /// <summary>Whether that is the receiver of an extension or of a lambda, not the instance of a class.</summary>
    public bool Extends => extending;

    public void Dispose() => (lowerer._this, lowerer._extending, lowerer._extended, lowerer._dispatch) = (self, extending, extended, dispatch);

  }

  /// <summary>The types of a lambda's parameters: those of the signature it is expected with, or those it declares.</summary>
  private IReadOnlyList<IrType> ParameterTypes(KLambda lambda, IrFunctionType? signature) {
    if (signature is null) {
      if (lambda.Parameters.Any(parameter => parameter.Type is null))
        throw Refuse(KotlinFrontend.Function, lambda, "the type of a lambda's parameter is not known: declare it, or the type the lambda is stored as");

      return [.. lambda.Parameters.Select(parameter => this.TypeOf(parameter.Type!))];
    }

    var count = lambda.Parameters.Count == 0 && signature.Parameters.Count == 1 ? 1 : lambda.Parameters.Count;
    if (count != signature.Parameters.Count)
      throw Refuse(KotlinFrontend.Function, lambda, $"a lambda of {lambda.Parameters.Count} parameters where one of {signature.Parameters.Count} is expected");

    foreach (var (parameter, type) in lambda.Parameters.Zip(signature.Parameters))
      if (parameter.Type is { } declared && this.TypeOf(declared) != type)
        throw Refuse(KotlinFrontend.Function, parameter, $"the parameter '{parameter.Name}' declared {this.Spelled(this.TypeOf(declared))} where the lambda takes {this.An(type)}");

    return signature.Parameters;
  }

  /// <summary>The locals of a lambda's parameters, in scope: one unnamed is <c>it</c>, and <c>_</c> names none.</summary>
  private List<IrLocal> BindParameters(KLambda lambda, IReadOnlyList<IrType> types, bool declare) {
    var names = lambda.Parameters.Count == 0 ? types.Select(_ => "it").ToList() : lambda.Parameters.Select(parameter => parameter.Name).ToList();
    var locals = new List<IrLocal>();
    foreach (var (name, type) in names.Zip(types)) {
      // The key of a function value's parameter, argument@1.0, is no name a target can spell.
      var local = this.NewLocal(name == "_" ? "unused" : name.Split('@')[0], type, declare);
      this.MarkChar(local, lambda.Parameters.ElementAtOrDefault(locals.Count)?.Type);
      if (name != "_")
        this.Scope.Add(name, new Variable(local, false));

      locals.Add(local);
    }

    return locals;
  }

  /// <summary>
  /// The type of the result of a lambda: that of the last expression of its body, lowered to find out;
  /// with <paramref name="charElement"/> its last parameter is a character, an element of a string; with
  /// <paramref name="nullable"/> a nullable value stays nullable, as a selector of <c>compareBy</c> takes it (#3191).
  /// </summary>
  private IrType InferResult(KLambda lambda, IReadOnlyList<IrType> types, string? name = null, bool charElement = false, bool nullable = false) => this.Probe(() => this.Scoped(() => {
    var parameters = this.BindParameters(lambda, types, declare: true);
    if (charElement && parameters.Count > 0)
      this._charLocals.Add(parameters[^1]);

    var (loops, flags) = (this._loops.Count, this._flags.Count);
    var frame = new LambdaFrame(lambda.Label ?? name, IrType.Void, inline: true) { Probed = [] };
    this._lambdas.Add(frame);
    try {
      var scratch = new List<IrStmt>();
      foreach (var statement in lambda.Body.Take(lambda.Body.Count - 1))
        this.Statement(statement, scratch);

      var type = lambda.Body.LastOrDefault() switch {
        KExpressionStatement { Expression: KIf { Else: not null } or KWhen or KTry } branching => this.BranchType(((KExpressionStatement)branching).Expression) ?? IrType.Void,
        KExpressionStatement { Expression: KThrowExpression or KJumpExpression or KIf { Else: null } or KCall { Callee: KName { Name: "println" or "print" } } } => IrType.Void,
        // A variable or a property is a value where the flow proves it, as kotlinc's smart casts do, and keeps its
        // null elsewhere (#4639); any other expression keeps its type, which no smart cast reaches: a safe call,
        // { x?.let(::C) } a C? (#2740), and a call or an index, { m.put(k, it) } the previous value or null (#4087).
        KExpressionStatement { Expression: KName or KMember { Safe: false } } read when !nullable => this.GivenType(((KExpressionStatement)read).Expression),
        KExpressionStatement { Expression: var last } => this.Expression(last, null) is var value && ReferenceEquals(value, Unit) ? IrType.Void : value.Type,
        _ => IrType.Void
      };
      // A return@label null makes the value nullable: if (x) return@let null; x * 2 is an Int?.
      return type != IrType.Void && !type.IsOptional && frame.Probed.Any(value => value is KNull) ? IrType.Optional(type) : type;
    } finally {
      this._lambdas.RemoveAt(this._lambdas.Count - 1);
      this._loops.RemoveRange(loops, this._loops.Count - loops);
      this._flags.RemoveRange(flags, this._flags.Count - flags);
    }
  }));

  /// <summary>The statements of a lambda's body, the last expression handed to <paramref name="last"/>.</summary>
  private void LambdaBody(KLambda lambda, LambdaFrame frame, List<IrStmt> into, Action<KExpression> last) {
    foreach (var statement in lambda.Body.Take(lambda.Body.Count - 1))
      this.Statement(statement, into);

    switch (lambda.Body.LastOrDefault()) {
      case KExpressionStatement { Expression: KThrowExpression or KJumpExpression } or KReturn or KBreak or KContinue:
        this.Statement(lambda.Body[^1], into);
        break;
      case KExpressionStatement { Expression: var value }:
        last(value);
        break;
      case { } other when frame.Result == IrType.Void:
        this.Statement(other, into);
        break;
      case null when frame.Result == IrType.Void:
        break;
      default:
        throw Refuse(KotlinFrontend.Function, lambda, "a lambda with a result ends with no expression");
    }

    this.Flush(into);
  }

  /// <summary>
  /// <c>return</c>, <c>return@label</c>: a plain return leaves the function, where no lambda that is a
  /// value stands between; a labelled one leaves the lambda of the label - a value through its own
  /// return, an inline one by its result and the end of its pass.
  /// </summary>
  private void Returned(KReturn result, List<IrStmt> into) {
    if (result.Label is null || this._lambdas.All(frame => frame.Label != result.Label) && result.Label == this._function?.Name) {
      if (result.Label is null && this._lambdas.LastOrDefault(frame => !frame.Inline) is { LocalFunction: false })
        throw Refuse(KotlinFrontend.Function, result, "a return inside a lambda that is no argument of an inline function: Kotlin takes return@label there");

      this.PlainReturn(result, into);
      return;
    }

    var index = this._lambdas.FindLastIndex(frame => frame.Label == result.Label);
    if (index < 0)
      throw Refuse(KotlinFrontend.Function, result, $"there is no lambda labelled '{result.Label}'");

    var frame = this._lambdas[index];
    if (!frame.Inline) {
      if (this._lambdas.Skip(index + 1).Any(inner => !inner.Inline))
        throw Refuse(KotlinFrontend.Function, result, $"a return to the lambda '{result.Label}' from inside another lambda");

      this.PlainReturn(result, into);
      return;
    }

    // While the type of the lambda is probed, a value returned to it waits for that type: return@use emptyList().
    if (frame.Probed is { } probed) {
      probed.Add(result.Value is { } given && this.MayGiveNull(given) ? new KNull { At = given.At } : result.Value);
      return;
    }

    if (frame.Target is { } target) {
      if (result.Value is not { } value)
        throw Refuse(KotlinFrontend.Function, result, $"return@{result.Label} without the value of the lambda");

      this.AssignedValue(value, target, into);
    } else if (result.Value is { } effect) {
      this.ExpressionStatement(effect, into);
    }

    this.Flush(into);
    // A probe for the type of the result has no loop to leave.
    if (frame.Exit is { } exit)
      this.JumpTo(this._loops.IndexOf(exit), isBreak: true, into);
  }

  /// <summary>A value assigned to a local: a branching one in each branch.</summary>
  private void AssignedValue(KExpression value, IrLocal target, List<IrStmt> into) {
    if (Branching(value)) {
      this.Assigned(value, target, into);
      return;
    }

    var lowered = this.Coerce(this.Expression(value, target.Type), target.Type, value);
    if (this.IsChar(lowered))
      this._charLocals.Add(target);

    this.Flush(into);
    // A value that throws, error("…"), is the exception thrown: an assignment has no place for it in C#.
    into.Add(lowered is IrThrowExpression thrown ? new IrThrow(thrown.Exception) : new IrAssign(target, lowered));
  }

  private void PlainReturn(KReturn result, List<IrStmt> into) {
    if (result.Value is { } value)
      this.Return(value, into);
    else
      into.Add(new IrReturn(null));
  }

  #endregion

  #region Calls of function values

  /// <summary><c>f(x)</c> of a variable or a property of a function type, and <c>f.invoke(x)</c>: the value called with the arguments, the callee first.</summary>
  private IrExpr Invoke(IrExpr callee, KCall call) {
    var signature = SignatureOf(callee.Type)!;
    if (callee.Type.IsOptional)
      throw Refuse(KotlinFrontend.Function, call, "the call of a nullable function value: Kotlin takes f?.invoke(…) there");

    var arguments = call.Trailing is { } trailing ? [.. call.Arguments, trailing] : call.Arguments.ToList();
    if (callee is IrLocalRef { Local: var held } && this._parameterNames.TryGetValue(held, out var names)
        && (arguments.Any(argument => argument is KNamedArgument) || this._parameterDefaults.ContainsKey(held)))
      return this.InvokeNamed(callee, signature, names, arguments, call, this._parameterDefaults.TryGetValue(held, out var defaults) ? defaults : null);

    if (arguments.Count != signature.Parameters.Count || arguments.Any(argument => argument is KNamedArgument))
      throw Refuse(KotlinFrontend.Function, call, $"a function value of {signature.Parameters.Count} parameters takes as many arguments, none of them named");

    var function = this.Once(callee, "function");
    var values = arguments.Zip(signature.Parameters).Select(pair => this.Coerce(this.Expression(pair.First, pair.Second), pair.Second, pair.First)).ToList();
    return this.Invoked(callee, new IrInvoke(signature.Result, function, values));
  }

  /// <summary>The value of a call of a function value: a character where the local function it calls gives one.</summary>
  private IrExpr Invoked(IrExpr callee, IrInvoke call) => callee is IrLocalRef { Local: var held } && this._charFunctions.Contains(held) ? this.Char(call) : call;

  /// <summary>
  /// A call of a local function of a member of a class that names arguments (#4305): each goes to the parameter of
  /// its name. Where they stand out of the parameters' order, each is evaluated into a temporary first, in the order
  /// they stand in, as Kotlin evaluates them. A parameter the call leaves out takes its default (#4333), evaluated after the
  /// arguments it gives, in the parameters' order, where the variables it reads are still those the declaration saw.
  /// </summary>
  private IrExpr InvokeNamed(IrExpr callee, IrFunctionType signature, IReadOnlyList<string> names, List<KExpression> arguments, KCall call,
      (IReadOnlyList<KExpression?> Defaults, IReadOnlyList<(string Name, Variable? Seen)> Reads)? defaults = null) {
    var given = new KExpression?[names.Count];
    var order = new List<int>();
    for (var position = 0; position < arguments.Count; ++position) {
      var argument = arguments[position];
      var index = position;
      if (argument is KNamedArgument named) {
        index = Enumerable.Range(0, names.Count).FirstOrDefault(candidate => names[candidate] == named.Name, -1);
        if (index < 0)
          throw Refuse(KotlinFrontend.Function, named, $"the local function has no parameter '{named.Name}'");

        if (given[index] is not null)
          throw Refuse(KotlinFrontend.Function, named, $"the argument '{named.Name}' is given twice");

        argument = named.Value;
      } else if (order.Where((target, at) => target != at).Any()) {
        throw Refuse(KotlinFrontend.Function, argument, "a positional argument after a named one out of its place");
      } else if (index >= names.Count) {
        break;
      }

      given[index] = argument;
      order.Add(index);
    }

    var defaulted = Enumerable.Range(0, names.Count).Where(index => given[index] is null && defaults?.Defaults[index] is not null).ToList();
    if (order.Count != arguments.Count || Enumerable.Range(0, names.Count).Any(index => given[index] is null && !defaulted.Contains(index)))
      throw Refuse(KotlinFrontend.Function, call, $"a local function of {names.Count} parameters takes an argument for each");

    if (defaulted.Count > 0)
      foreach (var (name, seen) in defaults!.Value.Reads)
        if (!Equals(this.Scope.Find(name), seen))
          throw Refuse(KotlinFrontend.Function, call, $"a default of the local function reads '{name}', which a declaration between them shadows");

    var function = this.Once(callee, "function");
    List<int> sequence = [.. order, .. defaulted];
    var reordered = sequence.Where((target, at) => target != at).Any();
    var values = new IrExpr[names.Count];
    foreach (var index in sequence) {
      var source = given[index] ?? defaults!.Value.Defaults[index]!;
      var value = this.Coerce(this.Expression(source, signature.Parameters[index]), signature.Parameters[index], source);
      values[index] = reordered ? this.Once(value, names[index]) : value;
    }

    return this.Invoked(callee, new IrInvoke(signature.Result, function, values));
  }

  #endregion

  #region Inline functions of the library

  /// <summary>The lambda of an inline function: the last argument or the trailing lambda; <see langword="null"/> where there is none.</summary>
  private static KLambda? LambdaOf(KCall call) => call.Trailing ?? call.Arguments.LastOrDefault() as KLambda;

  /// <summary>
  /// A lambda lowered where it stands, with its parameters bound to values: the statements go to
  /// <paramref name="into"/>, the result - where one is wanted - to a new local, which is returned.
  /// A <c>return@label</c> in the body makes the body a loop of one pass that it leaves.
  /// </summary>
  private IrLocal? Inline(KLambda lambda, string name, IReadOnlyList<IrExpr> arguments, IrType result, List<IrStmt> into) {
    var label = lambda.Label ?? name;
    var frame = new LambdaFrame(label, result, inline: true);
    var declared = into.Count;
    if (result != IrType.Void) {
      frame.Target = this.NewLocal("value", result);
      into.Add(new IrDeclare(frame.Target, null));
    }

    var returns = KotlinAstWalker.Descendants(lambda).Any(pair => pair.Node is KReturn { Label: var target } && target == label);
    this._lambdas.Add(frame);
    try {
      this.Scoped(() => {
        if (lambda.Parameters.Count == 0 ? arguments.Count > 1 : lambda.Parameters.Count != arguments.Count)
          throw Refuse(KotlinFrontend.Function, lambda, $"the lambda of {name} takes {arguments.Count} parameters");

        var parameters = this.BindParameters(lambda, [.. arguments.Select(argument => argument.Type)], declare: true);
        foreach (var (parameter, argument) in parameters.Zip(arguments)) {
          if (this.IsChar(argument))
            this._charLocals.Add(parameter);

          into.Add(new IrDeclare(parameter, argument));
        }

        void Body(List<IrStmt> body) => this.LambdaBody(lambda, frame, body, value => {
          if (frame.Target is { } target) {
            this.AssignedValue(value, target, body);
          } else {
            this.ExpressionStatement(value, body);
          }
        });

        if (!returns) {
          Body(into);
          return 0;
        }

        this.Looped(null, into, () => {
          frame.Exit = this._loops[^1];
          frame.Exit.Hidden = true;
          var body = new List<IrStmt>();
          Body(body);
          // A body that ends in a throw or a jump has left already.
          if (!Terminates(body))
            body.Add(new IrBreak());

          return new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body));
        });
        // A return out of a loop inside goes by a flag, past which C# does not see that the result is assigned (#4547).
        if (frame is { Target: { } held, Exit.BreakFlag: not null })
          into[declared] = new IrDeclare(held, Placeholder(result));

        return 0;
      });
    } finally {
      this._lambdas.RemoveAt(this._lambdas.Count - 1);
    }

    return frame.Target;
  }

  /// <summary>A value of a type no path reads, for a declaration a compiler would take for unassigned; none of a function type, which has no such value.</summary>
  private static IrExpr? Placeholder(IrType type)
    => type.IsOptional ? new IrNone(type)
      : type.IsString ? new IrStrConst("")
      : type.IsInteger || type.IsFloat || type == IrType.Bool || type.IsEnum ? new IrConst(type, 0)
      : type.IsCollection ? new IrCollection(type.IsList ? IrCollectionOp.ListNew : type.Kind == IrTypeKind.Set ? IrCollectionOp.SetNew : IrCollectionOp.MapNew, type, [])
      : type.Signature is null ? new IrNull(type) : null;

  /// <summary>
  /// A loop of the library over a list, a set, an array, a string or a range: <paramref name="body"/>
  /// builds each pass from the element and the frame of the loop, which <see cref="JumpTo"/> leaves.
  /// </summary>
  private void Each(KExpression source, List<IrStmt> into, Action<IrExpr, Loop, List<IrStmt>> body) {
    var loop = new KFor(null, EachName, source, new KBlock([new Spliced(statements => {
      var frame = this._loops[^1];
      frame.Hidden = true;
      body(new IrLocalRef(this.Scope.Find(EachName)!.Local), frame, statements);
    }) { At = source.At }]) { At = source.At }) { At = source.At };
    this.For(loop, into);
  }

  /// <summary>
  /// The standard library's inline functions with a lambda: on a collection, an array, a string or a
  /// range the loops <c>forEach</c>, <c>map</c>, <c>filter</c>, <c>any</c>, <c>sumOf</c> and the
  /// others; on any value the scope functions <c>let</c>, <c>also</c>, <c>run</c>, <c>apply</c>,
  /// <c>takeIf</c> and <c>takeUnless</c>. <see langword="null"/> where the call is none of them.
  /// </summary>
  private IrExpr? HigherOrder(KMember member, KCall call, IrType? expected) {
    // A callable reference in the lambda's place is the lambda it stands for: list.map(::f).
    if (call.Trailing is null && call.Arguments.LastOrDefault() is KReference { Name: not "class" } reference && _higherOrder.Contains(member.Name))
      call = call with { Arguments = [.. call.Arguments.SkipLast(1), this.ReferenceLambda(reference, null).Lambda] };

    // A function value there is the lambda that calls it: list.any(test) (#4868). A safe call evaluates it where its receiver is not null alone.
    if (_higherOrder.Contains(member.Name) && call.Trailing is null && call.Arguments is [.., var given] && this.FunctionTypeOf(given) is { } function && !this.IsDeclared(member)) {
      if (member.Safe)
        return this.Safe(member.Receiver, receiver => call with { Callee = member with { Receiver = receiver, Safe = false } }, expected);

      call = this.WithFunctionValue(member, call, function);
      member = (KMember)call.Callee;
    }

    if (InstanceFilter(member, call) is { } instances && !this.IsDeclared(member))
      return this.Looping(member with { Name = "mapNotNull" }, call with { Callee = member with { Name = "mapNotNull" }, Trailing = instances, TypeArguments = [] }, instances, [], expected);

    // joinToString without a transform joins the elements as they are: the lambda { it } (#2698).
    if (member.Name == "joinToString" && call.Trailing is null && call.Arguments.Count <= 1 && call.Arguments.All(argument => argument is not (KLambda or KNamedArgument or KSpread)))
      call = call with { Trailing = new KLambda([], [new KExpressionStatement(new KName("it") { At = call.At }) { At = call.At }]) { At = call.At } };

    // zipWithNext() is the transform that pairs the two neighbours, { a, b -> a to b } (#4278).
    if (member.Name == "zipWithNext" && call.Trailing is null && call.Arguments.Count == 0)
      call = call with {
        Trailing = new KLambda([new KParameter("a", null, null) { At = call.At }, new KParameter("b", null, null) { At = call.At }],
          [new KExpressionStatement(new KBinary(new KName("a") { At = call.At }, "to", new KName("b") { At = call.At }) { At = call.At }) { At = call.At }]) { At = call.At }
      };

    if (LambdaOf(call) is not { } lambda)
      return null;

    var others = call.Trailing is null ? call.Arguments.Take(call.Arguments.Count - 1).ToList() : call.Arguments.ToList();
    switch (member.Name) {
      case "let" or "also" or "run" or "apply" or "takeIf" or "takeUnless" when others.Count == 0:
        return this.Scoping(member, lambda, call, expected);
      case "use" when others.Count == 0:
        return this.Used(member, lambda, call);
      // A safe call is the call of the map its receiver holds, which the safe call lowers (#2798).
      case "mapValues" when others.Count == 0 && !member.Safe && this.ProbedType(member.Receiver) is { } probed && (probed.IsOptional ? probed.Underlying! : probed).Kind == IrTypeKind.Map:
        return this.MapValues(member, call, lambda);
      case "filterKeys" or "filterValues" when others.Count == 0 && !member.Safe && this.ProbedType(member.Receiver) is { } filtered && (filtered.IsOptional ? filtered.Underlying! : filtered).Kind == IrTypeKind.Map:
        return this.MapFiltered(member, call, lambda);
      case "mapNotNull" or "map" or "forEach" when others.Count == 0 && !member.Safe && this.ProbedType(member.Receiver) is { } entries && (entries.IsOptional ? entries.Underlying! : entries).Kind == IrTypeKind.Map:
        return this.MapEntries(member, call, lambda);
      case "forEach" or "forEachIndexed" or "map" or "mapIndexed" or "filter" or "filterNot" or "any" or "all" or "none" or "count"
        or "sumOf" or "firstOrNull" or "lastOrNull" or "first" or "last" or "indexOfFirst" or "indexOfLast" or "maxOf" or "minOf"
        or "maxByOrNull" or "minByOrNull" or "maxBy" or "minBy" or "fold" or "joinToString" or "mapNotNull" or "filterIndexed" or "associateWith" or "sortedBy" or "sortedByDescending"
        or "flatMap" or "associate" or "zipWithNext":
        return this.Looping(member, call, lambda, others, expected);
      // The selectors of a list or a set alone; a map, an array or a string keeps the refusal of its own members.
      case "minOfOrNull" or "maxOfOrNull" or "firstNotNullOfOrNull" when others.Count == 0 && this.ProbedType(member.Receiver) is { } probed && (probed.IsOptional ? probed.Underlying! : probed) is { IsList: true } or { Kind: IrTypeKind.Set }:
        return this.Looping(member, call, lambda, others, expected);
      // groupBy { key } and groupBy({ key }) { value } (#4), a callable reference standing for either lambda.
      case "distinctBy" when others.Count == 0:
        return this.DistinctBy(member, call, lambda, expected);
      case "groupBy" or "associateBy" when others.Count == 0:
        return this.Grouping(member, call, lambda, null, expected);
      case "groupBy" or "associateBy" when others is [KLambda selector]:
        return this.Grouping(member, call, selector, lambda, expected);
      case "groupBy" or "associateBy" when others is [KReference { Name: not "class" } selector]:
        return this.Grouping(member, call, this.ReferenceLambda(selector, null).Lambda, lambda, expected);
      case "groupBy" or "associateBy" when others is [var key] && this.IsSettled(key) && this.FunctionTypeOf(key) is { } signature:
        return this.Grouping(member, call, this.Calling(key, signature, false), lambda, expected);
      default:
        return null;
    }
  }

  /// <summary>The functions of the library <see cref="HigherOrder"/> inlines.</summary>
  private static readonly HashSet<string> _higherOrder = new(StringComparer.Ordinal) {
    "let", "also", "run", "apply", "takeIf", "takeUnless", "forEach", "forEachIndexed", "map", "mapIndexed", "filter", "filterNot", "any", "all", "none", "count",
    "sumOf", "firstOrNull", "lastOrNull", "first", "last", "indexOfFirst", "indexOfLast", "maxOf", "minOf", "maxByOrNull", "minByOrNull", "maxBy", "minBy", "fold", "joinToString",
    "mapNotNull", "filterIndexed", "associateWith", "sortedBy", "sortedByDescending", "mapValues", "flatMap", "filterKeys", "filterValues", "associate", "groupBy", "associateBy", "distinctBy",
    "minOfOrNull", "maxOfOrNull", "firstNotNullOfOrNull", "zipWithNext"
  };

  /// <summary>
  /// <c>m.mapValues { … }</c> (#2798): a new map in the order of insertion, each key of the map in the map's
  /// order with the lambda's value of its entry, an instance of the module's entry class (<see cref="Entry"/>),
  /// as the library fills a <c>LinkedHashMap</c> in the source's order.
  /// </summary>
  private IrExpr MapValues(KMember member, KCall call, KLambda lambda) {
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var map = this.Value(this.Expression(member.Receiver, null));
    // What the receiver set pending, a map a call before it made among them, comes before the loop, not inside the lambda's body.
    statements.AddRange(this._pending);
    this._pending.Clear();
    var entry = this.Entry(map.Type.Key!, map.Type.Element!, call);
    var entryType = IrType.Object(entry.Type!);
    var produced = this.InferResult(lambda, [entryType], "mapValues");
    var type = this.Checked(IrType.Map(map.Type.Key!, produced, MapOrder.Insertion), call);
    var source = this.NewLocal("source", map.Type);
    var made = this.NewLocal("mapped", type);
    var key = this.NewLocal("key", map.Type.Key!);
    var value = this.NewLocal("value", map.Type.Element!);
    statements.Add(new IrDeclare(source, map));
    statements.Add(new IrDeclare(made, new IrCollection(IrCollectionOp.MapNew, type, [])));
    var body = new List<IrStmt>();
    var target = this.Inline(lambda, "mapValues", [new IrNew(entryType, entry.Type!.Constructors[0], [new IrLocalRef(key), new IrLocalRef(value)])], produced, body)!;
    body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [new IrLocalRef(made), new IrLocalRef(key), new IrLocalRef(target)])));
    statements.Add(new IrForEachCollection(new IrLocalRef(source), EnumerationMode.Checked, key, value, new IrBlock(body)));
    this.Restore(saved, statements);
    return new IrLocalRef(made);
  }

  /// <summary>
  /// <c>m.mapNotNull { (k, v) -> … }</c> of a map (#3566): a list of the lambda's values that are not null, of each
  /// entry in the map's order, as the library fills an <c>ArrayList</c>; <c>map</c> keeps every value and <c>forEach</c>
  /// none (#4805).
  /// </summary>
  private IrExpr MapEntries(KMember member, KCall call, KLambda lambda) {
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var map = this.Value(this.Expression(member.Receiver, null));
    // What the receiver set pending comes before the loop, as in MapValues (#3802).
    statements.AddRange(this._pending);
    this._pending.Clear();
    var entry = this.Entry(map.Type.Key!, map.Type.Element!, call);
    var entryType = IrType.Object(entry.Type!);
    var name = member.Name;
    var produced = name == "forEach" ? IrType.Void : this.InferResult(lambda, [entryType], name, nullable: name == "map");
    var source = this.NewLocal("source", map.Type);
    var key = this.NewLocal("key", map.Type.Key!);
    var value = this.NewLocal("value", map.Type.Element!);
    statements.Add(new IrDeclare(source, map));
    var body = new List<IrStmt>();
    var target = this.Inline(lambda, name, [new IrNew(entryType, entry.Type!.Constructors[0], [new IrLocalRef(key), new IrLocalRef(value)])], produced, body);
    var loop = new IrForEachCollection(new IrLocalRef(source), EnumerationMode.Checked, key, value, new IrBlock(body));
    if (target is null) {
      statements.Add(loop);
      this.Restore(saved, statements);
      return Unit;
    }

    if (this._charLocals.Contains(target))
      this.RequireChars(lambda);

    var drops = name == "mapNotNull" && produced.IsOptional;
    var type = this.Checked(IrType.List(drops ? produced.Underlying! : produced), call);
    var made = this.NewLocal("mapped", type);
    statements.Add(new IrDeclare(made, new IrCollection(IrCollectionOp.ListNew, type, [])));
    // A lambda that is never null adds every value, as the library's does.
    body.Add(drops
      ? new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(new IrLocalRef(target))),
        new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(made), new IrUnwrap(new IrLocalRef(target)) { IsTested = true }]))]), null)
      : new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(made), new IrLocalRef(target)])));
    statements.Add(loop);
    this.Restore(saved, statements);
    return new IrLocalRef(made);
  }

  /// <summary>The type of the elements a loop of the library runs over: found by a probe of the source.</summary>
  private IrType ElementOf(KExpression source) {
    if (this.RangeOf(source) is { } range)
      return this.Probe(() => this.Value(this.Expression(range.First, null))).Type;

    var type = this.Probe(() => this.Value(this.Expression(source, null))).Type;
    return type switch {
      { IsString: true } => IrType.U16,
      ({ IsArray: true } or { IsList: true } or { Kind: IrTypeKind.Set }) => type.Element!,
      _ => throw Refuse(KotlinFrontend.Function, source, $"a function of the library with a lambda on {this.An(type)} is outside the imported subset")
    };
  }

  /// <summary>The loops of the library: a pass per element, the lambda inlined into it.</summary>
  private IrExpr Looping(KMember member, KCall call, KLambda lambda, List<KExpression> others, IrType? expected) {
    if (member.Safe)
      return this.Safe(member.Receiver, receiver => this.Moved(call, call with { Callee = member with { Receiver = receiver, Safe = false } }), expected);

    var name = member.Name;
    var element = this.ElementOf(member.Receiver);
    var isChar = element == IrType.U16 && this.Probe(() => this.IsChar(this.Value(this.Expression(member.Receiver, null)))) || element == IrType.U16 && this.Probe(() => this.Value(this.Expression(member.Receiver, null))).Type.IsString;
    var indexed = name is "forEachIndexed" or "mapIndexed" or "filterIndexed";
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    IrLocal? index = null;
    if (indexed || name is "indexOfFirst" or "indexOfLast") {
      index = this.NewLocal("index", IrType.I32);
      statements.Add(new IrDeclare(index, new IrConst(IrType.I32, indexed ? 0 : -1)));
    }

    IrExpr Argument(IrExpr value) => value;
    IReadOnlyList<IrExpr> Arguments(IrExpr value) => indexed ? [new IrLocalRef(index!), value] : [Argument(value)];
    IrType Result(IReadOnlyList<IrType> types) => this.InferResult(lambda, types, name, isChar);
    void Step(List<IrStmt> body) {
      if (index is not null)
        body.Add(new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1))));
    }

    void Mark(IrLocal local) {
      if (isChar)
        this._charLocals.Add(local);
    }

    IrExpr result;
    switch (name) {
      case "forEach" or "forEachIndexed": {
        this.Each(member.Receiver, statements, (value, _, body) => {
          var held = this.Held(value, isChar);
          this.Inline(lambda, name, Arguments(held), IrType.Void, body);
          Step(body);
        });
        this.Restore(saved, statements);
        return Unit;
      }
      case "map" or "mapIndexed" or "mapNotNull": {
        var produced = Result(indexed ? [IrType.I32, element] : [element]);
        var stored = name == "mapNotNull" ? (produced.IsOptional ? produced.Underlying! : produced) : produced;
        var type = this.Checked(IrType.List(stored), call);
        var list = this.NewLocal("mapped", type);
        statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var target = this.Inline(lambda, name, Arguments(this.Held(value, isChar)), produced, body)!;
          if (this._charLocals.Contains(target))
            this.RequireChars(lambda, "a list");

          if (name == "mapNotNull" && produced.IsOptional)
            body.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(new IrLocalRef(target))),
              new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrUnwrap(new IrLocalRef(target)) { IsTested = true }]))]), null));
          else
            body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrLocalRef(target)])));
          Step(body);
        });
        result = new IrLocalRef(list);
        break;
      }
      // flatMap { … } (#2842): a new list of the elements of each collection the lambda gives, in order.
      case "flatMap": {
        var produced = Result([element]);
        if (!produced.IsList && produced.Kind != IrTypeKind.Set)
          throw Refuse(KotlinFrontend.Function, lambda, $"flatMap of a lambda that gives {this.An(produced)}, not a list or a set, is outside the imported subset");

        var type = this.Checked(IrType.List(produced.Element!), call);
        var list = this.NewLocal("flattened", type);
        statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var part = this.Inline(lambda, name, Arguments(this.Held(value, isChar)), produced, body)!;
          var item = this.NewLocal("item", produced.Element!);
          body.Add(new IrForEachCollection(new IrLocalRef(part), EnumerationMode.Checked, item, null,
            new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrLocalRef(item)]))])));
          Step(body);
        });
        result = new IrLocalRef(list);
        break;
      }
      case "filter" or "filterNot" or "filterIndexed": {
        var type = this.Checked(IrType.List(element), call);
        var list = this.NewLocal("filtered", type);
        statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var held = this.Held(value, isChar);
          var test = this.Inline(lambda, name, Arguments(held), IrType.Bool, body)!;
          IrExpr condition = name == "filterNot" ? new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(test)) : new IrLocalRef(test);
          body.Add(new IrIf(condition, new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), held]))]), null));
          Step(body);
        });
        // Kotlin's filter of a String is a String of the characters kept (#3155).
        result = this.Probe(() => this.Value(this.Expression(member.Receiver, null))).Type.IsString
          ? new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(IrType.U16), [new IrLocalRef(list)])])
          : new IrLocalRef(list);
        break;
      }
      case "any" or "all" or "none": {
        var found = this.NewLocal(name, IrType.Bool);
        statements.Add(new IrDeclare(found, new IrConst(IrType.Bool, name == "any" ? 0 : 1)));
        this.Each(member.Receiver, statements, (value, loop, body) => {
          var test = this.Inline(lambda, name, [this.Held(value, isChar)], IrType.Bool, body)!;
          IrExpr condition = name == "all" ? new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(test)) : new IrLocalRef(test);
          var exit = new List<IrStmt> { new IrAssign(found, new IrConst(IrType.Bool, name == "any" ? 1 : 0)) };
          this.JumpTo(this._loops.IndexOf(loop), isBreak: true, exit);
          body.Add(new IrIf(condition, new IrBlock(exit), null));
        });
        result = new IrLocalRef(found);
        break;
      }
      case "count": {
        var count = this.NewLocal("count", IrType.I32);
        statements.Add(new IrDeclare(count, new IrConst(IrType.I32, 0)));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var test = this.Inline(lambda, name, [this.Held(value, isChar)], IrType.Bool, body)!;
          body.Add(new IrIf(new IrLocalRef(test), new IrBlock([new IrAssign(count, new IrBinary(IrBinaryOp.Add, new IrLocalRef(count), new IrConst(IrType.I32, 1)))]), null));
        });
        result = new IrLocalRef(count);
        break;
      }
      case "sumOf": {
        var type = Result([element]);
        if (type != IrType.I32 && type != IrType.I64 && type != IrType.F64)
          throw Refuse(KotlinFrontend.Function, lambda, $"sumOf of {this.Spelled(type)} values: Kotlin sums Int, Long and Double");

        var sum = this.NewLocal("sum", type);
        statements.Add(new IrDeclare(sum, new IrConst(type, 0)));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var term = this.Inline(lambda, name, [this.Held(value, isChar)], type, body)!;
          body.Add(new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrLocalRef(sum), new IrLocalRef(term))));
        });
        result = new IrLocalRef(sum);
        break;
      }
      case "firstOrNull" or "lastOrNull" or "first" or "last": {
        if (!element.IsOptionalUnderlying)
          throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.Spelled(element)} elements is outside the imported subset");

        var type = IrType.Optional(element);
        var found = this.NewLocal("found", type);
        statements.Add(new IrDeclare(found, new IrNone(type)));
        Mark(found);
        var early = name is "firstOrNull" or "first";
        this.Each(member.Receiver, statements, (value, loop, body) => {
          var held = this.Held(value, isChar);
          var test = this.Inline(lambda, name, [held], IrType.Bool, body)!;
          var hit = new List<IrStmt> { new IrAssign(found, new IrSome(held)) };
          if (early)
            this.JumpTo(this._loops.IndexOf(loop), isBreak: true, hit);

          body.Add(new IrIf(new IrLocalRef(test), new IrBlock(hit), null));
        });
        if (name is "first" or "last") {
          statements.Add(new IrIf(new IrIsNone(new IrLocalRef(found)),
            new IrBlock([new IrThrow(this.NewException(IrExceptionClass.KeyNotFoundException, "Collection contains no element matching the predicate."))]), null));
          result = new IrUnwrap(new IrLocalRef(found)) { IsTested = true };
          break;
        }

        result = new IrLocalRef(found);
        break;
      }
      case "indexOfFirst" or "indexOfLast": {
        var at = this.NewLocal("position", IrType.I32);
        statements.Add(new IrDeclare(at, new IrConst(IrType.I32, -1)));
        this.Each(member.Receiver, statements, (value, loop, body) => {
          body.Add(new IrAssign(index!, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index!), new IrConst(IrType.I32, 1))));
          var test = this.Inline(lambda, name, [this.Held(value, isChar)], IrType.Bool, body)!;
          var hit = new List<IrStmt> { new IrAssign(at, new IrLocalRef(index!)) };
          if (name == "indexOfFirst")
            this.JumpTo(this._loops.IndexOf(loop), isBreak: true, hit);

          body.Add(new IrIf(new IrLocalRef(test), new IrBlock(hit), null));
        });
        result = new IrLocalRef(at);
        break;
      }
      case "maxOf" or "minOf" or "maxByOrNull" or "minByOrNull" or "maxBy" or "minBy": {
        // maxBy and minBy give the element itself and throw on an empty receiver, as maxOf does (#4196).
        var by = name.EndsWith("OrNull", StringComparison.Ordinal);
        var itself = name is "maxBy" or "minBy";
        var type = Result([element]);
        if (!type.IsInteger && !type.IsFloat)
          throw Refuse(KotlinFrontend.Function, lambda, $"{name} of {this.Spelled(type)} values is outside the imported subset");

        if (type.IsFloat)
          throw Refuse(KotlinFrontend.Function, lambda, $"{name} of floating-point values, whose NaN Kotlin orders by its own rules, is outside the imported subset");

        if (by && !element.IsOptionalUnderlying)
          throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.Spelled(element)} elements is outside the imported subset");

        var best = this.NewLocal("best", type);
        statements.Add(new IrDeclare(best, new IrConst(type, 0)));
        var any = this.NewLocal("seen", IrType.Bool);
        statements.Add(new IrDeclare(any, new IrConst(IrType.Bool, 0)));
        // The element chosen so far, none before the first: minBy and maxBy unwrap it once the receiver had one.
        IrLocal? chosen = null;
        if (by || itself) {
          chosen = this.NewLocal("chosen", IrType.Optional(element));
          statements.Add(new IrDeclare(chosen, new IrNone(IrType.Optional(element))));
          Mark(chosen);
        }

        var greater = name.StartsWith("max", StringComparison.Ordinal);
        this.Each(member.Receiver, statements, (value, _, body) => {
          var held = this.Held(value, isChar);
          var key = this.Inline(lambda, name, [held], type, body)!;
          var wide = type.Bits < 32 ? type.IsSigned ? IrType.I32 : IrType.U32 : type;
          var better = new IrBinary(greater ? IrBinaryOp.Greater : IrBinaryOp.Less, Widen(new IrLocalRef(key), wide), Widen(new IrLocalRef(best), wide));
          var take = new List<IrStmt> { new IrAssign(best, new IrLocalRef(key)), new IrAssign(any, new IrConst(IrType.Bool, 1)) };
          if (chosen is not null)
            take.Add(new IrAssign(chosen, new IrSome(held)));

          body.Add(new IrIf(new IrBinary(IrBinaryOp.LogicalOr, new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(any)), better), new IrBlock(take), null));
        });
        if (by) {
          result = new IrLocalRef(chosen!);
          break;
        }

        statements.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(any)),
          new IrBlock([new IrThrow(this.NewException(IrExceptionClass.KeyNotFoundException, "Collection is empty."))]), null));
        result = chosen is null ? new IrLocalRef(best) : new IrUnwrap(new IrLocalRef(chosen)) { IsTested = true };
        break;
      }
      case "minOfOrNull" or "maxOfOrNull": {
        // The least or greatest value of the selector, null for an empty collection; a NaN of a Double or a
        // Float is the result once met, as the min and max of kotlin.comparisons have it.
        var type = Result([element]);
        if (type != IrType.I32 && type != IrType.I64 && type != IrType.F64 && type != IrType.F32 && !type.IsString)
          throw Refuse(KotlinFrontend.Function, lambda, $"{name} of {this.Spelled(type)} values is outside the imported subset: Kotlin takes Int, Long, Double, Float and String");

        var best = this.NewLocal("best", type);
        statements.Add(new IrDeclare(best, type.IsString ? new IrStrConst("") : new IrConst(type, 0)));
        var any = this.NewLocal("seen", IrType.Bool);
        statements.Add(new IrDeclare(any, new IrConst(IrType.Bool, 0)));
        var greater = name.StartsWith("max", StringComparison.Ordinal);
        this.Each(member.Receiver, statements, (value, _, body) => {
          var key = this.Inline(lambda, name, [this.Held(value, isChar)], type, body)!;
          // Strings order by their UTF-16 units, as compareTo does; numbers as Math.max and Math.min do: -0.0 below 0.0, and a NaN stays.
          IrExpr next = type.IsString
            ? new IrConditional(new IrBinary(greater ? IrBinaryOp.Greater : IrBinaryOp.Less, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [new IrLocalRef(key), new IrLocalRef(best)]), new IrConst(IrType.I32, 0)), new IrLocalRef(key), new IrLocalRef(best))
            : Extreme(greater ? IrIntrinsicOp.Max : IrIntrinsicOp.Min, new IrLocalRef(best), new IrLocalRef(key));
          body.Add(new IrIf(new IrLocalRef(any),
            new IrBlock([new IrAssign(best, next)]),
            new IrBlock([new IrAssign(best, new IrLocalRef(key)), new IrAssign(any, new IrConst(IrType.Bool, 1))])));
        });
        result = new IrConditional(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(any)), new IrNone(IrType.Optional(type)), AsNullable(new IrLocalRef(best), IrType.Optional(type)));
        break;
      }
      case "firstNotNullOfOrNull": {
        // The first value of the selector that is not null, else null; the loop stops at the first.
        var produced = Result([element]);
        var type = IrType.Optional(produced.IsOptional ? produced.Underlying! : produced);
        var found = this.NewLocal("found", type);
        statements.Add(new IrDeclare(found, new IrNone(type)));
        this.Each(member.Receiver, statements, (value, loop, body) => {
          var candidate = this.Inline(lambda, name, [this.Held(value, isChar)], produced, body)!;
          var hit = new List<IrStmt> { new IrAssign(found, produced.IsOptional ? new IrLocalRef(candidate) : new IrSome(new IrLocalRef(candidate))) };
          this.JumpTo(this._loops.IndexOf(loop), isBreak: true, hit);
          if (produced.IsOptional)
            body.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(new IrLocalRef(candidate))), new IrBlock(hit), null));
        });
        result = new IrLocalRef(found);
        break;
      }
      case "sortedBy" or "sortedByDescending": {
        // The elements and their keys gathered in order, then sorted stably by the keys (#2816).
        var type = Result([element]);
        if (!type.IsInteger && !type.IsFloat && !type.IsString)
          throw Refuse(KotlinFrontend.Function, lambda, $"{name} by {this.Spelled(type)} values is outside the imported subset");

        if (isChar)
          this.RequireChars(lambda, "a list");

        var order = type.IsFloat ? (type == IrType.F64 ? IrType.I64 : IrType.I32) : type;
        var listType = this.Checked(IrType.List(element), call);
        var keyType = IrType.List(order);
        var items = this.NewLocal("sorted", listType);
        var keys = this.NewLocal("keys", keyType);
        statements.Add(new IrDeclare(items, new IrCollection(IrCollectionOp.ListNew, listType, [])));
        statements.Add(new IrDeclare(keys, new IrCollection(IrCollectionOp.ListNew, keyType, [])));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var held = this.Held(value, isChar);
          var key = this.Inline(lambda, name, [held], type, body)!;
          IrExpr ordered = type.IsFloat ? new IrCall(this.FloatOrder(type), order, [new IrLocalRef(key)]) : new IrLocalRef(key);
          body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(items), held])));
          body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(keys), ordered])));
        });
        statements.Add(new IrExprStmt(new IrCall(this.StableSort(listType, keyType, name == "sortedByDescending"), IrType.Void, [new IrLocalRef(items), new IrLocalRef(keys)])));
        result = new IrLocalRef(items);
        break;
      }
      // zipWithNext { a, b -> … } (#4278): the lambda of each element and the one before it, from the second element on.
      case "zipWithNext": {
        if (others.Count != 0)
          throw Refuse(KotlinFrontend.Function, call, "zipWithNext takes the lambda alone");

        // The neighbours of a string are characters, as every u16 is where no file names UShort (#4828).
        if (isChar)
          this.RequireChars(call, "zipWithNext");

        if (element.IsOptional)
          throw Refuse(KotlinFrontend.Type, call, $"zipWithNext of a list of nullable {Spelled(element.Underlying!)} elements is outside the imported subset");

        var produced = Result([element, element]);
        var type = this.Checked(IrType.List(produced), call);
        var list = this.NewLocal("zipped", type);
        var previous = this.NewLocal("previous", IrType.Optional(element));
        statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
        statements.Add(new IrDeclare(previous, new IrNone(IrType.Optional(element))));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var pair = new List<IrStmt>();
          var target = this.Inline(lambda, name, [new IrUnwrap(new IrLocalRef(previous)) { IsTested = true }, value], produced, pair)!;
          if (this._charLocals.Contains(target))
            this.RequireChars(lambda, "a list");

          pair.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrLocalRef(target)])));
          body.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(new IrLocalRef(previous))), new IrBlock(pair), null));
          body.Add(new IrAssign(previous, new IrSome(value)));
        });
        result = new IrLocalRef(list);
        break;
      }
      case "fold": {
        if (others.Count != 1)
          throw Refuse(KotlinFrontend.Function, call, "fold takes the initial value and the lambda");

        var initial = this.Value(this.Expression(others[0], null));
        var type = initial.Type;
        var accumulator = this.NewLocal("accumulator", type);
        this.Flush(statements);
        statements.Add(new IrDeclare(accumulator, initial));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var next = this.Inline(lambda, name, [new IrLocalRef(accumulator), this.Held(value, isChar)], type, body)!;
          body.Add(new IrAssign(accumulator, new IrLocalRef(next)));
        });
        result = new IrLocalRef(accumulator);
        break;
      }
      case "joinToString": {
        var separator = others.Count switch {
          0 => (IrExpr)new IrStrConst(", "),
          1 when others[0] is not KNamedArgument => this.Coerce(this.Expression(others[0], IrType.String), IrType.String, others[0]),
          _ => throw Refuse(KotlinFrontend.Function, call, "joinToString with a prefix, a postfix or a limit is outside the imported subset")
        };
        var text = this.NewLocal("joined", IrType.String);
        var first = this.NewLocal("first", IrType.Bool);
        this.Flush(statements);
        statements.Add(new IrDeclare(text, new IrStrConst("")));
        statements.Add(new IrDeclare(first, new IrConst(IrType.Bool, 1)));
        var gap = this.Once(separator, "separator");
        this.Flush(statements);
        this.Each(member.Receiver, statements, (value, _, body) => {
          // A null is joined as "null", so a nullable part stays one (#4345).
          var part = this.Inline(lambda, name, [this.Held(value, isChar)], this.Probe(() => this.InferResult(lambda, [element], name, isChar, nullable: true)), body)!;
          body.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(first)), new IrBlock([new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrLocalRef(text), gap]))]), null));
          body.Add(new IrAssign(first, new IrConst(IrType.Bool, 0)));
          body.Add(new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrLocalRef(text), this.Text(new IrLocalRef(part), lambda)])));
        });
        result = new IrLocalRef(text);
        break;
      }
      // associate { k to v } (#3758): a map of each pair the lambda gives, in order, a repeated key keeping its place.
      case "associate": {
        var produced = Result([element]);
        if (this.ContainerOf(produced) is not { } pair || !this.IsTuple(pair) || this._entries.Contains(pair) || pair.Fields.Count != 2)
          throw Refuse(KotlinFrontend.Function, lambda, $"associate of a lambda that gives {this.An(produced)}, not a Pair, is outside the imported subset");

        var map = this.NewLocal("associated", this.PairMap(pair, call));
        statements.Add(new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, map.Type, [])));
        this.Each(member.Receiver, statements, (value, _, body) => {
          var target = this.Inline(lambda, name, [this.Held(value, isChar)], produced, body)!;
          body.Add(PutPair(new IrLocalRef(map), new IrLocalRef(target), pair));
        });
        result = new IrLocalRef(map);
        break;
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, $"{name} with a lambda is outside the imported subset");
    }

    this.Restore(saved, statements);
    return result;
  }

  /// <summary>
  /// A floating-point number as an integer of its width that orders as <c>Double.compareTo</c> and
  /// <c>Float.compareTo</c> do (#2816): -0.0 below 0.0 and NaN above every other value - the canonical bits,
  /// their magnitude flipped where the sign is set.
  /// </summary>
  private string FloatOrder(IrType type) {
    var bits = type == IrType.F64 ? IrType.I64 : IrType.I32;
    var width = bits == IrType.I64 ? 63 : 31;
    return this.Helper($"order {type}", bits, [new IrLocal("value", type)], parameters => {
      var raw = new IrLocal("bits", bits);
      IrExpr Number(long value) => new IrConst(bits, value);
      return [
        new IrDeclare(raw, new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [new IrLocalRef(parameters[0])]),
          Number(bits == IrType.I64 ? JavaDoubleNaN : JavaFloatNaN), new IrIntrinsic(IrIntrinsicOp.FloatBits, bits, [new IrLocalRef(parameters[0])]))),
        new IrReturn(new IrBinary(IrBinaryOp.Xor, new IrLocalRef(raw),
          new IrBinary(IrBinaryOp.And, new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(raw), new IrConst(IrType.I32, width)), Number(bits == IrType.I64 ? long.MaxValue : int.MaxValue))))
      ];
    });
  }

  /// <summary>
  /// A stable insertion sort of a list by a list of keys of the same length, ascending or descending, as
  /// <c>sortedBy</c> sorts (#2816): an element moves only past keys that are strictly out of order.
  /// </summary>
  private string StableSort(IrType listType, IrType keyType, bool descending) {
    var key = keyType.Element!;
    return this.Helper($"sort {listType} {keyType} {(descending ? "descending" : "ascending")}", IrType.Void, [new IrLocal("items", listType), new IrLocal("keys", keyType)], parameters => {
      var (items, keys) = (parameters[0], parameters[1]);
      var i = new IrLocal("i", IrType.I32);
      var j = new IrLocal("j", IrType.I32);
      var item = new IrLocal("item", listType.Element!);
      var held = new IrLocal("held", key);
      IrExpr At(IrLocal list, IrExpr index, IrType type) => new IrCollection(IrCollectionOp.ListGet, type, [new IrLocalRef(list), index]);
      IrExpr Before() => new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(j), new IrConst(IrType.I32, 1));
      IrExpr previous = At(keys, Before(), key);
      IrExpr OutOfOrder(IrExpr left, IrExpr right) => key.IsString
        ? new IrBinary(descending ? IrBinaryOp.Less : IrBinaryOp.Greater, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [left, right]), new IrConst(IrType.I32, 0))
        // The IR compares integers of 32 bits and more, in which a Byte or a Short is the same value.
        : new IrBinary(descending ? IrBinaryOp.Less : IrBinaryOp.Greater, key.IsInteger && key.Bits < 32 ? Widen(left, IrType.I32) : left, key.IsInteger && key.Bits < 32 ? Widen(right, IrType.I32) : right);
      IrStmt Set(IrLocal list, IrExpr index, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [new IrLocalRef(list), index, value]));
      return [
        new IrDeclare(i, new IrConst(IrType.I32, 1)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(items)])), new IrBlock([
          new IrDeclare(item, At(items, new IrLocalRef(i), listType.Element!)),
          new IrDeclare(held, At(keys, new IrLocalRef(i), key)),
          new IrDeclare(j, new IrLocalRef(i)),
          new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Greater, new IrLocalRef(j), new IrConst(IrType.I32, 0)), OutOfOrder(previous, new IrLocalRef(held))), new IrBlock([
            Set(items, new IrLocalRef(j), At(items, Before(), listType.Element!)),
            Set(keys, new IrLocalRef(j), At(keys, Before(), key)),
            new IrAssign(j, Before())
          ])),
          Set(items, new IrLocalRef(j), new IrLocalRef(item)),
          Set(keys, new IrLocalRef(j), new IrLocalRef(held)),
          new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))
        ]))
      ];
    });
  }

  /// <summary>An element as the lambda sees it: a character stays a character.</summary>
  private IrExpr Held(IrExpr value, bool isChar) {
    if (isChar && value is IrLocalRef { Local: var local })
      this._charLocals.Add(local);

    return value;
  }

  /// <summary>The statements of a loop of the library go before the statement it stands in, after what that statement needed before.</summary>
  private void Restore(List<IrStmt> saved, List<IrStmt> statements) {
    statements.InsertRange(0, this._pending);
    this._pending.Clear();
    this._pending.AddRange(saved);
    this._pending.AddRange(statements);
  }

  /// <summary>
  /// <c>let</c>, <c>also</c>, <c>run</c>, <c>apply</c>, <c>takeIf</c>, <c>takeUnless</c>: the receiver
  /// evaluated once, the lambda inlined with it as <c>it</c> (or as <c>this</c>, for <c>run</c> and
  /// <c>apply</c>, #3760), the result the lambda's or the receiver.
  /// </summary>
  private IrExpr Scoping(KMember member, KLambda lambda, KCall call, IrType? expected) {
    if (member.Name == "apply" && !member.Safe && this.ProbedType(member.Receiver) is { } probed && (this.IsFactory(probed) || this.IsBuilder(probed)))
      return this.ParserApplied(member, lambda);

    if (member.Name is "run" or "apply" && this.ScopeInPlace(call) is { } inPlace)
      return inPlace;

    if (member.Safe)
      return this.Safe(member.Receiver, receiver => {
        // Only the null test stands before the call the safe one becomes, and Safe keeps its statements behind that.
        var held = new KCall(member with { Receiver = receiver, Safe = false }, [], lambda) { At = member.At };
        this._earlierOperands[held] = [];
        return this.Moved(call, held);
      }, expected);

    if (member.Name is "run" or "apply")
      return this.ReceiverScope(member.Name, member.Receiver, lambda, member, ReferenceEquals(call, this._discarded));

    // A receiver that may be null goes into the lambda as it is (#4639).
    var given = this.Expression(member.Receiver, null);
    var receiver = this.Once(given.Type.IsOptional && !this._unprovenValues.Contains(given) && !this.SurelyHolds(member.Receiver, given) ? given : this.Value(given), "receiver");
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    IrExpr result;
    switch (member.Name) {
      case "let": {
        // A call whose value nothing reads needs none of its lambda.
        var type = ReferenceEquals(call, this._discarded) ? IrType.Void : this.InferResult(lambda, [receiver.Type], "let");
        var produced = this.Inline(lambda, "let", [receiver], type, statements);
        result = produced is null ? Unit : new IrLocalRef(produced);
        break;
      }
      case "also":
        this.Inline(lambda, "also", [receiver], IrType.Void, statements);
        result = receiver;
        break;
      default: {
        if (!receiver.Type.IsOptional && !receiver.Type.IsOptionalUnderlying)
          throw Refuse(KotlinFrontend.Function, member, $"{member.Name} of {this.An(receiver)} is outside the imported subset");

        var test = this.Inline(lambda, member.Name, [receiver], IrType.Bool, statements)!;
        var type = receiver.Type.IsOptional ? receiver.Type : IrType.Optional(receiver.Type);
        IrExpr condition = member.Name == "takeIf" ? new IrLocalRef(test) : new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(test));
        result = new IrConditional(condition, AsNullable(receiver, type), new IrNone(type));
        break;
      }
    }

    this.Restore(saved, statements);
    return result;
  }

  #endregion

}
