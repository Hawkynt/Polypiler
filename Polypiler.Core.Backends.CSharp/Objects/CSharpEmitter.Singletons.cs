using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// Classes with one instance (<see cref="IrClassType.Instance"/>, #2598): a sealed class whose only
/// constructor is private and whose instance is its own <c>static readonly</c> field <c>Instance</c>,
/// as visible as the class. C# makes the field when the class is first used, so it holds the instance
/// before anything reads it, as the module's initializer makes it first in the IR; the initializer
/// no longer makes it.
/// </summary>
public static partial class CSharpEmitter {

  /// <summary>The module without the statements of its initializer that make the instances of its classes, which the classes make themselves; an initializer left empty is dropped.</summary>
  private static IrModule WithoutInstances(IrModule module) {
    var instances = module.Types.OfType<IrClassType>().Select(type => type.Instance).OfType<IrGlobal>().ToHashSet();
    if (instances.Count == 0 || module.Functions.FirstOrDefault(function => function.Name == module.Initializer) is not { } initializer)
      return module;

    var rest = initializer.Body.Statements.SkipWhile(statement => statement is IrGlobalAssign assignment && instances.Contains(assignment.Global)).ToList();
    if (rest.Count == 0)
      return module with { Functions = [.. module.Functions.Where(function => function != initializer)], Initializer = null };

    return module with { Functions = [.. module.Functions.Select(function => function == initializer ? function with { Body = new IrBlock(rest) } : function)] };
  }

  private sealed partial class Writer {

    /// <summary>The class whose static member a global is: one of its static fields or its instance; <see langword="null"/> for a global of the static class.</summary>
    private IrClassType? OwnerOf(IrGlobal global)
      => this._module.Types.OfType<IrClassType>().FirstOrDefault(type => type.StaticFields.Contains(global) || type.Instance == global);

    /// <summary>The field of the instance of a class with one, <c>static readonly T Instance = new T();</c>, as visible as the class.</summary>
    private CsField InstanceField(IrClassType type, IrGlobal instance, Dictionary<string, IrFunction> functions) {
      var constructor = type.Constructors.First(constructor => functions[constructor.Function].Parameters.Count == 1);
      return new CsField([TypeVisibility(type.Visibility), "static", "readonly"], new CsType(this.TypeName(instance.Type)), this.MemberNames(type)[instance],
        this.Stored(new IrNew(IrType.Object(type), constructor, [])));
    }

  }

}
