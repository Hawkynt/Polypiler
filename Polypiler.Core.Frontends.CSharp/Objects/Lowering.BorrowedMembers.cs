using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Members of a base class that implement an interface only a derived class names, <c>class B : A, I { }</c>
/// (#3657). A method of the IR implements the interfaces of its own class alone, so the member of the base class is
/// virtual, and the class that names the interface overrides it: a method by a call of it, <c>base.M(…)</c>, an
/// accessor by the same code, since not every target can call the accessor of a base class.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The methods and accessors a class further down implements an interface with, both accessors of a property together.</summary>
  private readonly HashSet<IMethodSymbol> _lent = new(SymbolEqualityComparer.Default);

  /// <summary>Where the methods among them are declared, which their overrides take the parameters from.</summary>
  private readonly Dictionary<IMethodSymbol, (string Path, BoundModel Model, MethodDeclarationSyntax Node)> _lentMethods = new(SymbolEqualityComparer.Default);

  /// <summary>The code of the written accessors among them.</summary>
  private readonly Dictionary<IMethodSymbol, (string Path, BoundModel Model, SyntaxNode Node, BlockSyntax? Block, ExpressionSyntax? Expression)> _lentAccessors = new(SymbolEqualityComparer.Default);

  /// <summary>
  /// The members of interfaces a class names, no base class of it does, and a base class implements, each with its
  /// implementation. An abstract one is left out: the class that overrides it implements the interface itself.
  /// </summary>
  private IEnumerable<(IMethodSymbol Member, IMethodSymbol Implementation)> Borrowed(INamedTypeSymbol type)
    => type.AllInterfaces.Where(contract => this._interfaces.ContainsKey(contract) && !type.BaseType!.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default))
      .SelectMany(contract => contract.GetMembers().OfType<IMethodSymbol>())
      .Select(member => (member, type.FindImplementationForInterfaceMember(member) as IMethodSymbol))
      .Where(pair => pair.Item2 is { IsAbstract: false } made && !SymbolEqualityComparer.Default.Equals(made.ContainingType, type))
      .Select(pair => (pair.member, pair.Item2!));

  /// <summary>Notes what a class borrows from its base classes, before any of them is given its members.</summary>
  private void FindLent(INamedTypeSymbol type) {
    foreach (var (_, implementation) in this.Borrowed(type)) {
      this._lent.UnionWith(AccessorsWith(implementation));
      if (implementation.AssociatedSymbol is not { DeclaringSyntaxReferences: [var declaration] } property)
        continue;

      // The class reads the field of an automatic property, and what the code of any other names, as its own class does.
      this.Share(property);
      foreach (var member in Named(declaration.GetSyntax()).Where(member => member is not ITypeSymbol && member.DeclaredAccessibility == Accessibility.Private))
        this.Share(member);
    }
  }

  /// <summary>What the names in a property stand for.</summary>
  private IEnumerable<ISymbol> Named(SyntaxNode property) {
    var semantics = model.Compilation.GetSemanticModel(property.SyntaxTree);
    return property.DescendantNodes().OfType<SimpleNameSyntax>().Select(name => semantics.GetSymbolInfo(name).Symbol).OfType<ISymbol>();
  }

  /// <summary>Whether the code of a property means something else in a derived class, or cannot stand there.</summary>
  private bool IsBoundToItsClass(SyntaxNode property)
    => property.DescendantNodes().Any(node => node is BaseExpressionSyntax) || this.Named(property).Any(named => named is INamedTypeSymbol { DeclaredAccessibility: Accessibility.Private });

  /// <summary>A method alone, or both accessors of the property an accessor belongs to: a target that overrides one would lose the other.</summary>
  private static IEnumerable<IMethodSymbol> AccessorsWith(IMethodSymbol method)
    => method.AssociatedSymbol is IPropertySymbol property ? new[] { property.GetMethod, property.SetMethod }.OfType<IMethodSymbol>() : [method];

  /// <summary>How calls reach a member that is neither virtual nor an override in the source.</summary>
  private IrDispatch DispatchOf(IMethodSymbol method) => this._lent.Contains(method) ? IrDispatch.Virtual : IrDispatch.Instance;

  /// <summary>Whether a method is virtual for a class that borrows it alone: every override of it is a call of it, whatever the object is made of so far.</summary>
  private bool IsLentSlot(IrMethod method)
    => this._lent.Any(symbol => symbol is { IsVirtual: false, IsOverride: false } && ReferenceEquals(this._methods.GetValueOrDefault(symbol), method));

  /// <summary>Gives a class the overrides of what it borrows.</summary>
  private void BorrowedMembers(INamedTypeSymbol type, TypeDeclarationSyntax node, IrClassType declared, List<IrMethod> methods, List<IrProperty> properties, MemberNames names) {
    foreach (var borrowed in this.Borrowed(type).GroupBy(pair => pair.Implementation.AssociatedSymbol ?? pair.Implementation, pair => pair, SymbolEqualityComparer.Default)) {
      var first = borrowed.First();
      var name = $"{first.Member.ContainingType.Name}.{(first.Member.AssociatedSymbol ?? first.Member).Name}";
      if (first.Implementation.IsSealed)
        throw new UnsupportedException(node, $"a sealed override of a base class that implements {name}");

      if (borrowed.Key is IPropertySymbol { IsIndexer: true })
        throw new UnsupportedException(node, $"an indexer of a base class that implements one of {first.Member.ContainingType.Name}");

      if (borrowed.Key is IPropertySymbol { DeclaringSyntaxReferences: [var declaration] } && this.IsBoundToItsClass(declaration.GetSyntax()))
        throw new UnsupportedException(node, $"a property of a base class that implements {name} with 'base' or a private type");

      var overrides = new Dictionary<IrMethodKind, IrMethod>();
      foreach (var symbol in AccessorsWith(first.Implementation)) {
        // The setter only its class calls is no accessor, see ContractedProperty.
        if (!this._methods.TryGetValue(symbol, out var replaced)) {
          if (symbol.DeclaredAccessibility == Accessibility.Private)
            continue;

          throw new UnsupportedException(node, $"a member of {symbol.ContainingType.Name} that implements {name}");
        }

        var method = replaced with {
          Function = names.Next(replaced.Kind switch { IrMethodKind.Getter => "get_", IrMethodKind.Setter => "set_", _ => "" } + replaced.Name),
          Visibility = IrVisibility.Public,
          Dispatch = IrDispatch.Override,
          Overrides = replaced,
          Implements = [.. borrowed.Where(pair => SymbolEqualityComparer.Default.Equals(pair.Implementation, symbol)).Select(pair => this._methods.GetValueOrDefault(pair.Member)).OfType<IrMethod>()]
        };
        methods.Add(method);
        overrides[method.Kind] = method;
        if (this._lentMethods.TryGetValue(symbol, out var source))
          this._bodies.Add((source.Path, source.Model, declared, () => this.CallOfBase(method, symbol, source.Node, declared)));
        else if (this._lentAccessors.TryGetValue(symbol, out var written))
          this._bodies.Add((written.Path, written.Model, declared, () => this.Function(method.Function, false, symbol, written.Node, [], Receiver(declared), null, written.Block, written.Expression)));
        else
          this.Body(declared, () => FieldAccessor(method, this._fields[symbol.AssociatedSymbol!], declared));
      }

      if (borrowed.Key is IPropertySymbol property)
        properties.Add(new IrProperty(property.Name, this._properties[property].Type) {
          Getter = overrides.GetValueOrDefault(IrMethodKind.Getter), Setter = overrides.GetValueOrDefault(IrMethodKind.Setter)
        });
    }
  }

  /// <summary><c>override T M(…) => base.M(…)</c>, with the parameters of the method of the base class.</summary>
  private IrFunction CallOfBase(IrMethod method, IMethodSymbol symbol, MethodDeclarationSyntax node, IrClassType owner)
    => this.Function(method.Function, false, symbol, node, node.ParameterList.Parameters, Receiver(owner), () => {
      var type = this.Map(symbol.ReturnType, node.ReturnType);
      if (type.IsLazySequence)
        throw new UnsupportedException(node, "an iterator of a base class that implements a member of an interface");

      var call = new IrMethodCall(type, method.Overrides!, new IrLocalRef(this._receiver!), [.. symbol.Parameters.Select(parameter => new IrLocalRef(this._variables[parameter]))]) { Kind = IrMethodCallKind.Base };
      return [type == IrType.Void ? new IrExprStmt(call) : new IrReturn(call)];
    }, null, null);

}
