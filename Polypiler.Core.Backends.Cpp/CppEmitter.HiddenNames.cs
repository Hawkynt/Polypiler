using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>Per class, the names of its own members and of those it inherits.</summary>
    private readonly Dictionary<IrClassType, HashSet<string>> _memberNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The namespace of the module, <c>a::b</c>.</summary>
    private string _namespace = "";

    /// <summary>The parameters and variables of the function that is written and of the lambdas around the current expression.</summary>
    private HashSet<string> _variableNames = [];

    /// <summary>
    /// The name a function of the namespace is called by: the bare one, or, where a variable or a member of the class
    /// hides it (C++ [basic.lookup.unqual]), the one from the global namespace on (#3264). So it is where a function of
    /// the standard library would be called instead (<see cref="CppStandardFunctions"/>).
    /// </summary>
    /// <param name="function">The C++ name of the function.</param>
    /// <param name="converts">Whether an argument is converted to the type of its parameter, an array to a <c>std::span</c>.</param>
    /// <returns>The name to write in front of the arguments.</returns>
    private string Reach(string function, bool converts = false)
      => (converts && CppStandardFunctions.Has(function)) || this._variableNames.Contains(function) || (this._currentClass is { } type && this._memberNames[type].Contains(function))
        ? $"::{this._namespace}::{function}"
        : function;

  }

}
