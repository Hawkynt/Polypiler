using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary>What the verifier says of an <see cref="IrRef"/> anywhere but in the two places a reference is bound.</summary>
  public const string ReferenceValue = "a reference is used as a value: it is bound only as an argument for a parameter passed by reference and as the initializer of a reference local";

  /// <summary>
  /// The rules of the module for references (ADR 0013 decision 2): a function that takes a parameter by
  /// reference is called only by <see cref="IrCall"/>, never used as a value, never a method or a
  /// constructor, and neither an iterator nor async.
  /// </summary>
  private static void References(IrModule module, IReadOnlyDictionary<string, Member> members, List<Diagnostic> diagnostics) {
    var taking = module.Functions.Where(function => function.Parameters.Any(parameter => parameter.IsReference)).Select(function => function.Name).ToHashSet();
    foreach (var function in module.Functions) {
      if (taking.Contains(function.Name) && members.ContainsKey(function.Name))
        diagnostics.Add(Error(function.Name, "a method or a constructor takes a parameter by reference"));

      if ((IrSequences.IsIterator(function) || function.IsAsync) && IrReferences.Uses(function))
        diagnostics.Add(Error(function.Name, "an iterator or async function holds a reference, which would outlive the call across a yield or an await"));

      foreach (var node in IrTree.Nodes(function.Body)) {
        var named = node switch {
          IrFunctionRef reference => reference.Function,
          IrBoundMethod bound => bound.Method.Function,
          _ => null
        };
        if (named is not null && taking.Contains(named))
          diagnostics.Add(Error(function.Name, $"the function '{named}', which takes a parameter by reference, is used as a value"));
      }
    }
  }

  private sealed partial class FunctionCheck {

    /// <summary>
    /// A reference bound to its place: the place is one a reference can name, of exactly the type of the
    /// reference, in scope, and - for a reference that writes - one that may be written.
    /// </summary>
    private void Bind(IrRef reference, IrLocalMode mode, IrType type, string what) {
      var place = reference.Place;
      if (!IrReferences.IsPlace(place)) {
        this.Require(false, $"{what} is bound to a {place.GetType().Name}, which is no place");
        return;
      }

      foreach (var operand in IrTree.Operands(place))
        this.Expression(operand);

      switch (place) {
        case IrLocalRef local:
          this.InScope(local.Local);
          this.Require(local.Local != this.Receiver || mode == IrLocalMode.In, "the receiver of a method is passed by reference");
          break;
        case IrGlobalRef global:
          this.Global(global.Global);
          this.Require(mode == IrLocalMode.In || !global.Global.Type.IsArray, $"the array global '{global.Global.Name}' is passed by reference");
          break;
        case IrArrayLoad load:
          this.Require(load.Index.Type.IsWord, $"an array index has the type {load.Index.Type}");
          break;
        case IrFieldLoad load:
          this.Member(load.Target, load.Field);
          this.Require(mode == IrLocalMode.In || this.MayWrite(load.Target, load.Field), $"the read-only field '{load.Field.Name}' is passed by reference");
          if (!load.Target.Type.IsObject && IrReferences.Root(load.Target) is { } root && !root.IsReference)
            this.InScope(root);

          break;
        case IrCollection list:
          this.Require(list.Arguments.Count == 2 && list.Arguments[0].Type.IsList && list.Arguments[1].Type.IsWord, "an element of a list is bound with the wrong operands");
          break;
        case IrRefLoad forwarded:
          this.Through(forwarded.Reference);
          this.Require(mode == IrLocalMode.In || forwarded.Reference.Mode != IrLocalMode.In, $"the read-only reference '{forwarded.Reference.Name}' is passed on to be written");
          break;
      }

      this.Require(place.Type == type, $"{what} of the type {type} is bound to a place of the type {place.Type}");
    }

    /// <summary>The arguments of a call: an <see cref="IrRef"/> exactly for a parameter passed by <c>ref</c> or <c>out</c>, and either for one passed <c>in</c>.</summary>
    private void Arguments(IReadOnlyList<IrExpr> arguments, IReadOnlyList<IrLocal>? parameters, string callee) {
      for (var index = 0; index < arguments.Count; ++index) {
        var argument = arguments[index];
        var parameter = parameters is not null && index < parameters.Count ? parameters[index] : null;
        if (parameter is { IsReference: true } && argument is IrRef reference) {
          this.Bind(reference, parameter.Mode, parameter.Type, $"the argument for '{parameter.Name}' of '{callee}'");
          continue;
        }

        this.Require(parameter is not { Mode: IrLocalMode.Ref or IrLocalMode.Out }, $"the argument for '{parameter?.Name}' of '{callee}', which is passed by reference, is no reference");
        this.Expression(argument);
      }
    }

    /// <summary>A reference read or written: a parameter or local of that mode, in scope.</summary>
    private void Through(IrLocal reference) {
      this.InScope(reference);
      this.Require(reference.IsReference, $"'{reference.Name}' is read or written through as a reference, which it is not");
    }

    /// <summary>The rules of the function for its <c>out</c> parameters, <see cref="IrOutParameters"/>.</summary>
    private void OutParameters() {
      foreach (var problem in IrOutParameters.Problems(function, name => functions.GetValueOrDefault(name)))
        this.Require(false, problem);
    }

    /// <summary>The nodes of references in <see cref="Expression"/>.</summary>
    private void ReferenceExpression(IrExpr expression) {
      switch (expression) {
        case IrRefLoad load:
          this.Through(load.Reference);
          break;
        default:
          this.Require(false, ReferenceValue);
          break;
      }
    }

    /// <summary>A write through a reference: one that may write, of the value's type.</summary>
    private void RefStore(IrRefStore store) {
      this.Through(store.Reference);
      this.Require(store.Reference.Mode != IrLocalMode.In, $"the read-only reference '{store.Reference.Name}' is written");
      this.Value(store.Value, store.Reference.Type, $"the value written through '{store.Reference.Name}'");
    }

    /// <summary>The declaration of a reference local: bound once, by its initializer, as <c>ref</c> or <c>in</c>.</summary>
    private void ReferenceDeclaration(IrDeclare declare) {
      var local = declare.Local;
      this.Require(local.Mode != IrLocalMode.Out, $"the local '{local.Name}' is declared out, which only a parameter is");
      if (declare.Initializer is IrRef reference)
        this.Bind(reference, local.Mode, local.Type, $"the reference local '{local.Name}'");
      else
        this.Require(false, $"the reference local '{local.Name}' is declared without the place it names");
    }

  }

}
