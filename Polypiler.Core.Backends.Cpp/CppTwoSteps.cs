using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Finds the classes made in two steps (#3281): a C++ constructor runs before a <c>std::shared_ptr</c> owns the
/// object and before the object is one of its own class, and a constructor of these classes needs both.
/// </summary>
internal sealed class CppTwoSteps {

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly HashSet<string> _members;

  private CppTwoSteps(IrModule module) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._members = module.Types.OfType<IrClassType>()
      .SelectMany(type => type.Constructors.Select(constructor => constructor.Function).Concat(type.Methods.Select(method => method.Function)))
      .ToHashSet(StringComparer.Ordinal);
  }

  /// <summary>The constructors of the hierarchies made in two steps.</summary>
  /// <param name="module">The module.</param>
  /// <param name="classes">The classes C++ declares, which the exceptions are not among.</param>
  public static IReadOnlySet<string> Of(IrModule module, IEnumerable<IrClassType> classes) {
    var finder = new CppTwoSteps(module);
    var early = IrConstruction.VirtualCalls(module, strict: true).Select(found => found.Constructor).ToHashSet(StringComparer.Ordinal);
    return classes.GroupBy(type => type.Lineage.Last(), ReferenceEqualityComparer.Instance)
      .Select(hierarchy => hierarchy.SelectMany(type => type.Constructors.Select(constructor => (Type: type, constructor.Function))).ToList())
      .Where(constructors => constructors.Any(made => early.Contains(made.Function) || finder.HandsItselfOn(made.Type, made.Function)))
      .SelectMany(constructors => constructors.Select(made => made.Function))
      .ToHashSet(StringComparer.Ordinal);
  }

  /// <summary>Whether a constructor of a class uses its object as a value, itself or through a method of the class it calls on it.</summary>
  private bool HandsItselfOn(IrClassType type, string constructor) {
    var seen = new HashSet<string>(StringComparer.Ordinal) { constructor };
    var pending = new Stack<string>(seen);
    while (pending.TryPop(out var name)) {
      var function = this._functions[name];
      if (InBody(function.Body))
        return true;

      bool IsSelf(IrExpr? value) => value is IrLocalRef read && ReferenceEquals(read.Local, function.Parameters[0]);

      bool InBody(IrStmt statement) => statement switch {
        IrBlock block => block.Statements.Any(InBody),
        IrFieldStore store when IsSelf(store.Target) => InValue(store.Value),
        _ => IrTree.Expressions(statement).Any(InValue) || IrTree.Blocks(statement).Any(InBody)
      };

      bool InValue(IrExpr value) {
        switch (value) {
          case IrLocalRef:
            return IsSelf(value);
          case IrFieldLoad load when IsSelf(load.Target):
            return false;
          case IrMethodCall call when IsSelf(call.Target):
            var callee = (call.Kind == IrMethodCallKind.Base ? call.Method : type.Implementation(call.Method) ?? type.Select(call.Method)).Function;
            if (seen.Add(callee))
              pending.Push(callee);
            return call.Arguments.Any(InValue);
          case IrCall { Arguments: [var made, ..] } call when IsSelf(made) && this._members.Contains(call.Function):
            return call.Arguments.Skip(1).Any(InValue);
          case IrLambda lambda:
            return InBody(lambda.Body);
          case IrBlockValue block:
            return InBody(block.Body) || InValue(block.Value);
          default:
            return IrTree.Operands(value).Any(InValue);
        }
      }
    }

    return false;
  }

}
