using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The exception classes of .NET that are none of the IR's library and that no operation of the IR
/// throws (#2913): only the source throws one, so the module declares it as a class of its own,
/// derived from the nearest library class, the first time the source names it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The classes, by namespace and name, with the message .NET 10 gives one made without a message.</summary>
  private static readonly Dictionary<string, string> _declaredExceptions = new() {
    ["System.IO.InvalidDataException"] = "Found invalid data while decoding."
  };

  /// <summary>Whether the module declares an exception class of .NET, which is then not the class a caller of the translated code knows.</summary>
  private bool _declaresException;

  /// <summary>The class the module declares for an exception class of <see cref="_declaredExceptions"/>, or <see langword="null"/> for any other type.</summary>
  private IrClassType? DeclaredException(INamedTypeSymbol type) {
    // The type displayed as a whole ends in ? where the source allows null.
    if (!_declaredExceptions.TryGetValue($"{type.ContainingNamespace.ToDisplayString()}.{type.Name}", out var defaultMessage))
      return null;

    if (model.Compilation.GetSymbolsWithName(type.Name, SymbolFilter.Type).FirstOrDefault() is { } own) {
      var node = own.DeclaringSyntaxReferences[0].GetSyntax();
      var outer = path;
      path = node.SyntaxTree.FilePath;
      this.Report(new UnsupportedException(node, $"a second type named {type.Name}"));
      path = outer;
    }

    var declared = new IrClassType(type.Name) { IsSealed = type.IsSealed, Visibility = IrVisibility.Public };
    this._classes[type] = declared;
    this._types.Add(declared);
    this._declaresException = true;
    declared.Inherit(IrExceptionClass.Exception, []);
    declared.Define([]);
    var constructors = new List<IrConstructor>();
    foreach (var constructor in this.CalledConstructors(type)) {
      var arity = constructor.Parameters.Length;
      var creator = new IrConstructor($"{type.Name}.ctor{(constructors.Count == 0 ? "" : constructors.Count + 1)}");
      constructors.Add(creator);
      this._creators[constructor] = creator;
      this.Body(declared, () => {
        var receiver = Receiver(declared);
        List<IrLocal> parameters = [new("message", IrType.String), new("innerException", IrExceptionClass.Reference)];
        parameters = parameters[..arity];
        List<IrExpr> arguments = arity == 0 ? [new IrStrConst(defaultMessage)] : [.. parameters.Select(parameter => new IrLocalRef(parameter))];
        var library = IrExceptionClass.Constructor(IrExceptionClass.Exception, arguments.Count);
        return new IrFunction(creator.Function, false, IrType.Void, [receiver, .. parameters], [],
          new IrBlock([new IrExprStmt(new IrCall(library.Function, IrType.Void, [new IrLocalRef(receiver), .. arguments]))]));
      });
    }

    this._members[declared] = (constructors, [], [], []);
    if (this._membersDefined)
      this.DefineMembers();

    return declared;
  }

  /// <summary>
  /// The constructors of a class of .NET that the source calls, the one with the fewest parameters
  /// first: a target without inner exceptions can then write a class whose objects have none. A class
  /// that is only caught has the constructor without parameters.
  /// </summary>
  private List<IMethodSymbol> CalledConstructors(INamedTypeSymbol type) {
    var called = model.Compilation.SyntaxTrees
      .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>(), (tree, creation) => model.Compilation.GetSemanticModel(tree).GetSymbolInfo(creation).Symbol)
      .OfType<IMethodSymbol>().ToHashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
    var constructors = type.InstanceConstructors.Where(called.Contains).OrderBy(constructor => constructor.Parameters.Length).ToList();
    return constructors.Count > 0 ? constructors : [type.InstanceConstructors.First(constructor => constructor.Parameters.IsEmpty)];
  }

}
