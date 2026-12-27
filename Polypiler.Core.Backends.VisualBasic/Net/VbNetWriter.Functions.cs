using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>The variables of the function being written that a lambda in it captures, whose storage they share.</summary>
  private IReadOnlySet<IrLocal> _captured = new HashSet<IrLocal>();

  /// <summary>
  /// The delegate type of a signature (#3293): <c>System.Func(Of …)</c> or <c>System.Action(Of …)</c> of
  /// as many parameters as the framework has them for; <see langword="null"/> where it has none.
  /// </summary>
  private string? DelegateName(IrFunctionType signature) {
    var count = signature.Parameters.Count;
    var isAction = signature.Result.Representation == IrType.Void;
    if (!(isAction && count == 1 || count <= 4 && this.Has(VbNetCapabilities.DelegateOfFour) || count <= 16 && this.Has(VbNetCapabilities.DelegateOfSixteen)))
      return null;

    var arguments = signature.Parameters.Select(this.TypeName).ToList();
    if (!isAction)
      arguments.Add(this.TypeName(signature.Result));
    return (isAction ? "System.Action" : "System.Func") + (arguments.Count == 0 ? "" : $"(Of {string.Join(", ", arguments)})");
  }

  /// <summary>A lambda, a function or a bound method where its place gives it its delegate type.</summary>
  private VnExpression Untyped(IrExpr function) {
    switch (function) {
      case IrLambda lambda:
        return this.Lambda(lambda, lambda.Body.Statements is [IrReturn { Value: not null }]);
      case IrFunctionRef reference:
        return new VnAddressOf(this.Outer(this.FunctionName(reference.Function)));
      default:
        var bound = (IrBoundMethod)function;
        return new VnAddressOf(this.Callee(new IrMethodCall(bound.Type.Signature!.Result, bound.Method, bound.Receiver, []) { Kind = bound.Kind }).Member);
    }
  }

  /// <summary>
  /// A lambda, with loops and names of its own: Visual Basic lets no variable in it hide one around it.
  /// One whose body is a single value is written on one line where a delegate type gives its result.
  /// </summary>
  private VnLambda Lambda(IrLambda lambda, bool isValue) {
    if (!isValue && !this.Has(VbNetCapabilities.StatementLambda))
      this.Inexpressible("Lambda of statements");

    var frames = this._frames;
    this._frames = new();
    List<VnParameter> parameters = [];
    VnExpression? value = null;
    var body = this.Block(inside => {
      parameters.AddRange(lambda.Parameters.Select(parameter => new VnParameter(this.Declare(parameter), this.TypeName(parameter.Type))));
      if (isValue)
        value = this.Stored(((IrReturn)lambda.Body.Statements[0]).Value!);
      else
        this.Write(lambda.Body, inside);
    });
    this._frames = frames;
    var returns = lambda.ReturnType.Representation == IrType.Void ? null : this.TypeName(lambda.ReturnType);
    return new VnLambda(parameters, returns, value, isValue ? [] : this.Ended(body, lambda.ReturnType));
  }

  /// <summary>
  /// A call of a function value: of a variable as <c>f(x)</c>, of a lambda where it stands as
  /// <c>(Function() As T … End Function)()</c>, which needs no delegate type, and of any other value
  /// through <c>Invoke</c>, as <c>(x)</c> after it would be an index or the arguments of a property.
  /// </summary>
  private VnInvoke Invocation(IrInvoke invocation) {
    VnExpression callee = invocation.Callee switch {
      IrFunctionRef reference => this.Outer(this.FunctionName(reference.Function)),
      IrLambda lambda when this.Has(VbNetCapabilities.StatementLambda) => this.Lambda(lambda, false),
      IrLocalRef local => this.Expression(local),
      var value => new VnMember(this.Expression(value), "Invoke")
    };
    return new VnInvoke(callee, [.. invocation.Arguments.Select(this.Stored)]);
  }

  /// <summary>
  /// A loop whose variables are ones of their own every pass: each pass copies them into variables the
  /// closures of the pass capture, and copies back what the body wrote before the step, in a
  /// <c>Finally</c>, which a <c>continue</c>, a <c>break</c> and a <c>return</c> run too.
  /// </summary>
  private VnDo PerIteration(IrFor loop) {
    var condition = this.Expression(loop.Condition);
    var outer = loop.PerIteration.ToDictionary(variable => variable, this.LocalName);
    var written = IrBodies.Writes(loop.Body);
    var frame = new Frame("Do", loop.Step.Statements.Count > 0);
    return new VnDo(condition, false, this.Block(pass => {
      var back = new List<VnStatement>();
      foreach (var variable in loop.PerIteration) {
        var inner = this.Fresh(outer[variable]);
        this._locals[variable] = inner;
        pass.Add(new VnDim(inner, this.TypeName(variable.Type), new VnName(outer[variable])));
        if (written.ContainsKey(variable))
          back.Add(new VnAssign(new VnName(outer[variable]), "=", new VnName(inner)));
      }

      if (back.Count == 0)
        this.Framed(frame, loop.Body, pass);
      else
        pass.Add(new VnTry(this.Within(frame, loop.Body), [], back));

      foreach (var (variable, name) in outer)
        this._locals[variable] = name;
      if (frame.Label is not null)
        pass.Add(new VnLabel(frame.Label));
      this.Write(loop.Step, pass);
    }));
  }

}
