using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The exception classes of .NET that are none of the IR's library and that no operation of the IR
/// throws (#2913, #3934): only the source throws one, so the module declares it as a class of its own,
/// derived from the nearest library class, the first time the source names it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The classes, by namespace and name, with the message .NET 10 gives one made without a message.</summary>
  private static readonly Dictionary<string, string> _declaredExceptions = new() {
    ["System.IO.InvalidDataException"] = "Found invalid data while decoding.",
    ["System.IO.EndOfStreamException"] = "Attempted to read past the end of the stream."
  };

  /// <summary>Whether the module declares an exception class of .NET, which is then not the class a caller of the translated code knows.</summary>
  private bool _declaresException;

  /// <summary>The class the module declares for an exception class of <see cref="_declaredExceptions"/>, or <see langword="null"/> for any other type.</summary>
  private IrClassType? DeclaredException(INamedTypeSymbol type) {
    // The type displayed as a whole ends in ? where the source allows null.
    if (!_declaredExceptions.TryGetValue($"{type.ContainingNamespace.ToDisplayString()}.{type.Name}", out var defaultMessage))
      return null;

    var declared = this.Declare(type, IrExceptionClass.Exception);
    this._classes[type] = declared;
    var constructors = new List<IrConstructor>();
    foreach (var constructor in this.CalledConstructors(type)) {
      List<IrLocal> parameters = [new("message", IrType.String), new("innerException", IrExceptionClass.Reference)];
      parameters = parameters[..constructor.Parameters.Length];
      var creator = this.ExceptionConstructor(declared, $"{type.Name}.ctor{(constructors.Count == 0 ? "" : constructors.Count + 1)}", IrExceptionClass.Exception, parameters,
        parameters.Count == 0 ? [new IrStrConst(defaultMessage)] : [.. parameters.Select(parameter => new IrLocalRef(parameter))]);
      constructors.Add(creator);
      this._creators[constructor] = creator;
    }

    this.DefineConstructors(declared, constructors);
    return declared;
  }

  /// <summary>Declares a class of its own for an exception class of .NET; a type of the source that has the name already is refused.</summary>
  private IrClassType Declare(INamedTypeSymbol type, IrClassType @base) {
    if (model.Compilation.GetSymbolsWithName(type.Name, SymbolFilter.Type).FirstOrDefault() is { } own) {
      var node = own.DeclaringSyntaxReferences[0].GetSyntax();
      var outer = path;
      path = node.SyntaxTree.FilePath;
      this.Report(new UnsupportedException(node, $"a second type named {type.Name}"));
      path = outer;
    }

    var declared = new IrClassType(type.Name) { IsSealed = true, Visibility = IrVisibility.Public };
    this._types.Add(declared);
    this._declaresException = true;
    declared.Inherit(@base, []);
    declared.Define([]);
    return declared;
  }

  /// <summary>A constructor of a declared exception class, which calls the one of its library base class with as many arguments.</summary>
  private IrConstructor ExceptionConstructor(IrClassType declared, string name, IrClassType @base, List<IrLocal> parameters, List<IrExpr> arguments) {
    var creator = new IrConstructor(name);
    this.Body(declared, () => {
      var receiver = Receiver(declared);
      var library = IrExceptionClass.Constructor(@base, arguments.Count);
      return new IrFunction(creator.Function, false, IrType.Void, [receiver, .. parameters], [],
        new IrBlock([new IrExprStmt(new IrCall(library.Function, IrType.Void, [new IrLocalRef(receiver), .. arguments]))]));
    });
    return creator;
  }

  /// <summary>Gives a declared exception class its constructors, at once where the classes of the source have their members already.</summary>
  private void DefineConstructors(IrClassType declared, List<IrConstructor> constructors) {
    this._members[declared] = (constructors, [], [], []);
    if (this._membersDefined)
      this.DefineMembers();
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
