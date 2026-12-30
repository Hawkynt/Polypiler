using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Lookups in a dictionary that are no whole condition of an <c>if</c>: <c>TryGetValue</c> inside an expression and as a
/// statement (#4533), <c>GetValueOrDefault</c> (#4534). The value is looked up once and bound to the <c>out</c> variable
/// where the call stands. Of a value type the variable is optional: a read of it is the value it holds where the key was
/// found, and that or the default value anywhere else.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The call that gave each optional <c>out</c> variable its value.</summary>
  private readonly Dictionary<IrLocal, ExpressionSyntax> _lookups = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a call is <c>d.TryGetValue(k, out …)</c> of a dictionary, with its parts.</summary>
  private bool IsLookup(InvocationExpressionSyntax invocation, out ExpressionSyntax dictionary, out ExpressionSyntax key, out ExpressionSyntax output, out IrType map) {
    (dictionary, key, output, map) = (invocation, invocation, invocation, IrType.Void);
    if (invocation is not { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "TryGetValue" } member, ArgumentList.Arguments: [{ NameColon: null } first, { RefKindKeyword.RawKind: (int)SyntaxKind.OutKeyword } second] }
        || this.CollectionOf(member.Expression) is not { Kind: IrTypeKind.Map } owner)
      return false;

    (dictionary, key, output, map) = (member.Expression, first.Expression, second.Expression, owner);
    return true;
  }

  /// <summary><c>d.TryGetValue(k, out var v)</c> as a truth value, or <see langword="null"/> for any other call.</summary>
  private IrExpr? LookupValue(InvocationExpressionSyntax invocation) {
    if (!this.IsLookup(invocation, out var dictionary, out var key, out var output, out var map))
      return null;

    var value = map.Element!;
    if (this.IsUnread(output))
      return CollectionOp(IrCollectionOp.MapContainsKey, map, this.Read(dictionary), this.Value(key));

    var declared = output is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation } ? designation : null;
    if (value.IsOptionalValue) {
      if (declared is null || this.UsesOf(model.GetDeclaredSymbol(declared)!, declared).Any(use => IsWrittenPlace(use)))
        throw new UnsupportedException(output, "an out argument of TryGetValue inside an expression that is not declared there or is written again");

      this.RefuseKeptInLoop(declared, "a variable of a lookup in a loop");
      var found = CollectionOp(IrCollectionOp.MapTryGet, map, this.Read(dictionary), this.Value(key));
      var held = this.NamedLocal(declared, found.Type);
      this._lookups[held] = invocation;
      return Not(new IrIsNone(new IrBind(held, found)));
    }

    if (declared is not null)
      this.RefuseKeptInLoop(declared, "a variable of a lookup in a loop");

    var (first, second, collection, lookup) = this.ReadTwice(dictionary, key);
    var variable = declared is null ? this.LookupTarget(output, value) : this.NamedLocal(declared, value);
    var isReadMissing = this.UsesOf(this.SymbolOf(output), output).Any(use => !this.IsFoundAt(invocation, use));
    if (isReadMissing && this.IsNulled(value))
      throw this.NullOfMissing(value, output);

    // An object is null where the key is missing; anything else is only looked up where it is not.
    IrExpr read = !value.IsObject ? CollectionOp(IrCollectionOp.MapGet, map, collection, lookup)
      : isReadMissing ? OrNull(map, first, second, collection, lookup)
      : CollectionOp(IrCollectionOp.MapTryGet, map, first, second);
    var bound = new IrBind(variable, read);
    IrExpr isThere = value.IsNullable
      ? Not(new IrIsNull(bound))
      : new IrBinary(IrBinaryOp.GreaterOrEqual, CollectionOp(value.Kind == IrTypeKind.Map ? IrCollectionOp.MapCount : IrCollectionOp.SetCount, value, bound), Zero(IrType.I32));
    if (value.IsNullable && this.MayHoldNull(dictionary))
      isThere = new IrBinary(IrBinaryOp.LogicalOr, isThere, CollectionOp(IrCollectionOp.MapContainsKey, map, collection, lookup));

    return value.IsObject ? isThere : new IrBinary(IrBinaryOp.LogicalAnd, CollectionOp(IrCollectionOp.MapContainsKey, map, first, second), isThere);
  }

  /// <summary><c>d.TryGetValue(k, out var v);</c> as a statement; <see langword="false"/> for any other call and for one nothing reads the variable of.</summary>
  private bool LookupStatement(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (!this.IsLookup(invocation, out var dictionary, out var key, out var output, out var map) || this.IsUnread(output))
      return false;

    var value = map.Element!;
    if (this.IsNulled(value))
      throw this.NullOfMissing(value, output);

    IrExpr given = value.IsObject ? this.ObjectOrNull(map, dictionary, key)
      : new IrCoalesce(CollectionOp(IrCollectionOp.MapTryGet, map, this.Read(dictionary), this.Value(key)), this.Defaulted(value, output));
    if (output is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation }) {
      var variable = this.Local(designation.Identifier.ValueText, value);
      this._variables[model.GetDeclaredSymbol(designation)!] = variable;
      into.Add(new IrDeclare(variable, given));
    } else
      into.Add(new IrAssign(this.LookupTarget(output, value), given));

    return true;
  }

  /// <summary><c>d.GetValueOrDefault(k)</c> and <c>d.GetValueOrDefault(k, v)</c>, or <see langword="null"/> for any other member of a dictionary.</summary>
  private IrExpr? DefaultedLookup(InvocationExpressionSyntax invocation, MemberAccessExpressionSyntax member, IrType map) {
    var value = map.Element!;
    if (map.Kind != IrTypeKind.Map || member.Name.Identifier.Text != "GetValueOrDefault"
        || invocation.ArgumentList.Arguments is not [{ NameColon: null, Expression: var key }, ..] arguments)
      return null;

    var stated = arguments.Count == 2 ? arguments[1].Expression : null;
    if (value.IsOptionalValue) {
      var found = CollectionOp(IrCollectionOp.MapTryGet, map, this.Read(member.Expression), this.Value(key));
      return new IrCoalesce(found, stated is null ? this.Defaulted(value, invocation) : this.StillDefault(stated));
    }

    if (stated is not null) {
      var (first, second, collection, lookup) = this.ReadTwice(member.Expression, key);
      return new IrConditional(CollectionOp(IrCollectionOp.MapContainsKey, map, first, second), CollectionOp(IrCollectionOp.MapGet, map, collection, lookup), this.StillDefault(stated));
    }

    if (value.IsObject && !this.IsHeldValue(value))
      return this.ObjectOrNull(map, member.Expression, key);

    throw new UnsupportedException(invocation, $"GetValueOrDefault of {this.NulledKind(value)}, which .NET sets to null where the key is missing");
  }

  /// <summary><c>d.GetValueOrDefault(k) ?? v</c> of an array, a string or a list: the value of the key where there is one, else <c>v</c>; <see langword="null"/> for any other operand of <c>??</c>.</summary>
  private IrExpr? LookupOr(BinaryExpressionSyntax coalesce) {
    if (Bare(coalesce.Left) is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "GetValueOrDefault" } member, ArgumentList.Arguments: [{ Expression: var key }] }
        || this.CollectionOf(member.Expression) is not { Kind: IrTypeKind.Map, Element: { IsNullable: true, IsObject: false } value } map)
      return null;

    var (first, second, collection, lookup) = this.ReadTwice(member.Expression, key);
    var isFound = CollectionOp(IrCollectionOp.MapContainsKey, map, first, second);
    var read = CollectionOp(IrCollectionOp.MapGet, map, collection, lookup);
    if (!this.MayHoldNull(member.Expression))
      return new IrConditional(isFound, read, this.Value(coalesce.Right));

    var (tested, again) = this.Kept(read);
    return new IrConditional(new IrBinary(IrBinaryOp.LogicalAnd, isFound, Not(new IrIsNull(tested))), again, this.Value(coalesce.Right));
  }

  /// <summary>The object of a key, or a <c>null</c> of its own: what a lookup gives for a missing key need not be one in every language.</summary>
  private static IrConditional OrNull(IrType map, IrExpr dictionary, IrExpr key, IrExpr dictionaryAgain, IrExpr keyAgain)
    => new(CollectionOp(IrCollectionOp.MapContainsKey, map, dictionary, key), CollectionOp(IrCollectionOp.MapGet, map, dictionaryAgain, keyAgain), new IrNull(map.Element!));

  private IrConditional ObjectOrNull(IrType map, ExpressionSyntax dictionary, ExpressionSyntax key) {
    var (first, second, collection, lookup) = this.ReadTwice(dictionary, key);
    return OrNull(map, first, second, collection, lookup);
  }

  /// <summary>The value of a default the lookup in front of it may leave unevaluated.</summary>
  private IrExpr StillDefault(ExpressionSyntax stated)
    => this.Value(stated) is var value && IsMereRead(value) ? value : throw new UnsupportedException(stated, "GetValueOrDefault with a default value that may do something or trap");

  /// <summary>A dictionary and a key, evaluated once, and what is read from both after that.</summary>
  private (IrExpr Dictionary, IrExpr Key, IrExpr DictionaryAgain, IrExpr KeyAgain) ReadTwice(ExpressionSyntax dictionary, ExpressionSyntax key) {
    var map = this.Read(dictionary);
    var (first, again) = this.IsStill(dictionary, this.EffectsOf(key)) ? (map, map) : this.Bound(map);
    var value = this.Value(key);
    var (second, lookup) = this.IsStill(key, this.EffectsOf(key)) ? (value, value) : this.Bound(value);
    return (first, second, again, lookup);
  }

  /// <summary>Whether the values of a dictionary may be <c>null</c>, as its type states them or leaves open.</summary>
  private bool MayHoldNull(ExpressionSyntax dictionary)
    => model.GetTypeInfo(dictionary).Type is not INamedTypeSymbol { TypeArgumentNullableAnnotations: [_, NullableAnnotation.NotAnnotated] };

  /// <summary>Whether .NET sets a value of a type to a <c>null</c> for a missing key that nothing here could read.</summary>
  private bool IsNulled(IrType value) => value.IsString || value.IsArray || value.IsCollection || this.IsHeldValue(value);

  private string NulledKind(IrType value) => value.IsString ? "a string" : value.IsArray ? "an array" : value.IsObject ? $"a {this.HeldKind(value)} with a text or a collection" : "a collection";

  private UnsupportedException NullOfMissing(IrType value, SyntaxNode output) => new(output, $"TryGetValue of {this.NulledKind(value)} that is read where the key is missing, which .NET sets to null");

  /// <summary>The variable an <c>out</c> argument names.</summary>
  private IrLocal LookupTarget(ExpressionSyntax output, IrType value)
    => this.VariableOf(output) is { IsReference: false } variable && variable.Type == value ? variable
      : throw new UnsupportedException(output, "an out argument of TryGetValue other than a variable of the value type");

  private ISymbol SymbolOf(ExpressionSyntax output)
    => output is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation } ? model.GetDeclaredSymbol(designation)! : model.GetSymbolInfo(output).Symbol!;

  /// <summary>Whether an <c>out</c> argument is a discard, or declares a variable nothing names.</summary>
  private bool IsUnread(ExpressionSyntax output) => output switch {
    DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation } => !this.UsesOf(model.GetDeclaredSymbol(designation)!, output).Any(),
    DeclarationExpressionSyntax => true,
    _ => model.GetSymbolInfo(output).Symbol is IDiscardSymbol
  };

  /// <summary>Where the member around a node names a variable, but for the node itself.</summary>
  private IEnumerable<IdentifierNameSyntax> UsesOf(ISymbol variable, SyntaxNode output)
    => output.FirstAncestorOrSelf<MemberDeclarationSyntax>()!.DescendantNodes().OfType<IdentifierNameSyntax>()
      .Where(name => name != output && name.Identifier.ValueText == variable.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, variable));

  /// <summary>Whether a name, or a field of the struct it names, is written or handed out by reference.</summary>
  private static bool IsWrittenPlace(ExpressionSyntax place) {
    while (place.Parent is MemberAccessExpressionSyntax member && member.Expression == place || place.Parent is ParenthesizedExpressionSyntax)
      place = (ExpressionSyntax)place.Parent;

    return place.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax { Parent: AssignmentExpressionSyntax assignment } targets } && assignment.Left == targets
      || WrittenBy(place) == place || place.Parent is ExpressionSyntax around && WrittenBy(around) == place;
  }

  /// <summary>
  /// Whether the key of a lookup was found wherever a read is evaluated, as the operators, the conditions and the
  /// statements that leave between the two tell. <see langword="false"/> where that is not certain.
  /// </summary>
  private bool IsFoundAt(ExpressionSyntax lookup, SyntaxNode read) {
    if (lookup.Contains(read))
      return false;

    // What the truth value of the expression, true or false, tells of the key; and whether it was found behind the statement.
    var (whenTrue, whenFalse, isBehind) = (true, false, false);
    for (SyntaxNode child = lookup; child.Parent is { } parent; child = parent) {
      var isRead = parent.Contains(read);
      switch (parent) {
        case ParenthesizedExpressionSyntax:
          break;
        case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression }:
          (whenTrue, whenFalse) = (whenFalse, whenTrue);
          break;
        case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both:
          if (isRead)
            return child == both.Left && whenTrue;

          whenFalse = false;
          break;
        case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } either:
          if (isRead)
            return child == either.Left && whenFalse;

          whenTrue = false;
          break;
        case ConditionalExpressionSyntax choice when child == choice.Condition && isRead:
          return choice.WhenTrue.Contains(read) ? whenTrue : whenFalse;
        case IfStatementSyntax conditional when child == conditional.Condition:
          if (isRead)
            return conditional.Statement.Contains(read) ? whenTrue : whenFalse;

          isBehind = whenFalse && this.Leaves(conditional.Statement) || whenTrue && conditional.Else is { } other && this.Leaves(other.Statement);
          (whenTrue, whenFalse) = (false, false);
          break;
        case WhileStatementSyntax or ForStatementSyntax when isRead:
          return whenTrue;
        default:
          if (isRead)
            return isBehind && parent is BlockSyntax && read.SpanStart > child.SpanStart;

          (whenTrue, whenFalse, isBehind) = (false, false, false);
          break;
      }
    }

    return false;
  }

  /// <summary>The operands of <c>a &amp;&amp; b &amp;&amp; c</c>, in their order, or the condition itself.</summary>
  private static IEnumerable<ExpressionSyntax> AllOf(ExpressionSyntax condition) => Bare(condition) switch {
    BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both => AllOf(both.Left).Concat(AllOf(both.Right)),
    var single => [single]
  };

  private bool Leaves(StatementSyntax statement) => !model.Inner.AnalyzeControlFlow(statement)!.EndPointIsReachable;

}
