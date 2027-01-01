using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The part of a source .NET runs on a machine without vector instructions (#3091), where
/// <c>Vector256.IsHardwareAccelerated</c> and <c>Bmi2.IsSupported</c> answer <c>false</c>. The arms such a
/// question never lets run, and the methods and tables they alone use, are overwritten with blanks before
/// anything is lowered: no line or column moves, and what is left is compiled as any source is.
/// <c>BitConverter.IsLittleEndian</c> (#4318) is such a question too, answered with <c>true</c>.
/// </summary>
internal static class ScalarPaths {

  /// <summary>Whether a text may ask what the machine is.</summary>
  private static bool MayAsk(string text) => text.Contains("IsHardwareAccelerated", StringComparison.Ordinal) || text.Contains("IsSupported", StringComparison.Ordinal) || text.Contains("IsLittleEndian", StringComparison.Ordinal);

  /// <summary>
  /// The compilation without the code that needs vector instructions, or the same one where it asks for none
  /// or where what is left would not compile: a variable declared in unreachable code and used elsewhere.
  /// </summary>
  /// <param name="compilation">A compilation without errors.</param>
  /// <returns>The compilation to lower.</returns>
  public static CSharpCompilation Of(CSharpCompilation compilation) {
    if (!compilation.SyntaxTrees.Any(tree => MayAsk(tree.ToString())))
      return compilation;

    var questions = new Questions(compilation);
    var parts = compilation.SyntaxTrees.Select(tree => new Part(questions, compilation.GetSemanticModel(tree), tree.GetCompilationUnitRoot())).ToList();
    foreach (var part in parts)
      part.Visit(part.Root);

    RemoveUnused(parts);
    var left = parts.Where(part => part.IsChanged).Aggregate(compilation, (all, part) => all.ReplaceSyntaxTree(part.Root.SyntaxTree, part.Left()));
    return left.GetDiagnostics().Any(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && !CSharpFrontend.IsGeneratedPart(diagnostic)) ? compilation : left;
  }

  /// <summary>Overwrites the members that unreachable code alone uses, and then those that they alone used.</summary>
  private static void RemoveUnused(List<Part> parts) {
    if (!parts.Any(part => part.IsChanged))
      return;

    var uses = parts.SelectMany(part => part.Uses()).ToLookup(use => use.Symbol, use => (use.Part, use.Span), SymbolEqualityComparer.Default);
    var hasPublicClass = parts.Any(part => part.HasPublicClass);
    var candidates = parts.SelectMany(part => part.Members(hasPublicClass)).ToList();
    for (var again = true; again;) {
      again = false;
      foreach (var (part, node, symbol) in candidates.ToList()) {
        var others = uses[symbol].Where(use => use.Part != part || !node.Span.Contains(use.Span)).ToList();
        if (others.Count == 0 || !others.All(use => use.Part.IsBlank(use.Span)))
          continue;

        part.Blank(node.Span);
        candidates.Remove((part, node, symbol));
        again = true;
      }
    }
  }

  /// <summary>Whether code outside the files sees a symbol by its accessibility.</summary>
  private static bool IsVisible(ISymbol? symbol) {
    for (; symbol is not (null or INamespaceSymbol); symbol = symbol.ContainingSymbol)
      if (symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
        return false;

    return true;
  }

  /// <summary>What the conditions of a compilation come to where every question about instructions is answered with <c>false</c>.</summary>
  private sealed class Questions(CSharpCompilation compilation) {

    /// <summary>The properties of the source whose answer is being looked for, so that one that names itself ends.</summary>
    private readonly HashSet<ISymbol> _open = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// Whether a property is a question: <c>IsSupported</c> of an instruction set or <c>IsHardwareAccelerated</c>.
    /// <c>Vector128&lt;T&gt;.IsSupported</c> asks about <c>T</c> and is none.
    /// </summary>
    private static bool IsQuestion(IPropertySymbol property)
      => property is { Name: "IsSupported" or "IsHardwareAccelerated", ContainingType.IsGenericType: false, DeclaringSyntaxReferences.IsEmpty: true }
        && (property.ContainingNamespace.ToDisplayString().StartsWith("System.Runtime.Intrinsics", StringComparison.Ordinal) || property.ContainingType.ToDisplayString() == "System.Numerics.Vector");

    /// <summary>The value of a condition as far as it follows from questions, or <see langword="null"/>.</summary>
    public bool? Answer(SemanticModel model, ExpressionSyntax condition) => condition switch {
      ParenthesizedExpressionSyntax inner => this.Answer(model, inner.Expression),
      PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not => !this.Answer(model, not.Operand),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both => this.Answer(model, both, false),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } either => this.Answer(model, either, true),
      MemberAccessExpressionSyntax or IdentifierNameSyntax when model.GetSymbolInfo(condition).Symbol is IFieldSymbol { Name: "IsLittleEndian", ContainingType: { Name: "BitConverter", ContainingNamespace.Name: "System" } } => true,
      MemberAccessExpressionSyntax or IdentifierNameSyntax when model.GetSymbolInfo(condition).Symbol is IPropertySymbol { IsStatic: true, Type.SpecialType: SpecialType.System_Boolean } property => this.Answer(property),
      _ => null
    };

    /// <summary>The value of <c>&amp;&amp;</c>, which one operand that is <c>false</c> decides, or of <c>||</c>, which one that is <c>true</c> does.</summary>
    private bool? Answer(SemanticModel model, BinaryExpressionSyntax operation, bool decides) {
      var (left, right) = (this.Answer(model, operation.Left), this.Answer(model, operation.Right));
      return decides ? left | right : left & right;
    }

    private bool? Answer(IPropertySymbol property) {
      if (IsQuestion(property))
        return false;
      if (property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not PropertyDeclarationSyntax { ExpressionBody.Expression: var body } || !this._open.Add(property))
        return null;

      var answer = compilation.GetSemanticModel(body.SyntaxTree) is var model && this.IsFree(model, body) ? this.Answer(model, body) : null;
      this._open.Remove(property);
      return answer;
    }

    /// <summary>Whether a condition with an answer can be left out: no operand that is evaluated has an effect or can trap.</summary>
    public bool IsFree(SemanticModel model, ExpressionSyntax condition) => condition switch {
      ParenthesizedExpressionSyntax inner => this.IsFree(model, inner.Expression),
      PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not => this.IsFree(model, not.Operand),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression } operation
        => this.IsFree(model, operation.Left) && (this.Answer(model, operation.Left) == operation.IsKind(SyntaxKind.LogicalOrExpression) || this.IsFree(model, operation.Right)),
      _ => this.Answer(model, condition) is not null || IsFree(model.GetOperation(condition))
    };

    /// <summary>Whether evaluating an operand has no effect and cannot trap, as far as its form shows.</summary>
    private static bool IsFree(IOperation? operation) => operation switch {
      ILocalReferenceOperation or IParameterReferenceOperation or { ConstantValue.HasValue: true } => true,
      IFieldReferenceOperation field => field.Instance is null or IInstanceReferenceOperation,
      IPropertyReferenceOperation { Property: { Name: "Length" or "IsEmpty", ContainingType: { Name: "Span" or "ReadOnlySpan", ContainingNamespace.Name: "System" } } } property => IsFree(property.Instance),
      IConversionOperation { IsChecked: false, OperatorMethod: null } conversion => (conversion.IsImplicit || conversion.Conversion.IsNumeric) && IsFree(conversion.Operand),
      IBinaryOperation { IsChecked: false, OperatorMethod: null, OperatorKind: not (BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder) } binary => IsFree(binary.LeftOperand) && IsFree(binary.RightOperand),
      _ => false
    };

  }

  /// <summary>One file, with what is overwritten in it.</summary>
  private sealed class Part(Questions questions, SemanticModel model, CompilationUnitSyntax root) : CSharpSyntaxWalker {

    private readonly List<TextSpan> _blank = [];
    private readonly List<(TextSpan Span, string Text)> _written = [];

    public CompilationUnitSyntax Root => root;

    public bool IsChanged => this._blank.Count + this._written.Count > 0;

    /// <summary>Whether the file declares a static class that code outside sees.</summary>
    public bool HasPublicClass => root.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(type => model.GetDeclaredSymbol(type) is { IsStatic: true } symbol && IsVisible(symbol));

    public void Blank(TextSpan span) => this._blank.Add(span);

    public bool IsBlank(TextSpan span) => this._blank.Any(blank => blank.Contains(span)) || this._written.Any(written => written.Span.Contains(span));

    /// <summary>Writes a text over a longer one; nothing is overwritten where it does not fit, which leaves the code as it is.</summary>
    private void Write(TextSpan span, string text) {
      if (span.Length >= text.Length)
        this._written.Add((span, text));
    }

    /// <summary>The names the file uses, with what they stand for.</summary>
    public IEnumerable<(ISymbol Symbol, Part Part, TextSpan Span)> Uses()
      => from name in root.DescendantNodes().OfType<SimpleNameSyntax>()
         let bound = model.GetSymbolInfo(name)
         from symbol in bound.Symbol is { } single ? [single] : bound.CandidateSymbols
         select ((symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol).OriginalDefinition, this, name.Span);

    /// <summary>
    /// The methods, local functions and tables of the file that no code outside sees. A public method of a class
    /// that is not public counts as one where another class is, as that one is then the module's.
    /// </summary>
    public IEnumerable<(Part Part, SyntaxNode Node, ISymbol Symbol)> Members(bool hasPublicClass) {
      foreach (var node in root.DescendantNodes())
        if (node is LocalFunctionStatementSyntax or MethodDeclarationSyntax { ExplicitInterfaceSpecifier: null }) {
          var method = (IMethodSymbol)model.GetDeclaredSymbol(node)!;
          if (method.MethodKind == MethodKind.LocalFunction || method.DeclaredAccessibility == Accessibility.Private || method.IsStatic && !IsVisible(method) && (hasPublicClass || method.DeclaredAccessibility != Accessibility.Public))
            yield return (this, node, method);
        } else if (node is FieldDeclarationSyntax { Declaration.Variables: [{ Initializer.Value: var value } variable] } field
            && model.GetDeclaredSymbol(variable) is IFieldSymbol { IsStatic: true, IsReadOnly: true } symbol && !IsVisible(symbol)
            && (IsVector(symbol.Type) || !value.DescendantNodesAndSelf().Any(part => part is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)))
          yield return (this, field, symbol);
    }

    private static bool IsVector(ITypeSymbol type) => type.Name.StartsWith("Vector", StringComparison.Ordinal) && type.ContainingNamespace.ToDisplayString() is "System.Runtime.Intrinsics" or "System.Numerics";

    /// <summary>The file without what is overwritten. Directives stay, so that every <c>#if</c> keeps its <c>#endif</c>.</summary>
    public SyntaxTree Left() {
      var text = root.SyntaxTree.ToString().ToCharArray();
      var directives = root.DescendantTrivia(descendIntoTrivia: false).Where(trivia => trivia.IsDirective).Select(trivia => trivia.Span).ToList();
      foreach (var (span, literal) in this._written) {
        Clear(span);
        literal.CopyTo(0, text, span.Start, literal.Length);
      }

      foreach (var span in this._blank)
        Clear(span);

      return root.SyntaxTree.WithChangedText(SourceText.From(new string(text)));

      void Clear(TextSpan span) {
        var kept = directives.Where(directive => span.Contains(directive)).ToList();
        for (var index = span.Start; index < span.End; ++index)
          if (text[index] is not ('\r' or '\n') && !kept.Any(directive => directive.Contains(index)))
            text[index] = ' ';
      }
    }

    /// <summary>The value of a condition that nothing has to be evaluated for, or <see langword="null"/>.</summary>
    private bool? Decided(ExpressionSyntax condition) => questions.Answer(model, condition) is { } answer && questions.IsFree(model, condition) ? answer : null;

    public override void Visit(SyntaxNode? node) {
      if (node is ExpressionSyntax expression && this.Decided(expression) is { } answer)
        this.Write(expression.Span, answer ? "true" : "false");
      else
        base.Visit(node);
    }

    public override void VisitInvocationExpression(InvocationExpressionSyntax node) {
      if (node.Expression is not IdentifierNameSyntax { Identifier.Text: "nameof" })
        base.VisitInvocationExpression(node);
    }

    public override void VisitBlock(BlockSyntax node) => this.Statements(node.Statements);

    public override void VisitSwitchSection(SwitchSectionSyntax node) {
      foreach (var label in node.Labels)
        this.Visit(label);

      this.Statements(node.Statements);
    }

    /// <summary>Statements up to one that always leaves; what follows it is reached only through a label or as a local function.</summary>
    private void Statements(SyntaxList<StatementSyntax> statements) {
      for (var index = 0; index < statements.Count; ++index) {
        this.Visit(statements[index]);
        if (index + 1 == statements.Count || !this.Leaves(statements[index]))
          continue;

        var rest = statements.Skip(index + 1).ToList();
        if (rest.SelectMany(statement => statement.DescendantNodesAndSelf()).Any(inner => inner is LabeledStatementSyntax or LocalFunctionStatementSyntax))
          continue;

        this.Blank(TextSpan.FromBounds(rest[0].SpanStart, rest[^1].Span.End));
        return;
      }
    }

    /// <summary>Whether what follows a statement is never reached, as far as its form shows.</summary>
    private bool Leaves(StatementSyntax? statement) => statement switch {
      ReturnStatementSyntax or ThrowStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or GotoStatementSyntax => true,
      BlockSyntax block => block.Statements.Any(this.Leaves) && !block.DescendantNodes().OfType<LabeledStatementSyntax>().Any(),
      IfStatementSyntax conditional => questions.Answer(model, conditional.Condition) switch {
        true => this.Leaves(conditional.Statement),
        false => this.Leaves(conditional.Else?.Statement),
        null => this.Leaves(conditional.Statement) && this.Leaves(conditional.Else?.Statement)
      },
      _ => false
    };

    public override void VisitIfStatement(IfStatementSyntax node) {
      if (questions.Answer(model, node.Condition) is not { } answer) {
        base.VisitIfStatement(node);
        return;
      }

      var (taken, never) = answer ? (node.Statement, node.Else?.Statement) : (node.Else?.Statement, node.Statement);
      if (!questions.IsFree(model, node.Condition)) {
        this.Visit(node.Condition);
        if (never is not null)
          this.Write(never.Span, "{}");
        this.Visit(taken);
      } else if (taken is not null) {
        this.Blank(TextSpan.FromBounds(node.SpanStart, taken.SpanStart));
        this.Blank(TextSpan.FromBounds(taken.Span.End, node.Span.End));
        this.Unwrap(node, taken);
        this.Visit(taken);
      } else if (IsListed(node)) {
        this.Blank(node.Span);
      } else {
        this.Write(node.Span, "{}");
      }
    }

    private static bool IsListed(StatementSyntax statement) => statement.Parent is BlockSyntax or SwitchSectionSyntax;

    /// <summary>Takes the braces from an arm that has become one of the statements around it and declares nothing.</summary>
    private void Unwrap(IfStatementSyntax node, StatementSyntax taken) {
      if (taken is not BlockSyntax { Statements.Count: > 0 } block || !IsListed(node)
          || block.Statements.Any(statement => statement is LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax or LabeledStatementSyntax)
          || block.DescendantNodes().OfType<VariableDesignationSyntax>().Any())
        return;

      this.Blank(block.OpenBraceToken.Span);
      this.Blank(block.CloseBraceToken.Span);
    }

    public override void VisitConditionalExpression(ConditionalExpressionSyntax node) {
      if (this.Decided(node.Condition) is not { } answer || (answer ? node.WhenTrue : node.WhenFalse) is var taken && !this.IsWhole(node, taken)) {
        base.VisitConditionalExpression(node);
        return;
      }

      this.Blank(TextSpan.FromBounds(node.SpanStart, taken.SpanStart));
      this.Blank(TextSpan.FromBounds(taken.Span.End, node.Span.End));
      this.Visit(taken);
    }

    /// <summary>Whether an arm has the type of the whole <c>?:</c>, which converts its arms to a common one.</summary>
    private bool IsWhole(ConditionalExpressionSyntax node, ExpressionSyntax arm)
      => arm is not RefExpressionSyntax && model.GetTypeInfo(node).Type is { } type && SymbolEqualityComparer.Default.Equals(type, model.GetTypeInfo(arm).Type);

    public override void VisitBinaryExpression(BinaryExpressionSyntax node) {
      if (node.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression) {
        // The value that changes nothing: true && x, x || false.
        var neutral = node.IsKind(SyntaxKind.LogicalAndExpression);
        if (this.Decided(node.Left) == neutral) {
          this.Blank(TextSpan.FromBounds(node.SpanStart, node.Right.SpanStart));
          this.Visit(node.Right);
          return;
        }

        if (this.Decided(node.Right) == neutral) {
          this.Blank(TextSpan.FromBounds(node.Left.Span.End, node.Span.End));
          this.Visit(node.Left);
          return;
        }
      }

      base.VisitBinaryExpression(node);
    }

  }

}
