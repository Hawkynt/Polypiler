using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  /// <summary>
  /// The exceptions of a module (docs/reference/exceptions.md, Perl): a class of the library is the text
  /// <c>Kind: message</c> perl dies with, a class of the module a blessed hash with the kind of the library class
  /// it derives from, its message and its fields.
  /// </summary>
  private sealed partial class Writer {

    private static readonly Dictionary<string, string> _exceptionKinds = new(StringComparer.Ordinal) {
      ["DivideByZeroException"] = "DivideByZero",
      ["OverflowException"] = "Overflow",
      ["IndexOutOfRangeException"] = "IndexOutOfRange",
      ["NullReferenceException"] = "NullReference",
      ["InvalidCastException"] = "InvalidCast",
      ["InvalidOperationException"] = "InvalidOperation",
      ["ArgumentException"] = "ContractViolation",
      ["ArgumentOutOfRangeException"] = "ArgumentOutOfRange",
      ["KeyNotFoundException"] = "KeyNotFound",
      ["FormatException"] = "InvalidFormat",
      ["AssertionException"] = "Assertion",
      ["Exception"] = "User"
    };

    /// <summary>Whether the module reads the inner exception of one, which the text of a library class has no room for.</summary>
    private bool _readsInnerException;

    private static string ExceptionKindName(IrClassType library) => _exceptionKinds.GetValueOrDefault(library.Name, library.Name);

    /// <summary>What a handler or a test of a library class asks for: its kind, and <c>Exception</c> for every exception.</summary>
    private static string CaughtKind(IrClassType library) => library == IrExceptionClass.Exception ? "Exception" : ExceptionKindName(library);

    /// <summary>The library class an exception class of the module derives from.</summary>
    private static IrClassType LibraryBase(IrClassType cls) => cls.IsLibrary ? cls : LibraryBase(cls.Base!);

    /// <summary>The first values of an object of an exception class of the module: its kind, the message it has where its constructor is given none, and its fields.</summary>
    private IEnumerable<string> ExceptionFields(IrClassType cls) {
      var library = LibraryBase(cls);
      yield return $"kind => '{ExceptionKindName(library)}'";
      foreach (var field in cls.AllFields)
        yield return $"{this.FieldKey(field)} => " + (field == IrExceptionClass.Message
          ? PerlNaming.StringLiteral(IrExceptionClass.DefaultMessage(library == IrExceptionClass.Exception ? cls : library))
          : this.DefaultValue(field.Type));
    }

    /// <summary>An exception of a library class: its text, or a hash where it has an inner exception the module reads.</summary>
    private string EmitExceptionConstruction(IrClassType cls, IrNew created) {
      var kind = ExceptionKindName(cls);
      if (created.Arguments.Count == 0)
        return $"\"{kind}: \" . {PerlNaming.StringLiteral(IrExceptionClass.DefaultMessage(cls))} . \"\\n\"";

      var message = this.MessageText(created.Arguments[0]);
      return this._readsInnerException && HasInner(created.Constructor)
        ? $"{{ kind => '{kind}', message => {message}, {this.FieldKey(IrExceptionClass.InnerException)} => {this.EmitExpr(created.Arguments[1])} }}"
        : $"\"{kind}: \" . {message} . \"\\n\"";
    }

    private static bool HasInner(IrConstructor constructor) => IrExceptionClass.Parameters(constructor) is [_, { IsObject: true }];

    private string MessageText(IrExpr message) {
      var text = this.EmitExpr(message);
      return this._profile.HasDefinedOr ? $"({text} // '')" : $"do {{ my $_m = {text}; defined($_m) ? $_m : '' }}";
    }

    /// <summary>
    /// The call of a library class's constructor by the constructor of a class derived from it: it writes the message and the
    /// inner exception; one given neither leaves the message the object was made with.
    /// </summary>
    private string EmitLibraryConstructorCall(IrConstructor constructor, IReadOnlyList<IrExpr> arguments) {
      if (arguments.Count == 1)
        return "()";

      var self = this.EmitExpr(arguments[0]);
      var message = $"{self}->{{{this.FieldKey(IrExceptionClass.Message)}}} = {this.MessageText(arguments[1])}";
      return HasInner(constructor)
        ? $"do {{ {message}; {self}->{{{this.FieldKey(IrExceptionClass.InnerException)}}} = {this.EmitExpr(arguments[2])}; }}"
        : message;
    }

    /// <summary>The inner exception of one: what its hash holds, and none of a text.</summary>
    private string EmitInnerException(string target)
      => $"do {{ my $_o = {target}; die \"NullReference: null object\\n\" unless defined $_o; ref($_o) ? $_o->{{{this.FieldKey(IrExceptionClass.InnerException)}}} : undef }}";

  }

}
