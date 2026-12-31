using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The static fields of the class that hold state: a <c>static</c> field, and a <c>static readonly</c>
/// one whose value is no constant or whose array is written or handed on (<see cref="FindHandedOnTables"/>). Each becomes a global of the
/// module. The initializers run as .NET runs them for a class without a static constructor - in some
/// order before its first use - which is not the order a JavaScript module runs its declarations in;
/// so an initializer may read only constants and fields declared before it and call only methods that
/// touch no static field, and then the order cannot be seen.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The fields that become globals, known before any initializer is lowered.</summary>
  private readonly HashSet<ISymbol> _stateFields = new(SymbolEqualityComparer.Default);

  /// <summary>The fields that are globals, each once its initializer is lowered.</summary>
  private readonly Dictionary<ISymbol, IrGlobal> _globals = new(SymbolEqualityComparer.Default);

  /// <summary>The fields that become globals, in source order, with the file and the model they are read with.</summary>
  private readonly List<(string Path, BoundModel Model, ExpressionSyntax? Value, ISymbol Symbol, IrType Type)> _state = [];

  /// <summary>The globals in source order, each with its initializer in the source.</summary>
  private readonly List<(IrGlobal Global, string Path, ExpressionSyntax? Value)> _initialized = [];

  /// <summary>The <c>static readonly</c> arrays whose elements a method of the class writes.</summary>
  private readonly HashSet<ISymbol> _writtenArrays = new(SymbolEqualityComparer.Default);

  /// <summary>The field whose initializer is being lowered.</summary>
  private ISymbol? _initializing;

  /// <summary>Whether the initializers are being lowered, not the functions behind them.</summary>
  private bool _isInitializing;

  /// <summary>
  /// Finds the <c>static readonly</c> arrays whose elements are written: by an assignment, a compound
  /// assignment, <c>++</c> or <c>--</c> of an element, or as the array <c>Array.Fill</c> or
  /// <c>Array.Clear</c> fill or <c>Array.Copy</c>, <c>CopyTo</c> or <c>Buffer.BlockCopy</c> copies into. Such an array is state, not a table.
  /// </summary>
  private void FindWrittenArrays(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        if (semantics.GetSymbolInfo(name).Symbol is IFieldSymbol { IsStatic: true, Type: IArrayTypeSymbol } field && IsElementWrite(semantics, name))
          this._writtenArrays.Add(field);
  }

  private static bool IsElementWrite(BoundModel semantics, IdentifierNameSyntax name) {
    ExpressionSyntax array = name.Parent is MemberAccessExpressionSyntax member && member.Name == name ? member : name;
    switch (array.Parent) {
      case ElementAccessExpressionSyntax element when element.Expression == array:
        return element.Parent switch {
          AssignmentExpressionSyntax assignment => assignment.Left == element,
          ArgumentSyntax { Parent: TupleExpressionSyntax { Parent: AssignmentExpressionSyntax deconstruction } targets } => deconstruction.Left == targets,
          PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax => element.Parent.Kind()
            is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression,
          _ => false
        };
      case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument
        when semantics.GetSymbolInfo(call).Symbol is IMethodSymbol { ContainingType: { Name: "Array" or "Buffer", ContainingNamespace.Name: "System" } } method:
        var position = list.Arguments.IndexOf(argument);
        return method.Name switch {
          "Fill" or "Clear" or "CopyTo" or "Reverse" => position == 0,
          "Copy" or "BlockCopy" => position == (method.Parameters.Length == 3 ? 1 : 2),
          _ => false
        };
      default:
        return false;
    }
  }

  /// <summary>
  /// Whether a field holds state: any <c>static</c> field that is not <c>readonly</c>, and a
  /// <c>static readonly</c> one whose initializer is no constant, or no list of constants, or whose
  /// elements are written, or whose array is handed on.
  /// </summary>
  private bool IsState(FieldDeclarationSyntax field, VariableDeclaratorSyntax variable, IFieldSymbol symbol) {
    if (!field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
      return true;

    if (variable.Initializer?.Value is not { } initializer || this._givenByConstructors.Contains(symbol))
      return true;

    // Rows are arrays of their own, which no list of constants holds.
    if (symbol.Type is IArrayTypeSymbol { ElementType: IArrayTypeSymbol })
      return true;

    if (symbol.Type is not IArrayTypeSymbol)
      return !model.GetConstantValue(initializer).HasValue;

    return this._writtenArrays.Contains(symbol) || this._handedOnTables.Contains(symbol) || IsComputed(model, initializer);
  }

  /// <summary>Whether the initializer of an array is anything but a list of constants the copy of a UTF-8 literal, or bytes decoded from a constant text.</summary>
  private static bool IsComputed(BoundModel semantics, ExpressionSyntax initializer) {
    if (Utf8Copy(initializer) is not null || Decoded(semantics, initializer) is not null)
      return false;

    var elements = Listed(initializer);
    return elements is null || !elements.All(element => semantics.GetConstantValue(element).HasValue);
  }

  /// <summary>Whether code outside the module can name a field or a property.</summary>
  private bool IsExported(ISymbol symbol)
    => (!this._qualified.ContainsKey(symbol) || this.IsShown(symbol.ContainingType)) && symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;

  /// <summary>
  /// Takes note of a field or an automatic property that holds state. A public one that may be written is
  /// refused: JavaScript code that imports a module cannot assign what it exports, and the field made private
  /// would no longer be what the class shows. A public array nothing replaces is shown by a function
  /// (<see cref="Show"/>), and a struct nothing replaces is a constant (<see cref="StructConstant"/>); any other is not state yet.
  /// </summary>
  private void State(SyntaxNode node, ExpressionSyntax? value, ISymbol symbol, IrType type, bool readOnly, bool owned) {
    var isShown = !owned && this.IsExported(symbol);
    if (isShown && !readOnly)
      throw new UnsupportedException(node, $"a public mutable static field {symbol.Name}");

    if (type.IsStruct && readOnly && value is not null && !this._givenByConstructors.Contains(symbol) && IsPlain(type)) {
      this.StructConstant(symbol, value, type);
      return;
    }

    // A global of the IR holds one object or a collection of them, no array of them.
    if ((type.Element ?? type).IsStruct || type.IsArray && this.IsObjectOfSource(type.Element!))
      throw new UnsupportedException(node, $"a static field of the type {type}");

    var isGiven = value is not null || this._firstValues.ContainsKey(symbol);
    if (type.IsArray && !isGiven)
      throw new UnsupportedException(node, $"an array field without an initializer, {symbol.Name}");

    // A string field without an initializer holds null, which no string of the IR is.
    if (type.IsString && !isGiven)
      throw new UnsupportedException(node, $"a string field without an initializer, {symbol.Name}");

    if (!isGiven)
      this.RefuseDefault(type, node);

    if (isShown && (type.IsArray || symbol is IPropertySymbol))
      this.Show(symbol);

    this._stateFields.Add(symbol);
    this._state.Add((path, model, value, symbol, type));
  }

  /// <summary>Lowers the initializers of the fields that hold state, in source order: each may read the ones before it.</summary>
  private void Globals() {
    this._isInitializing = true;
    foreach (var field in this._state)
      if (!this._globals.ContainsKey(field.Symbol))
        this.Global(field);

    this._isInitializing = false;
  }

  /// <summary>Lowers the initializer of one field that holds state and adds its global.</summary>
  private void Global((string Path, BoundModel Model, ExpressionSyntax? Value, ISymbol Symbol, IrType Type) field) {
    var (file, semantics, value, symbol, type) = field;
    path = file;
    model = semantics;
    this._initializing = symbol;
    if (this._firstValues.TryGetValue(symbol, out var first))
      (path, model, value) = (first.Path, first.Model, first.Assignment.Right);

    try {
      // A static field of a class is named after its class, so that two classes may each have one of a name.
      var name = this._staticOwners.TryGetValue(symbol, out var owner) ? $"{owner.Name}.{symbol.Name}" : this._shown.GetValueOrDefault(symbol) ?? this.BaseName(symbol);
      var global = new IrGlobal(name, type, value is null ? null : this.Initial(value, type, name));
      if (first.Assignment is not null && global.Initializer is { } initial && IrTree.Nodes(initial).Any(node => node is IrGlobalRef))
        throw new UnsupportedException(value!, $"a value of the field {symbol.Name} that reads a static field");

      this._globals[symbol] = global;
      this._initialized.Add((global, path, value));
    } catch (UnsupportedException unsupported) {
      this.Report(unsupported);
    }
  }

  /// <summary>
  /// Refuses an initializer that calls a method that reads or writes a static field, directly or
  /// through the methods it calls - of a virtual call every override of it - or hands to one that runs
  /// them: what it saw would depend on the order of initialisation.
  /// </summary>
  private void CheckInitializers(string name, IReadOnlyList<IrFunction> functions) {
    var impure = IrVerifier.Impure(new IrModule(name, functions));
    var selects = functions.Any(function => RunsValue(function) || CallsSlot(function));
    foreach (var (global, file, value) in this._initialized) {
      if (global.Initializer is null || IrTree.Nodes(global.Initializer).OfType<IrCall>().FirstOrDefault(call => impure.Contains(call.Function) || selects && this.MayTouch(impure, functions, call)) is not { } call)
        continue;

      path = file;
      this.Report(new UnsupportedException(value!, this._initials.TryGetValue(call.Function, out var initial)
        ? $"an initializer of {initial.Field} that needs a function of its own and reads or writes a static field"
        : $"an initializer that calls {call.Function}, which reads or writes a static field"));
    }
  }

  /// <summary>Whether a call may read or write a static field; a function value that is only kept is harmless.</summary>
  private bool MayTouch(HashSet<string> impure, IReadOnlyList<IrFunction> functions, IrCall call) {
    var block = new IrBlock([new IrExprStmt(call)]);
    return this.Reached(functions, block, this.Reached(functions, block).Any(RunsValue)).Any(function => impure.Contains(function.Name));
  }

  /// <summary>Whether a function runs a function value: it calls one, or hands one to an operation on a sequence.</summary>
  private static bool RunsValue(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrInvoke || node is IrSequence sequence && sequence.Arguments.Any(argument => argument.Type.Signature is not null));

  /// <summary>Whether a function calls a method that the object selects, the <c>Dispose</c> of a resource among them.</summary>
  private static bool CallsSlot(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrMethodCall { Kind: IrMethodCallKind.Virtual or IrMethodCallKind.Interface }) || Disposed(function.Body).Any();

  /// <summary>
  /// The global a name or a member access reads, <c>field</c> or <c>Class.field</c>, or
  /// <see langword="null"/> when it reads none. A field whose initializer is not lowered yet is one
  /// declared after the initializer being lowered, or that initializer's own field.
  /// </summary>
  private IrGlobal? GlobalOf(ExpressionSyntax expression) {
    if (model.GetSymbolInfo(expression).Symbol is not { } field || !this._stateFields.Contains(field))
      return null;

    return this._globals.TryGetValue(field, out var global) || this.TableOfAnotherClass(field, out global)
      ? global
      : throw new UnsupportedException(expression, $"an initializer that reads the field {field.Name}, which is not initialised before it");
  }

}
