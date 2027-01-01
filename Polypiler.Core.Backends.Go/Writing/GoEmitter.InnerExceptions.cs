using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The inner exception of an exception (#4657), which Go's package errors calls what an error wraps: the method
  // Unwrap gives it. A class of the module has it in a field beside its message; an exception of the library is
  // put into a plyCausedError with it. Only a module that reads one, or computes one, keeps any.
  private sealed partial class Writer {

    /// <summary>The method an error that wraps another has for the package <c>errors</c>.</summary>
    private const string UnwrapMethod = "Unwrap";

    /// <summary>Whether the module keeps the inner exceptions.</summary>
    private bool _keepsInner;

    /// <summary>Whether the module makes an exception of the library with an inner one it keeps.</summary>
    private bool _causes;

    /// <summary>Whether an error of the module may wrap one of the system, which is no inner exception: the module has operations of the host.</summary>
    private bool _wrapsSystem;

    /// <summary>The field of an exception class of the module that holds the inner exception, by the class that derives from the library's.</summary>
    private readonly Dictionary<IrClassType, string> _inners = new(ReferenceEqualityComparer.Instance);

    /// <summary>The function that gives the inner exception where an error may wrap one of the system.</summary>
    private string? _innerReader;

    /// <summary>Finds out whether the module keeps inner exceptions: it reads one, or hands one on whose evaluation could be observed.</summary>
    private void FindInnerExceptions(IrModule module) {
      foreach (var node in module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))) {
        this._keepsInner |= node switch {
          IrFieldLoad load => ReferenceEquals(load.Field, IrExceptionClass.InnerException),
          IrNew created when IrExceptionClass.IsLibrary(created.Constructor) => IsComputed(InnerOf(created.Arguments)),
          IrCall call when IrExceptionClass.ConstructorOf(call.Function) is not null => IsComputed(InnerOf([.. call.Arguments.Skip(1)])),
          _ => false
        };
        this._causes |= node is IrNew { Arguments: var given } made && IrExceptionClass.IsLibrary(made.Constructor) && InnerOf(given) is not null;
        this._wrapsSystem |= node is IrHost || node is IrIntrinsic operation && IsStreamCall(operation);
      }

      this._causes &= this._keepsInner;
    }

    /// <summary>The inner exception among the arguments of a constructor of the library; <see langword="null"/> where there is none.</summary>
    private static IrExpr? InnerOf(IReadOnlyList<IrExpr> arguments) => arguments is [_, { Type.IsInteger: false } inner, ..] and not [_, IrNull, ..] ? inner : null;

    /// <summary>Whether the evaluation of an inner exception could be observed.</summary>
    private static bool IsComputed(IrExpr? inner) => inner is not (null or IrLocalRef);

    /// <summary>The message and the inner exception a constructor of the library is given, evaluated in this order; the second is <see langword="null"/> where there is none or none is kept.</summary>
    private (GoExpr Message, GoExpr? Inner) MessageAndInner(IrClassType type, IReadOnlyList<IrExpr> arguments) {
      var message = this.MessageOf(type, arguments);
      if (!this._keepsInner || InnerOf(arguments) is not { } inner)
        return (this.Expression(message), null);

      var operands = this.Operands(message, this.As(inner, IrExceptionClass.Reference));
      // The field is an error, so what is stored needs no conversion to one.
      return (operands[0], operands[1] is GoCall { Callee: GoIdent { Name: "error" }, Arguments: [var plain] } ? plain : operands[1]);
    }

    /// <summary>An error of the library with the inner exception it was made with.</summary>
    private GoExpr Caused(GoExpr error, GoExpr inner)
      => new GoUnary("&", new GoComposite(this.Helper(GoHelpers.CausedError), [new GoKeyValue(Name("error"), error), new GoKeyValue(Name("inner"), inner)]));

    /// <summary>The inner exception of an exception: <c>e.Unwrap()</c> of a class of the module, <c>errors.Unwrap(e)</c> of any other.</summary>
    private GoExpr InnerException(IrFieldLoad load) {
      var target = this.Expression(load.Target);
      if (!IsError(load.Target.Type))
        return new GoCall(new GoSelector(target, UnwrapMethod), []) { Type = load.Type };

      var error = this.IsObject(load.Target) ? target : Call(this.Helper(GoHelpers.NotNilError), target);
      return new GoCall(this._wrapsSystem ? Name(this.InnerReader()) : Member("errors", "Unwrap"), [error]) { Type = load.Type };
    }

    /// <summary>The function that gives what an error wraps where the program made it, and <c>nil</c> for one of the host.</summary>
    private string InnerReader() {
      if (this._innerReader is { } known)
        return known;

      this._innerReader = this.TakeHelper("plyInner");
      List<GoExpr> types = [
        new GoStar(this.Helper(GoHelpers.CausedError)),
        .. this._classes.Where(type => !type.IsAbstract && IrExceptionClass.IsException(type)).Select(type => new GoStar(Name(this._types[type])))
      ];
      var error = Name("err");
      this._generated.Add(new GoFuncDecl(this._innerReader, new GoFuncType([new GoField([error.Name], Name("error"))], [new GoField([], Name("error"))]), new GoBlock([
        new GoSwitch(null, new GoTypeAssert(error, Name("type")), [new GoCaseClause(types, [new GoReturn([Call(Member("errors", "Unwrap"), error)])])]),
        new GoReturn([Name("nil")])
      ])) { IsHelper = true });
      return this._innerReader;
    }

  }

}
