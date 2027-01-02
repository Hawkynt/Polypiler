using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Indexers of classes, structs (#3955) and interfaces (#4047). The accessors are methods of the class, <c>GetItem</c> and <c>SetItem</c>,
/// or functions of the module that take the struct first, <c>Kernel_GetItem</c>; <c>x[i]</c> and <c>x[i] = v</c> are calls
/// of them. A name the type has already, for a second indexer too, gets the first number from 2 on. An accessor that
/// implements one of an interface has the name it has there.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Refuses an indexer that is more than two accessors that take their parameters by value.</summary>
  private static void RefuseIndexer(IndexerDeclarationSyntax member) {
    if (member.ExplicitInterfaceSpecifier is not null)
      throw new UnsupportedException(member, "an explicit implementation of an indexer");

    foreach (var modifier in member.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.UnsafeKeyword))
        throw new UnsupportedException(member, $"the modifier {modifier.Text} on an indexer");

    if (member.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on an indexer");

    if (member.Type is RefTypeSyntax)
      throw new UnsupportedException(member, "an indexer that returns by reference");

    if (member.ParameterList.Parameters.FirstOrDefault(parameter => parameter.Modifiers.Count > 0 || parameter.Default is not null) is { } passed)
      throw new UnsupportedException(passed, "an indexer parameter with a modifier or a default value");

    if (member.AccessorList?.Accessors.FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.InitAccessorDeclaration)) is { } initial)
      throw new UnsupportedException(initial, "an init accessor of an indexer");
  }

  /// <summary>The accessors of an indexer, each with what it runs.</summary>
  private static IEnumerable<(IMethodSymbol Symbol, BlockSyntax? Body, ExpressionSyntax? Expression)> AccessorsOf(IndexerDeclarationSyntax member, IPropertySymbol symbol) {
    if (member.ExpressionBody is { } arrow)
      return [(symbol.GetMethod!, null, arrow.Expression)];

    return member.AccessorList!.Accessors.Select(accessor => (accessor.IsKind(SyntaxKind.GetAccessorDeclaration) ? symbol.GetMethod! : symbol.SetMethod!, accessor.Body, accessor.ExpressionBody?.Expression));
  }

  private static string AccessorName(IMethodSymbol accessor) => accessor.MethodKind == MethodKind.PropertyGet ? "GetItem" : "SetItem";

  /// <summary>Declares the accessors of an indexer of a class as methods.</summary>
  private void Indexer(IndexerDeclarationSyntax member, IrClassType owner, List<IrMethod> methods, MemberNames names) {
    RefuseIndexer(member);
    foreach (var (accessor, body, expression) in AccessorsOf(member, model.GetDeclaredSymbol(member)!)) {
      // Each has a name of its own: a target writes a constant index without its type, which would not tell two of one name apart.
      var implemented = this.InterfaceMembers(accessor);
      var wanted = implemented.Count > 0 ? implemented[0].Name : AccessorName(accessor);
      var name = this.KeptName(accessor.ContainingType, wanted, methods.Select(method => method.Name).Concat(this.InheritedAccessors(accessor.ContainingType)));
      if (implemented.Find(signature => signature.Name != name) is { } other)
        throw new UnsupportedException(member, $"an indexer of an interface whose accessor is {other.Name} there and {name} in the class");

      var method = new IrMethod(name, names.Next(name), false) { Visibility = this.VisibilityOf(accessor), Implements = implemented };
      methods.Add(method);
      this._methods[accessor] = method;
      this.Body(owner, () => this.Function(method.Function, false, accessor, member, member.ParameterList.Parameters, Receiver(owner), null, body, expression));
    }
  }

  /// <summary>The names of the accessors of the indexers a class inherits, which are declared before it.</summary>
  private IEnumerable<string> InheritedAccessors(INamedTypeSymbol type) {
    for (var ancestor = type.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
      foreach (var accessor in ancestor.GetMembers().OfType<IMethodSymbol>())
        if (accessor.AssociatedSymbol is IPropertySymbol { IsIndexer: true } && this._methods.TryGetValue(accessor, out var method))
          yield return method.Name;
  }

  /// <summary>The names of the accessors of the indexers of the interfaces an interface extends, which are declared before it.</summary>
  private IEnumerable<string> ExtendedAccessors(INamedTypeSymbol type)
    => type.AllInterfaces.SelectMany(contract => contract.GetMembers().OfType<IMethodSymbol>()).Select(accessor => this._methods.GetValueOrDefault(accessor)?.Name).OfType<string>();

  /// <summary>Names the functions the accessors of the indexers of a struct are.</summary>
  private void NameStructIndexers(TypeDeclarationSyntax type, INamedTypeSymbol symbol) {
    foreach (var accessor in type.Members.OfType<IndexerDeclarationSyntax>().SelectMany(member => AccessorsOf(member, model.GetDeclaredSymbol(member)!)))
      this._qualified[accessor.Symbol] = this.Unused($"{this.TypeName(symbol)}_{AccessorName(accessor.Symbol)}");
  }

  /// <summary>The indexer of the source an element access uses, or <see langword="null"/> for any other expression.</summary>
  private IPropertySymbol? IndexerOf(ExpressionSyntax expression)
    => expression is ElementAccessExpressionSyntax && model.GetSymbolInfo(expression).Symbol is IPropertySymbol { IsIndexer: true, OriginalDefinition.DeclaringSyntaxReferences.IsEmpty: false } indexer ? indexer : null;

  /// <summary><c>x[i]</c> as a call of the getter, or <see langword="null"/> where that is no indexer of the source.</summary>
  private IrExpr? IndexerValue(ExpressionSyntax expression, IrType type) {
    if (this.IndexerOf(expression) is not { } indexer)
      return null;

    var element = (ElementAccessExpressionSyntax)expression;
    var (owner, indices) = this.Indexed(element, indexer.GetMethod!, []);
    return this.AccessorCall(element, indexer.GetMethod!, type, owner, indices);
  }

  /// <summary>What an assignment to <c>x[i]</c> calls, with the object and the indices evaluated once where it is read as well.</summary>
  private (Func<IrExpr> Read, Func<IrExpr, IrStmt> Write)? IndexerTarget(ExpressionSyntax target, List<IrStmt> into, bool alsoRead) {
    if (this.IndexerOf(target) is not { } indexer)
      return null;

    var element = (ElementAccessExpressionSyntax)target;
    var (owner, indices) = this.Indexed(element, indexer.SetMethod!, element.Parent is AssignmentExpressionSyntax assignment ? [assignment] : []);
    if (alsoRead) {
      owner = this.Once(owner, into);
      indices = [.. indices.Select(index => this.Once(index, into))];
    }

    return (() => this.AccessorCall(element, indexer.GetMethod!, this.Map(indexer.Type, element), owner, indices),
      value => new IrExprStmt(this.AccessorCall(element, indexer.SetMethod!, IrType.Void, owner, [.. indices, value])));
  }

  /// <summary>The object or the struct an indexer is used on, and the indices.</summary>
  private (IrExpr Owner, List<IrExpr> Indices) Indexed(ElementAccessExpressionSyntax element, IMethodSymbol accessor, IReadOnlyList<SyntaxNode> behind) {
    var arguments = element.ArgumentList.Arguments;
    if (arguments.FirstOrDefault(argument => argument.NameColon is not null) is { } named)
      throw new UnsupportedException(named, "a named index");

    // The compiler makes these of the length and an indexer or a method named Slice.
    if (arguments.Any(argument => model.GetTypeInfo(argument.Expression).ConvertedType?.ToDisplayString() is "System.Index" or "System.Range"))
      throw new UnsupportedException(element, "an index from the end or a range of an indexer");

    var owner = accessor.ContainingType.IsValueType
      ? this.StructReceiver(element.Expression, element, accessor, [.. arguments, .. behind])
      : this.Value(element.Expression);
    return (owner, [.. arguments.Select(argument => this.Value(argument.Expression))]);
  }

  private IrExpr AccessorCall(ElementAccessExpressionSyntax element, IMethodSymbol accessor, IrType type, IrExpr owner, List<IrExpr> arguments) {
    if (accessor.ContainingType.IsValueType)
      return new IrCall(this.NameOf(accessor), type, [owner, .. arguments]);

    return this.MethodOf(accessor) is { } method
      ? this.Site(new IrMethodCall(type, method, owner, arguments) { Kind = this.CallKind(element, method) }, element)
      : throw new UnsupportedException(element, $"an indexer of {accessor.ContainingType.Name}, which is refused");
  }

}
