using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// A <c>System.IO.MemoryStream</c> that collects output is a list of bytes, in a variable (#3055) and
/// wherever else it is held: a parameter, a field, a result (#3948). It starts empty, and no member supported
/// here moves its position, which is therefore always its end: a write appends. Every other member is
/// refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The list of bytes a buffer is.</summary>
  private static readonly IrType _bytes = IrType.List(IrType.U8);

  /// <summary>Whether a buffer is disposed that something may still write to, which .NET refuses and a list does not.</summary>
  private bool _disposesBuffers;

  /// <summary>Whether a type is the <c>MemoryStream</c> of .NET, not the class a module declares for a stream that is more than a buffer (#3950).</summary>
  private static bool IsMemoryStream(ITypeSymbol? type) => type is { Name: "MemoryStream", DeclaringSyntaxReferences.IsEmpty: true } && StreamClasses.IsStream(type);

  /// <summary>Whether an expression is a buffer.</summary>
  private bool IsBuffer(ExpressionSyntax expression) => IsMemoryStream(model.GetTypeInfo(expression).Type);

  /// <summary>Whether a declaration declares buffers or streams, whose <c>using</c> does nothing.</summary>
  private bool DeclaresBuffers(VariableDeclarationSyntax declaration) => StreamClasses.IsStream(model.GetTypeInfo(declaration.Type).Type);

  /// <summary>Notes the buffers a <c>using</c> ends while something else may hold them: one that is handed on, or that a function of its own uses, which can run later.</summary>
  private void EndOfBuffers(VariableDeclarationSyntax declaration) {
    if (!this.IsBuffer(declaration.Type))
      return;

    var member = declaration.Ancestors().OfType<MemberDeclarationSyntax>().First();
    var held = declaration.Variables.Select(variable => model.GetDeclaredSymbol(variable)).ToHashSet(SymbolEqualityComparer.Default);
    this._disposesBuffers |= declaration.Variables.Any(variable => Bare(variable.Initializer!.Value) is not BaseObjectCreationExpressionSyntax)
      || member.DescendantNodes().OfType<IdentifierNameSyntax>().Any(use => held.Contains(model.GetSymbolInfo(use).Symbol)
        && (!this.IsMemberOfBuffer(use) || use.Ancestors().Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax && !node.Contains(declaration))));
  }

  /// <summary>Whether a name stands for a buffer one of whose members is used, or whose bytes another buffer takes.</summary>
  private bool IsMemberOfBuffer(IdentifierNameSyntax use) => use.Parent is MemberAccessExpressionSyntax
    || use.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "WriteTo" } writing } } && this.IsBuffer(writing.Expression);

  /// <summary>Refuses to create a buffer with anything but a capacity: one over an array starts at the beginning of what it holds.</summary>
  private void RefuseFilledBuffer(ExpressionSyntax value) {
    if (value is not BaseObjectCreationExpressionSyntax creation || !this.IsBuffer(creation))
      return;

    if (creation.Initializer is { } initializer)
      throw new UnsupportedException(initializer, "a MemoryStream with an object initializer");
    if (creation.ArgumentList!.Arguments.Count > 0 && this.CapacityOf(creation) is null)
      throw new UnsupportedException(creation, "a MemoryStream over an array");
  }

  /// <summary>
  /// Lowers <c>Write</c> and <c>WriteTo</c> of a buffer as a statement, and <c>Flush</c>, <c>Dispose</c> and
  /// <c>Close</c>, which are nothing; <see langword="false"/> for any other call.
  /// </summary>
  private bool BufferWrite(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Write" or "WriteTo" or "Flush" or "Dispose" or "Close" } member || !this.IsBuffer(member.Expression))
      return false;

    var name = member.Name.Identifier.Text;
    var arguments = invocation.ArgumentList.Arguments;
    if (arguments.Count == 0) {
      this._disposesBuffers |= name != "Flush";
      if (this.Read(member.Expression) is var closed && !DoesNothing(closed))
        into.Add(new IrExprStmt(closed));

      return true;
    }

    var named = arguments.FirstOrDefault(argument => argument.NameColon is not null);
    if (named is not null)
      throw new UnsupportedException(named, $"MemoryStream.{name} with named arguments");

    var given = Bare(arguments[0].Expression);
    if (name == "WriteTo" && !this.IsBuffer(given))
      throw new UnsupportedException(given, "MemoryStream.WriteTo of a stream that is no MemoryStream");

    // C# evaluates the buffer first, so a variable an argument assigns is copied.
    var outer = this._moving;
    this._moving = [.. arguments.SelectMany(argument => this.EffectsOf(argument.Expression).Variables)];
    var buffer = this.Once(this.Read(member.Expression), into);
    this._moving = outer;
    if (name == "WriteTo") {
      this.AppendRun(_bytes, this.Read(given), buffer, invocation, into);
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

  /// <summary>What a buffer gives as a value or does inside an expression, or <see langword="null"/> where the expression is about no member of a buffer.</summary>
  private IrExpr? BufferNatural(ExpressionSyntax expression) => expression switch {
    MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" or "Position" } measured when this.IsBuffer(measured.Expression)
      => Convert(CollectionOp(IrCollectionOp.ListCount, _bytes, this.Read(measured.Expression)), IrType.I64),
    MemberAccessExpressionSyntax other when this.IsBuffer(other.Expression) => throw new UnsupportedException(other, $"MemoryStream.{other.Name.Identifier.Text}"),
    InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ToArray" } member } when this.IsBuffer(member.Expression)
      => CollectionOp(IrCollectionOp.ListCopyToArray, _bytes, this.Read(member.Expression)),
    InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "WriteByte" } member } invocation when this.IsBuffer(member.Expression)
      => CollectionOp(IrCollectionOp.ListAdd, _bytes, this.Read(member.Expression), this.Value(invocation.ArgumentList.Arguments[0].Expression)),
    InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax other } when this.IsBuffer(other.Expression)
      => throw new UnsupportedException(other, $"MemoryStream.{other.Name.Identifier.Text}"),
    _ => null
  };

  /// <summary>Refuses to set or step the position of a buffer.</summary>
  private void RefuseMovedBuffer(ExpressionSyntax target) {
    if (target is MemberAccessExpressionSyntax member && this.IsBuffer(member.Expression))
      throw new UnsupportedException(member, $"MemoryStream.{member.Name.Identifier.Text} set or stepped");
  }

}
