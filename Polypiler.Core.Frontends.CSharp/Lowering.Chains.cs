using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Assignments whose value is used (#3017). A chain, <c>a = b = v</c>, becomes one store after the other
/// from the inside out: C# evaluates the targets from the left first, so what a store or the value could
/// change of an outer target is copied in front of them. A variable assigned inside a larger expression
/// is an <see cref="IrBind"/>; an assignment to anything else there is a store in front of the statement (#3859).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The values of the assignments lowered in front of the expression they stand in.</summary>
  private readonly Dictionary<AssignmentExpressionSyntax, IrExpr> _assigned = [];

  /// <summary>The variables that change between the evaluation of a target and the store to it, of which <see cref="Once"/> makes a copy.</summary>
  private HashSet<IrLocal> _moving = [];

  /// <summary>The assignment a value is, in parentheses or not, or <see langword="null"/>; <c>x ??= v</c> assigns only sometimes and is a value of its own.</summary>
  private static AssignmentExpressionSyntax? InnerAssignment(ExpressionSyntax value) => value switch {
    ParenthesizedExpressionSyntax parenthesized => InnerAssignment(parenthesized.Expression),
    AssignmentExpressionSyntax assignment when !assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression) => assignment,
    _ => null
  };

  /// <summary>Lowers <c>a = b = v</c> as a statement; <see langword="false"/> for an assignment of anything but an assignment.</summary>
  private bool Chain(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    if (InnerAssignment(assignment.Right) is null)
      return false;

    var write = this.ChainTarget(assignment, into);
    into.Add(write(this.ChainValue(assignment.Right, into)!));
    return true;
  }

  /// <summary>Lowers the assignment a value is in front of the statement and gives its value, or <see langword="null"/> for any other value.</summary>
  private IrExpr? ChainValue(ExpressionSyntax value, List<IrStmt> into) {
    if (InnerAssignment(value) is not { } inner)
      return null;

    this._assigned[inner] = inner.IsKind(SyntaxKind.SimpleAssignmentExpression) ? this.Stored(inner, into) : this.Combined(inner, into);
    return this.Value(value);
  }

  /// <summary>Lowers <c>b = v</c> and gives the value <c>b</c> has then: the constant, the variable, or what was stored, as nothing but a variable is read back.</summary>
  private IrExpr Stored(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    if (model.GetSymbolInfo(assignment.Left).Symbol is IDiscardSymbol)
      throw AsValue(assignment);

    var write = this.ChainTarget(assignment, into);
    var value = this.Initialized(assignment.Right, into).Value;
    if (this.VariableOf(assignment.Left) is { IsReference: false } variable) {
      into.Add(write(value));
      return value is IrConst ? value : new IrLocalRef(variable);
    }

    // A setter may run code that assigns the variable the value is.
    var outer = this._moving;
    this._moving = this.IsComputed(assignment.Left) && value is IrLocalRef read ? [read.Local] : [];
    var shared = value is IrNull or IrNone or IrStrConst ? value : this.Once(value, into);
    this._moving = outer;
    into.Add(write(shared));
    return shared;
  }

  /// <summary>Lowers <c>b += v</c> and gives the value <c>b</c> has then: the variable, or what was stored.</summary>
  private IrExpr Combined(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    this.RefuseMulticast(assignment);
    if (this.IsPointer(assignment.Left))
      throw AsValue(assignment);

    if (this.VariableOf(assignment.Left) is { IsReference: false } variable) {
      this.Assignment(assignment, into);
      return new IrLocalRef(variable);
    }

    var (read, write) = this.Target(assignment.Left, into, true);
    var value = this.Once(this.CompoundValue(assignment, read()), into);
    into.Add(write(value));
    return value;
  }

  /// <summary>
  /// Whether an assignment is a store of its own that has to stand in front of the statement: one inside a larger
  /// expression to anything but a variable. One that is the statement, an initializer, a returned value or part of a
  /// chain is lowered where that is.
  /// </summary>
  private bool IsStoredInFront(ExpressionSyntax expression) {
    if (expression is not AssignmentExpressionSyntax { Left: not TupleExpressionSyntax } assignment || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression))
      return false;

    var outer = assignment.Parent;
    while (outer is ParenthesizedExpressionSyntax)
      outer = outer.Parent;

    return outer is ArgumentSyntax or IfStatementSyntax or SwitchStatementSyntax or WhileStatementSyntax or DoStatementSyntax
        or ExpressionSyntax and not (InitializerExpressionSyntax or AnonymousFunctionExpressionSyntax or AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression })
      && this.VariableOf(assignment.Left) is not { IsReference: false }
      && model.GetSymbolInfo(assignment.Left).Symbol is not IDiscardSymbol;
  }

  /// <summary>
  /// Stores to the target of an assignment in front of the statement that begins with <paramref name="root"/> and keeps
  /// the value for where the assignment stands; <see langword="false"/> where C# may not evaluate it there.
  /// </summary>
  private bool StoreInFront(AssignmentExpressionSyntax assignment, ExpressionSyntax root, List<IrStmt> into) {
    if (!this.RunsFirst(assignment, root, this.EffectsOf(assignment)))
      return false;

    var value = assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ? this.Stored(assignment, into) : this.Combined(assignment, into);
    // A later store or step of the statement may write the variable the value is.
    if (value is IrLocalRef read && this.EffectsOf(root).Variables.Contains(read.Local)) {
      var kept = this.Local($"$t{this._localBase + this._locals.Count}", value.Type);
      into.Add(new IrDeclare(kept, value));
      value = new IrLocalRef(kept);
    }

    this._stepped[assignment] = value;
    return true;
  }

  /// <summary><c>x = v</c> or <c>x += v</c> of a variable inside an expression, or the value of an assignment lowered in front of it.</summary>
  private IrExpr AssignmentValue(AssignmentExpressionSyntax assignment) {
    if (this._assigned.Remove(assignment, out var value) || this._stepped.TryGetValue(assignment, out value))
      return value;

    this.RefuseMulticast(assignment);
    if (this.VariableOf(assignment.Left) is not { IsReference: false } variable)
      throw AsValue(assignment);

    if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
      return new IrBind(variable, this.Value(assignment.Right));

    return this.IsPointer(assignment.Left) ? throw AsValue(assignment) : new IrBind(variable, this.CompoundValue(assignment, new IrLocalRef(variable)));
  }

  private static UnsupportedException AsValue(AssignmentExpressionSyntax assignment) => new(assignment, assignment.Kind().ToString());

  /// <summary>
  /// What an assignment of a chain writes to. The object, the array and the index are evaluated here where
  /// the right side could change them or where that may trap, and are left where they stand otherwise.
  /// </summary>
  private Func<IrExpr, IrStmt> ChainTarget(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    var (left, right) = (assignment.Left, assignment.Right);
    if (left is IdentifierNameSyntax || model.GetConstantValue(right).HasValue || this.VariableOf(right) is { IsReference: false })
      return this.Target(left, into, false).Write;

    var effects = this.EffectsOf(right);
    var outer = this._moving;
    this._moving = effects.Variables;
    var target = this.Target(left, into, !Parts(left).All(part => this.IsStill(part, effects)));
    this._moving = outer;
    // C# takes the address of these before it evaluates the right side, which checks the index.
    if (effects.Any && this.IsAddressed(left))
      into.Add(new IrExprStmt(target.Read()));

    return target.Write;
  }

  /// <summary>What evaluating an expression may change: these variables and fields, and any field where it runs code of its own or writes through a reference.</summary>
  private readonly record struct Effects(HashSet<IrLocal> Variables, HashSet<ISymbol> Fields, bool AnyField) {

    /// <summary>Whether there is any.</summary>
    public bool Any => this.AnyField || this.Fields.Count > 0;

  }

  private Effects EffectsOf(ExpressionSyntax expression) {
    var nodes = expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>().ToList();
    var runs = nodes.Any(node => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or AwaitExpressionSyntax
      || this.IsComputed(node)
      || this.VariableOf(node) is { IsReference: true } && !this.IsFieldOfCursor(node)
      || model.GetTypeInfo(node).Type is IPointerTypeSymbol
      || model.GetSymbolInfo(node).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion }
      || this.ConversionInserted(node) is not null);
    var flow = model.Inner.AnalyzeDataFlow(expression)!;
    var written = runs ? flow.WrittenInside.Concat(flow.Captured).Concat(flow.UnsafeAddressTaken) : flow.WrittenInside;
    var fields = nodes.Select(node => node switch {
      AssignmentExpressionSyntax assignment => assignment.Left,
      PrefixUnaryExpressionSyntax prefix => prefix.Operand,
      PostfixUnaryExpressionSyntax postfix => postfix.Operand,
      _ => null
    }).OfType<ExpressionSyntax>().Select(target => model.GetSymbolInfo(target).Symbol).OfType<ISymbol>();
    // The compiler tells of the struct being made as a whole, not of its fields.
    var given = this._making is null ? [] : nodes.Select(WrittenBy).OfType<ExpressionSyntax>().Select(this.VariableOf);
    return new(
      [.. written.Select(symbol => this._variables.GetValueOrDefault(model.Close(symbol)!)).Concat(given).OfType<IrLocal>(), .. nodes.OfType<IdentifierNameSyntax>().SelectMany(this.VariablesOfCursor)],
      new(fields, SymbolEqualityComparer.Default),
      runs);
  }

  /// <summary>The variables of the cursor a name is, all of which a member called on it may write.</summary>
  private IEnumerable<IrLocal> VariablesOfCursor(IdentifierNameSyntax name) => this.CursorVariables(name) is { } fields ? fields.Values : [];

  /// <summary>The expressions a target evaluates before it is written: an object, an array and an index, a pointer.</summary>
  private static IEnumerable<ExpressionSyntax> Parts(ExpressionSyntax target) => target switch {
    MemberAccessExpressionSyntax member => [member.Expression],
    ElementAccessExpressionSyntax element => [element.Expression, .. element.ArgumentList.Arguments.Select(argument => argument.Expression)],
    PrefixUnaryExpressionSyntax indirection => [indirection.Operand],
    InvocationExpressionSyntax place => place.ArgumentList.Arguments.Select(argument => argument.Expression), // Unsafe.Add(ref r, i)
    _ => []
  };

  /// <summary>
  /// Whether an expression has the same value after these effects as before them and evaluating it neither
  /// does anything nor traps: constants, variables, fields of <c>this</c>, static fields, and integer
  /// arithmetic on them that wraps around.
  /// </summary>
  private bool IsStill(ExpressionSyntax expression, Effects effects) {
    if (model.GetConstantValue(expression).HasValue)
      return true;

    switch (expression) {
      case ThisExpressionSyntax:
      case BaseObjectCreationExpressionSyntax { Initializer: null } creation when this._sized.Contains(creation): // an empty collection, checked in front
      case var _ when this._stepped.ContainsKey(expression): // taken in front already
        return true;
      case ParenthesizedExpressionSyntax parenthesized:
        return this.IsStill(parenthesized.Expression, effects);
      case CastExpressionSyntax cast:
        return IsInteger(cast) && IsInteger(cast.Expression) && !this.IsChecked(cast) && this.IsStill(cast.Expression, effects);
      case BinaryExpressionSyntax binary when IsWrapping(binary.Kind()):
        return IsInteger(binary) && !this.IsChecked(binary) && this.IsStill(binary.Left, effects) && this.IsStill(binary.Right, effects);
      case IdentifierNameSyntax or MemberAccessExpressionSyntax:
        // A cursor is never copied: where it is named, C# passes where it is.
        if (this._cursors.Count > 0 && this.CursorVariables(expression) is not null)
          return true;

        var symbol = model.GetSymbolInfo(expression).Symbol;
        if (this.VariableOf(expression) is { } variable)
          return variable.IsReference
            ? this.IsFieldOfCursor(expression) && !effects.AnyField && !effects.Fields.Contains(symbol!)
            : !effects.Variables.Contains(variable);

        return symbol is INamespaceOrTypeSymbol || (this.IsOwnField(expression, symbol) && !(effects.AnyField && !IsKept(symbol)) && !effects.Fields.Contains(symbol!));
      default:
        return false;
    }

    // Code that is called cannot give a read-only field of this object another value.
    static bool IsKept(ISymbol? symbol) => symbol is IFieldSymbol { IsStatic: false, IsReadOnly: true } or IPropertySymbol { IsStatic: false, SetMethod: null };

    static bool IsWrapping(SyntaxKind kind) => kind is SyntaxKind.AddExpression or SyntaxKind.SubtractExpression or SyntaxKind.MultiplyExpression
      or SyntaxKind.LeftShiftExpression or SyntaxKind.RightShiftExpression or SyntaxKind.BitwiseAndExpression or SyntaxKind.BitwiseOrExpression;

    bool IsInteger(ExpressionSyntax value) => model.GetTypeInfo(value).Type!.SpecialType is >= SpecialType.System_Char and <= SpecialType.System_UInt64;
  }

  /// <summary>Whether an expression names a static field, a parameter the object keeps, or a field or a property without accessors of its own of <c>this</c>.</summary>
  private bool IsOwnField(ExpressionSyntax expression, ISymbol? symbol) {
    if (symbol is not IFieldSymbol && !(symbol is IPropertySymbol or IParameterSymbol && this.AccessedField(symbol, expression) is not null))
      return false;

    return symbol.IsStatic || expression is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax };
  }

  /// <summary>Whether C# takes the address of a target before it evaluates the value: the element of a span, and a field of a struct that is an element or lies in an object.</summary>
  private bool IsAddressed(ExpressionSyntax target) => target switch {
    ElementAccessExpressionSyntax element => model.GetTypeInfo(element.Expression).Type is INamedTypeSymbol owner && ViewKind(owner) is not null,
    MemberAccessExpressionSyntax member => this.IsStructValue(member.Expression) && this.IsReached(member.Expression),
    _ => false
  };

  /// <summary>Whether reaching the place of a struct may trap: it is an element, or lies in an object other than <c>this</c>.</summary>
  private bool IsReached(ExpressionSyntax place) => place switch {
    ElementAccessExpressionSyntax => true,
    MemberAccessExpressionSyntax member when this.FieldOf(member) is not null
      => this.IsStructValue(member.Expression) ? this.IsReached(member.Expression) : member.Expression is not ThisExpressionSyntax,
    _ => false
  };

  private bool IsStructValue(ExpressionSyntax expression) => model.GetTypeInfo(expression).Type!.IsValueType;

  /// <summary>The variable or parameter an expression names, that of a field of a cursor among them, or <see langword="null"/>.</summary>
  private IrLocal? VariableOf(ExpressionSyntax expression) => expression switch {
    IdentifierNameSyntax when model.GetSymbolInfo(expression).Symbol is { } symbol => this._variables.GetValueOrDefault(symbol),
    MemberAccessExpressionSyntax member => this.CursorVariable(member),
    _ => null
  };

  /// <summary>Whether an expression names a property with accessors of its own, or is what an indexer gives.</summary>
  private bool IsComputed(ExpressionSyntax expression)
    => this.IndexerOf(expression) is not null || expression is IdentifierNameSyntax or MemberAccessExpressionSyntax && model.GetSymbolInfo(expression).Symbol is IPropertySymbol property && (this.AccessedProperty(property, expression) is not null || this.IsGetter(property));

}
