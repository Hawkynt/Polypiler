using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Initializers of static fields that the initializer of a global cannot hold (#3110), such as a call that
/// takes a list as a span: each is the result of a private function of the module, which the global is
/// initialised with. That function reads and writes no static field, as every function an initializer calls.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The functions that compute the initializer of a static field, by their names, with the name of the field.</summary>
  private readonly Dictionary<string, (IrFunction Function, string Field)> _initials = [];

  /// <summary>The members a class shows to itself or its subclasses alone that the function of an initializer or a static constructor names, which stands outside the class.</summary>
  private readonly HashSet<ISymbol> _namedByInitializers = new(SymbolEqualityComparer.Default);

  /// <summary>Finds the methods, constructors and properties the initializers of the static fields of a class name, and those and the fields its static constructor names; one that takes part in an override keeps its visibility.</summary>
  private void FindNamedByInitializers(IEnumerable<MemberDeclarationSyntax> members)
    => this._namedByInitializers.UnionWith(members
      .Where(member => IsStaticConstructor(member) || member is FieldDeclarationSyntax or PropertyDeclarationSyntax { Initializer: not null } && member.Modifiers.Any(SyntaxKind.StaticKeyword))
      .SelectMany(field => field.DescendantNodes().OfType<ExpressionSyntax>())
      .Select(node => model.GetSymbolInfo(node).Symbol)
      .Where(symbol => symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol { IsStatic: false } && symbol is { IsVirtual: false, IsAbstract: false, IsOverride: false }
        && symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)!);

  /// <summary>The value of the initializer of a static field: as it is written, or a call of the function that computes it.</summary>
  private IrExpr Initial(ExpressionSyntax value, IrType type, string global) {
    // A list of constants needs nothing else, and may be lowered within an initializer that names it.
    if (type.IsArray && !IsComputed(model, value))
      return this.Written(value, type);

    var name = $"{global.Replace('.', '_')}_initial";
    this.Begin(name, null);
    var statements = new List<IrStmt>();
    // A spread is made in front of the statement its collection stands in, which only a function has.
    if (value.DescendantNodesAndSelf().Any(node => node is SpreadElementSyntax)) {
      this.Return(value, statements);
    } else {
      var initial = this.Written(value, type);
      if (IrVerifier.IsStaticInitializer(initial))
        return initial;

      statements.Add(new IrReturn(initial));
    }

    this.RefuseHiding(value, []);
    this.DeclareBound(statements, value);
    name = this.Unused(name);
    this._initials[name] = (new IrFunction(name, false, type, [], this._locals.ToList(), new IrBlock(statements)), global);
    return new IrCall(name, type, []);
  }

  private IrExpr Written(ExpressionSyntax value, IrType type) => value is InitializerExpressionSyntax list ? this.ArrayOf(type, list) : this.Value(value);

}
