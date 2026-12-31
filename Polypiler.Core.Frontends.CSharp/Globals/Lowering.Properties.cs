using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The static properties. One that computes is a function of the module, or a static method of the class it belongs to, and an
/// automatic one is state (#4360). The others are constants (#3034), those of classes that hold objects too (#3896): one whose getter gives a
/// constant, and a <c>ReadOnlySpan&lt;T&gt;</c> over a list of constants or a UTF-8 literal, which the C#
/// compiler keeps as data. Each is a constant of the module, and a table of numbers used as a whole a read-only
/// view of one (#4321). One of other elements, of which there is no view, is an array of the module then, made
/// once and never written.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The span properties of elements that have no view that are used other than by an element, the length or a <c>foreach</c>.</summary>
  private readonly HashSet<ISymbol> _wholeTables = new(SymbolEqualityComparer.Default);

  /// <summary>Finds the static span properties without views whose value is used as a whole: sliced, copied, compared, passed or kept.</summary>
  private void FindWholeTables(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        if (semantics.GetSymbolInfo(name).Symbol is IPropertySymbol { IsStatic: true, Type: INamedTypeSymbol { TypeArguments: [var element] } } property && !HasViews(element) && !IsPartRead(name))
          this._wholeTables.Add(property);
  }

  /// <summary>Whether a name of a table reads an element or the length of it, or enumerates it.</summary>
  private static bool IsPartRead(IdentifierNameSyntax name) {
    ExpressionSyntax table = name.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == name ? qualified : name;
    return table.Parent switch {
      ElementAccessExpressionSyntax element => element.ArgumentList.Arguments[0].Expression is not RangeExpressionSyntax,
      MemberAccessExpressionSyntax member => member.Name.Identifier.Text is "Length" or "IsEmpty",
      ForEachStatementSyntax => true,
      _ => false
    };
  }

  /// <summary>What a static property is in the module.</summary>
  private enum StaticProperty {

    /// <summary>A constant, or a table of constants.</summary>
    Constant,

    /// <summary>A function that computes the value at every read.</summary>
    Computed,

    /// <summary>State: an automatic property whose value is no constant or may change.</summary>
    Automatic,

    /// <summary>One with a setter of its own, which is refused.</summary>
    Written

  }

  private StaticProperty KindOf(BoundModel semantics, PropertyDeclarationSyntax property) {
    var symbol = semantics.GetDeclaredSymbol(property)!;
    var type = symbol.Type;
    if (!this._givenByConstructors.Contains(symbol) && GetterValue(property) is { } value && (semantics.GetConstantValue(value) is { HasValue: true, Value: not null } && !IsNullableValue(type) || IsConstantView(semantics, type, value)))
      return StaticProperty.Constant;

    return property.AccessorList?.Accessors switch {
      null or [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration } and ({ Body: not null } or { ExpressionBody: not null })] => StaticProperty.Computed,
      { } accessors when accessors.All(accessor => accessor is { Body: null, ExpressionBody: null }) => StaticProperty.Automatic,
      _ => StaticProperty.Written
    };
  }

  /// <summary>Whether a property gives a read-only view of data the compiler keeps: a UTF-8 literal, or a list of constants other than texts.</summary>
  private static bool IsConstantView(BoundModel semantics, ITypeSymbol type, ExpressionSyntax value)
    => type is INamedTypeSymbol { TypeArguments: [{ SpecialType: not SpecialType.System_String }] } view && ViewKind(view) == IrTypeKind.ReadOnlySpan
      && (Utf8(value) is not null || Listed(value) is { } elements && elements.All(element => semantics.GetConstantValue(element).HasValue));

  /// <summary>Takes note of the static properties of the static classes that a function computes, before anything that reads one is lowered.</summary>
  private void FindStaticGetters(IEnumerable<(string Path, BoundModel Model, ClassDeclarationSyntax Type)> classes) {
    foreach (var (_, semantics, type) in classes)
      this._getters.UnionWith(type.Members.OfType<PropertyDeclarationSyntax>().Where(property => this.KindOf(semantics, property) == StaticProperty.Computed)
        .Select(property => semantics.GetDeclaredSymbol(property)!));
  }

  /// <summary>Refuses the modifiers and attributes no static property has in the module.</summary>
  private static void RefuseModifiers(PropertyDeclarationSyntax property, params SyntaxKind[] others) {
    foreach (var modifier in property.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.UnsafeKeyword) && !others.Contains(modifier.Kind()))
        throw new UnsupportedException(property, $"the modifier {modifier.Text} on a property");

    if (property.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on a property");
  }

  /// <summary>The body of a getter: its statements, or its expression.</summary>
  private static (BlockSyntax? Block, ExpressionSyntax? Expression) GetterBody(PropertyDeclarationSyntax property) {
    var getter = property.AccessorList?.Accessors[0];
    return (getter?.Body, (property.ExpressionBody ?? getter?.ExpressionBody)?.Expression);
  }

  /// <summary>The function a static property of a static class is, under its name.</summary>
  private IrFunction StaticGetter(PropertyDeclarationSyntax property) {
    RefuseModifiers(property);
    var symbol = model.GetDeclaredSymbol(property)!;
    var (block, expression) = GetterBody(property);
    var isPublic = symbol.DeclaredAccessibility == Accessibility.Public && (!this._qualified.ContainsKey(symbol) || this.IsShown(symbol.ContainingType));
    return this.Function(this.BaseName(symbol), isPublic, symbol.GetMethod!, property, [], null, null, block, expression);
  }

  /// <summary>The static methods the static properties of the classes that hold objects are.</summary>
  private readonly Dictionary<ISymbol, IrMethod> _staticGetters = new(SymbolEqualityComparer.Default);

  /// <summary>A static property of a class that holds objects as what it is: a static method, a static field or a constant of the module.</summary>
  private void ClassProperty(PropertyDeclarationSyntax property, IrClassType owner, List<IrMethod> methods, List<ISymbol> statics, MemberNames names) {
    if (owner.Origin is not null)
      throw new UnsupportedException(property, "a static property of a generic class");

    var symbol = model.GetDeclaredSymbol(property)!;
    switch (this.KindOf(model, property)) {
      case StaticProperty.Computed:
        this.NotHiding(symbol, property);
        RefuseModifiers(property, SyntaxKind.ProtectedKeyword);
        var method = new IrMethod(symbol.Name, names.Next(symbol.Name), true) { Visibility = this.VisibilityOf(symbol) };
        methods.Add(method);
        this._staticGetters[symbol] = method;
        this._getters.Add(symbol);
        var (block, expression) = GetterBody(property);
        this.Body(owner, () => this.Function(method.Function, false, symbol.GetMethod!, property, [], null, null, block, expression));
        break;
      case StaticProperty.Automatic:
        this.NotHiding(symbol, property);
        RefuseModifiers(property, SyntaxKind.ProtectedKeyword);
        this._staticOwners[symbol] = owner;
        this.AutomaticProperty(property, symbol, this.ClassFieldType(symbol.Type, property.Type), true);
        statics.Add(symbol);
        break;
      default:
        this.ClassConstant(property, owner);
        break;
    }
  }

  /// <summary>Takes note of an automatic static property, which is a static field with another way to write it.</summary>
  private void AutomaticProperty(PropertyDeclarationSyntax property, IPropertySymbol symbol, IrType type, bool owned) {
    if (property.Initializer is null && symbol.SetMethod is null && !this._givenByConstructors.Contains(symbol))
      throw new UnsupportedException(property, "a static property without a setter or a value");

    this.State(property, property.Initializer?.Value, symbol, type, symbol.SetMethod is null, owned);
  }

  /// <summary>A read of a static property that computes or of a named constant of a struct, or <see langword="null"/> for any other expression.</summary>
  private IrExpr? StaticGetterCall(ExpressionSyntax expression, IrType type) {
    if (expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax) || model.GetSymbolInfo(expression).Symbol is not { IsStatic: true } member)
      return null;

    return this._staticGetters.TryGetValue(member, out var method) ? this.Site(new IrMethodCall(type, method, null, []) { Kind = IrMethodCallKind.Direct }, expression)
      : this._getters.Contains(member) || this._structConstants.ContainsKey(member) ? new IrCall(this.BaseName(member), type, [])
      : null;
  }

  /// <summary>Takes note of a static property that is a constant or state.</summary>
  private void ConstantProperty(PropertyDeclarationSyntax property) {
    RefuseModifiers(property);
    var symbol = model.GetDeclaredSymbol(property)!;
    switch (this.KindOf(model, property)) {
      case StaticProperty.Written:
        throw new UnsupportedException(property, "a static property with a setter of its own");
      case StaticProperty.Automatic:
        this.AutomaticProperty(property, symbol, this.Map(symbol.Type, property.Type), false);
        return;
    }

    var value = GetterValue(property)!;
    var name = this.BaseName(symbol);
    if (model.GetConstantValue(value).HasValue) {
      var type = this.Map(symbol.Type, property.Type);
      var constant = this.Value(value);
      this._constants[symbol] = constant is IrStrConst text ? IrModuleConst.OfStrings(name, type, [text.Value]) : new IrModuleConst(name, type, [((IrConst)constant).Value]);
      return;
    }

    var array = IrType.Array(this.ViewType(symbol.Type, property.Type)!.Element!);
    var elements = this.Table(array, value);
    if (!this._wholeTables.Contains(symbol)) {
      this._constants[symbol] = new IrModuleConst(name, array, [.. elements.Select(element => element.Value)]);
      return;
    }

    var global = new IrGlobal(name, array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, elements)) { Mutability = IrGlobalMutability.ReadOnly };
    this._stateFields.Add(symbol);
    this._globals[symbol] = global;
    this._initialized.Add((global, path, value));
  }

  /// <summary>The static properties of the classes that hold objects (#3896), with where they are declared.</summary>
  private readonly List<(string Path, BoundModel Model, PropertyDeclarationSyntax Property)> _classConstants = [];

  /// <summary>Names a static property of a class, <c>Coder_Steps</c>, which is a constant of the module as one of a static class is.</summary>
  private void ClassConstant(PropertyDeclarationSyntax property, IrClassType owner) {
    this._qualified[model.GetDeclaredSymbol(property)!] = this.Unused($"{owner.Name}_{property.Identifier.ValueText}");
    this._classConstants.Add((path, model, property));
  }

  /// <summary>Takes note of the static properties of the classes, once it is known which tables are used as a whole.</summary>
  private void ClassConstants() {
    foreach (var (file, semantics, property) in this._classConstants) {
      (path, model) = (file, semantics);
      try {
        this.ConstantProperty(property);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }
  }

  /// <summary>The expression a property without a setter gives: its body, the one value its getter returns, or its initializer.</summary>
  private static ExpressionSyntax? GetterValue(PropertyDeclarationSyntax property) => property switch {
    { ExpressionBody: { } arrow } => arrow.Expression,
    { AccessorList.Accessors: [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration } getter] } => getter switch {
      { ExpressionBody: { } arrow } => arrow.Expression,
      { Body.Statements: [ReturnStatementSyntax returned] } => returned.Expression,
      { Body: null } => property.Initializer?.Value,
      _ => null
    },
    _ => null
  };

  /// <summary>The elements of a table: the bytes of a UTF-8 literal, or a list of constants.</summary>
  private IrConst[] Table(IrType array, ExpressionSyntax value)
    => [.. (Utf8(value) is { } bytes ? BytesOf(array, bytes) : this.ArrayOf(array, value)).Arguments.Cast<IrConst>()];

}
