using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>Whether an expression names an object in the frame of a function: its variable, or a parameter that refers to it.</summary>
    private bool IsInFrame(IrExpr expression) => expression is IrLocalRef { Local: var local } && this._objects.Holds(this.FunctionName, local);

    /// <summary>
    /// The declaration of a variable that is an object itself, <c>T x(a, b)</c>. Where its first argument could be read as
    /// a parameter, which makes the statement the declaration of a function (C++ [dcl.ambig.res]), and where the arguments
    /// need statements of their own, it is <c>auto x = T(a, b)</c>, which makes the object in the variable as well.
    /// </summary>
    /// <param name="name">The name of the variable.</param>
    /// <param name="made">The new object.</param>
    private string EmitFrameObject(string name, IrNew made) {
      var type = this._typeNames[made.Type.ClassType!];
      var code = this.EmitWithArguments(made.Constructor.Function, 1, made.Arguments, made.Type, arguments => $"{type}({arguments})", isMade: true);
      return CppText.Within(code, type, '(') is not { } arguments || NamesType(arguments) ? $"auto {name} = {code}"
        : arguments.Length == 0 ? $"{type} {name}" : $"{type} {name}({arguments})";
    }

    /// <summary>Whether a list of arguments begins with a type in front of a parenthesis: <c>std::vector&lt;T&gt;(x)</c>, <c>PlyBigInt(x)</c>.</summary>
    private static bool NamesType(string arguments) {
      var open = arguments.IndexOf('(');
      if (open <= 0)
        return false;

      var called = arguments[..open];
      return called.StartsWith("std::", StringComparison.Ordinal) ? called is not "std::move" : char.IsAsciiLetterUpper(called[0]);
    }

  }

}
