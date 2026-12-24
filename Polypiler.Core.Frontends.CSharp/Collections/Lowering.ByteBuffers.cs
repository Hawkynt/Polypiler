using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// A <c>System.IO.MemoryStream</c> a method writes its output to (#3055): a variable that is created
/// empty, never handed on and only appended to, measured and copied out is a list of bytes. Its position
/// is always its end, and nothing can use it after the end of its <c>using</c>, so disposing it is
/// nothing. Every other use of a <c>MemoryStream</c> is refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The list of bytes a buffer is.</summary>
  private static readonly IrType _bytes = IrType.List(IrType.U8);

  private static bool IsMemoryStream(ITypeSymbol? type) => type is { Name: "MemoryStream" } && type.ContainingNamespace.ToDisplayString() == "System.IO";

  /// <summary>Whether a declaration declares buffers, whose <c>using</c> does nothing.</summary>
  private bool DeclaresBuffers(VariableDeclarationSyntax declaration) => IsMemoryStream(model.GetTypeInfo(declaration.Type).Type);

  /// <summary>The new list a buffer starts as, once every use of its variable is known to be one a list has.</summary>
  private IrExpr Buffer(ILocalSymbol symbol, VariableDeclaratorSyntax variable, bool isDisposed, List<IrStmt> into) {
    if (variable.Initializer?.Value is not { } value || Bare(value) is not BaseObjectCreationExpressionSyntax { Initializer: null } creation)
      throw new UnsupportedException(variable, "a MemoryStream variable that is not created where it is declared");

    var member = variable.Ancestors().OfType<MemberDeclarationSyntax>().First();
    foreach (var use in member.DescendantNodes().OfType<IdentifierNameSyntax>().Where(use => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use).Symbol, symbol))) {
      // A function can run after the end of the using, where a write throws.
      if (isDisposed && use.Ancestors().Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax && !node.Contains(variable)))
        throw new UnsupportedException(use, "a MemoryStream of a using inside a function of its own");

      this.BufferUse(use);
    }

    this.StepsInFront(value, into);
    if (creation.ArgumentList?.Arguments.Count > 0 && this.CapacityOf(creation) is null)
      throw new UnsupportedException(creation, "a MemoryStream over an array");

    return this.CollectionCreation(creation, _bytes);
  }

  /// <summary>Refuses a use of a buffer that is none of the members a list stands for.</summary>
  private void BufferUse(IdentifierNameSyntax use) {
    switch (use.Parent) {
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" or "Position" } measured when !IsStored(measured):
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "WriteByte" or "Write" or "WriteTo" or "ToArray", Parent: InvocationExpressionSyntax }:
      case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "WriteTo" } writing } } when this.IsBuffer(writing.Expression):
        return;
      case MemberAccessExpressionSyntax other:
        throw new UnsupportedException(other, $"MemoryStream.{other.Name.Identifier.Text}{(other.Name.Identifier.Text == "Position" ? " set or stepped" : "")}");
      default:
        throw new UnsupportedException(use, "a MemoryStream that is handed on, assigned or captured whole");
    }
  }

  /// <summary>Whether an assignment or a step writes to a member.</summary>
  private static bool IsStored(MemberAccessExpressionSyntax member)
    => (member.Parent is AssignmentExpressionSyntax assignment && assignment.Left == member) || (member.Parent is ExpressionSyntax parent && StepOf(parent) is not null);

  /// <summary>Whether an expression names a local variable of the type <c>MemoryStream</c>, which its declaration holds to be a buffer.</summary>
  private bool IsBuffer(ExpressionSyntax expression) => model.GetSymbolInfo(expression).Symbol is ILocalSymbol { Type: var type } && IsMemoryStream(type);

  /// <summary>Lowers <c>Write</c> and <c>WriteTo</c> of a buffer as a statement; <see langword="false"/> for any other call.</summary>
  private bool BufferWrite(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Write" or "WriteTo" } member || !this.IsBuffer(member.Expression))
      return false;

    var arguments = invocation.ArgumentList.Arguments;
    var named = arguments.FirstOrDefault(argument => argument.NameColon is not null);
    if (named is not null)
      throw new UnsupportedException(named, $"MemoryStream.{member.Name} with named arguments");

    var buffer = this.BufferList(member);
    var given = Bare(arguments[0].Expression);
    if (member.Name.Identifier.Text == "WriteTo") {
      if (!this.IsBuffer(given))
        throw new UnsupportedException(given, "MemoryStream.WriteTo of a stream that is no buffer of the method");

      this.AppendRun(_bytes, new IrLocalRef(this._variables[model.GetSymbolInfo(given).Symbol!]), buffer, invocation, into);
      return true;
    }

    if (arguments.Count == 1 && WrittenOut(given)?.ToList() is { } elements) {
      this.AppendEach(_bytes, buffer, elements, into);
      return true;
    }

    // An array written whole is read without a view.
    var source = arguments.Count > 1
      ? new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [this.Read(given), .. arguments.Skip(1).Select(argument => this.Index(argument.Expression))])
      : model.GetTypeInfo(given).Type is IArrayTypeSymbol ? this.Read(given) : this.Value(given);
    this.AppendRun(_bytes, buffer, Uncopied(source), invocation, into);
    return true;
  }

  /// <summary>What a buffer gives as a value or does inside an expression, or <see langword="null"/> where the expression is about no buffer.</summary>
  private IrExpr? BufferNatural(ExpressionSyntax expression) {
    switch (expression) {
      case MemberAccessExpressionSyntax measured when this.IsBuffer(measured.Expression):
        return Convert(CollectionOp(IrCollectionOp.ListCount, _bytes, this.BufferList(measured)), IrType.I64);
      case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation when this.IsBuffer(member.Expression):
        // Write and WriteTo, which have no value, are statements.
        return member.Name.Identifier.Text == "ToArray"
          ? CollectionOp(IrCollectionOp.ListCopyToArray, _bytes, this.BufferList(member))
          : CollectionOp(IrCollectionOp.ListAdd, _bytes, this.BufferList(member), this.Value(invocation.ArgumentList.Arguments[0].Expression));
      default:
        return null;
    }
  }

  private IrLocalRef BufferList(MemberAccessExpressionSyntax member) => new(this._variables[model.GetSymbolInfo(member.Expression).Symbol!]);

}
