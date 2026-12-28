using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Primary constructors of classes, <c>class State(byte[] data, int size)</c> (#3136): a constructor with
/// these parameters that runs the initializers. A parameter a member uses is kept in a private field, which
/// is given its value first; one only the initializers and the arguments of the base class use is not.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Declares the primary constructor of a class and the fields of the parameters its members use.</summary>
  private void PrimaryConstructor(TypeDeclarationSyntax type, ParameterListSyntax list, IrClassType declared, List<IrField> fields,
      List<(IrField Field, ExpressionSyntax Value)> initializers, List<IrConstructor> constructors, MemberNames names) {
    var symbol = model.GetDeclaredSymbol(type)!;
    var primary = symbol.InstanceConstructors.First(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == type));
    var creator = new IrConstructor(names.Next("ctor")) { Visibility = this.VisibilityOf(primary) };
    constructors.Add(creator);
    this._creators[primary] = creator;

    var uses = this.ParameterUses(symbol, primary);
    var kept = new List<(IrField Field, IParameterSymbol Parameter)>();
    foreach (var parameter in primary.Parameters) {
      var (early, late) = (uses[parameter].Where(IsInitializing).ToList(), uses[parameter].Where(use => !IsInitializing(use)).ToList());
      // C# runs the initializers before the arguments of the base class, the IR after them.
      if (early.FirstOrDefault(this.IsWriteOfParameter) is { } write)
        throw new UnsupportedException(write, "a parameter of a primary constructor written in an initializer");

      if (late.Count == 0)
        continue;

      var isWritten = late.Any(this.IsWriteOfParameter);
      if (isWritten && early.FirstOrDefault(use => use.Ancestors().Any(outer => outer is AnonymousFunctionExpressionSyntax or QueryExpressionSyntax)) is { } captured)
        throw new UnsupportedException(captured, "a lambda in an initializer over a parameter of a primary constructor that a member writes");

      var name = this.KeptName(symbol, parameter.Name, [.. fields.Select(field => field.Name), .. primary.Parameters.Where(other => other.Ordinal != parameter.Ordinal).Select(other => other.Name)]);
      var field = new IrField(name, this.ClassFieldType(parameter.Type, list.Parameters[parameter.Ordinal]), !isWritten) { Visibility = IrVisibility.Private };
      this._fields[parameter] = field;
      fields.Add(field);
      kept.Add((field, parameter));
    }

    var @base = type.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault();
    this.Body(declared, () => this.Function(creator.Function, false, primary, type, list.Parameters, Receiver(declared), () => [
      .. this.BaseCall(symbol, @base, @base?.ArgumentList, type),
      .. kept.Select(entry => new IrFieldStore(new IrLocalRef(this._receiver!), entry.Field, new IrLocalRef(this._variables[entry.Parameter]))),
      .. this.Initializers(initializers, declared)
    ], null, null));
  }

  /// <summary>The names in a class that are parameters of its primary constructor, but for those <c>nameof</c> only names.</summary>
  private ILookup<ISymbol, IdentifierNameSyntax> ParameterUses(INamedTypeSymbol type, IMethodSymbol primary) {
    var names = primary.Parameters.Select(parameter => parameter.Name).ToHashSet();
    return PartsOf(type).SelectMany(part => part.DescendantNodes()).OfType<IdentifierNameSyntax>()
      .Where(name => names.Contains(name.Identifier.ValueText) && !name.Ancestors().OfType<InvocationExpressionSyntax>().Any(call => model.GetConstantValue(call).HasValue))
      .Select(name => (Name: name, model.GetSymbolInfo(name).Symbol))
      .Where(use => use.Symbol is IParameterSymbol { ContainingSymbol: var owner } && SymbolEqualityComparer.Default.Equals(owner, primary))
      .ToLookup(use => use.Symbol!, use => use.Name, SymbolEqualityComparer.Default);
  }

  /// <summary>Whether the constructor itself evaluates a name: in the initializer of a field or a property, or in an argument of the base class.</summary>
  private static bool IsInitializing(IdentifierNameSyntax use)
    => use.Ancestors().First(outer => outer is MemberDeclarationSyntax or PrimaryConstructorBaseTypeSyntax or EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax })
      is FieldDeclarationSyntax or PrimaryConstructorBaseTypeSyntax or EqualsValueClauseSyntax;

  /// <summary>Whether a name may be written where it stands, itself or a field of the struct it is.</summary>
  private bool IsWriteOfParameter(IdentifierNameSyntax use) {
    ExpressionSyntax place = use;
    while (place.Parent is ParenthesizedExpressionSyntax || place.Parent is MemberAccessExpressionSyntax && model.GetTypeInfo(place).Type!.IsValueType)
      place = (ExpressionSyntax)place.Parent;

    return place.Parent is PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression }
        or ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword }
      || place.Ancestors().OfType<AssignmentExpressionSyntax>().Any(assignment => assignment.Left == place || assignment.Left is TupleExpressionSyntax targets && targets.Span.Contains(place.Span));
  }

  /// <summary>
  /// The name of the field a parameter is kept in: its own, or with the first number from 2 on that no other
  /// field or parameter and no member of a base class or a derived class of the file has.
  /// </summary>
  private string KeptName(INamedTypeSymbol owner, string parameter, IEnumerable<string> others) {
    var taken = others.Concat(owner.GetMembers().Select(member => member.Name)).ToHashSet();
    for (var ancestor = owner.BaseType; this.ClassOf(ancestor) is { } @base; ancestor = ancestor!.BaseType)
      taken.UnionWith(@base.Fields.Select(field => field.Name).Concat(ancestor!.GetMembers().Select(member => member.Name)));

    foreach (var other in this._classes.Keys)
      for (var ancestor = other.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
        if (SymbolEqualityComparer.Default.Equals(ancestor, owner))
          taken.UnionWith(other.GetMembers().Select(member => member.Name));

    var name = parameter;
    for (var number = 2; taken.Contains(name); ++number)
      name = $"{parameter}{number}";

    return name;
  }

  /// <summary>
  /// Whether a value is made of constants and parameters alone and evaluating it cannot trap: it is the
  /// same whether the constructor of the base class ran before or not.
  /// </summary>
  private bool IsParameterOnly(IrExpr value) => IrTree.Nodes(value).All(node => node switch {
    IrConst or IrStrConst or IrNull or IrUnary or IrConditional => true,
    IrLocalRef variable => !this._locals.Contains(variable.Local),
    IrBinary binary => binary.Op is not (IrBinaryOp.Divide or IrBinaryOp.Remainder or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked),
    IrConvert conversion => conversion.Contract == IrConversion.Wrap,
    _ => false
  });

  /// <summary>
  /// The instance field or property an expression names, a parameter of a primary constructor the object
  /// keeps among them, or <see langword="null"/>. The constructor itself reads the parameter.
  /// </summary>
  private ISymbol? InstanceMember(ExpressionSyntax expression) => model.GetSymbolInfo(expression).Symbol switch {
    (IFieldSymbol or IPropertySymbol) and { IsStatic: false } member => member,
    IParameterSymbol parameter when this._fields.ContainsKey(parameter) && !this._variables.ContainsKey(parameter) => parameter,
    _ => null
  };

}
