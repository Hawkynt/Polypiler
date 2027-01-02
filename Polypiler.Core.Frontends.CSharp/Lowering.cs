using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Lowers one bound syntax tree, or the parts of one class in several, to IR. Everything is taken from the semantic model: the types the
/// compiler chose, the conversions it inserted and the constants it folded. A construct outside the
/// subset ends the method it stands in with one diagnostic; nothing is guessed.
/// </summary>
internal sealed partial class Lowering(string path, BoundModel model) {

  /// <summary>C#'s <c>char</c>: a UTF-16 code unit that the IR keeps apart from <c>ushort</c> (ADR 0011).</summary>
  internal static readonly IrType CharType = IrType.U16.As(IrLogicalType.Char);

  /// <summary>
  /// The methods of the class that stand for an operation of the IR, by their names: a call of one is
  /// that operation, and the method itself is no function of the module. A library of Polypiler's own
  /// names this way an operation C# has no method for, and gives it a body that computes it in .NET.
  /// </summary>
  public IReadOnlyDictionary<string, IrIntrinsicOp> Intrinsics { get; init; } = new Dictionary<string, IrIntrinsicOp>();

  private readonly List<Diagnostic> _diagnostics = [];
  private readonly Dictionary<ISymbol, IrLocal> _variables = new(SymbolEqualityComparer.Default);
  private readonly List<IrLocal> _locals = [];
  private readonly Dictionary<ISymbol, IrModuleConst> _constants = new(SymbolEqualityComparer.Default);
  private readonly HashSet<string> _read = [];
  private INamedTypeSymbol? _class;

  public ImportResult Run(CompilationUnitSyntax root) => this.Run([(path, model, root)]);

  /// <summary>
  /// Lowers the static classes the files declare, whole or in <c>partial</c> parts, or their types alone, to one module: the
  /// constants of every part first, so that a method may read a constant of another file, then the
  /// methods in file order. Each part is read with the semantic model of its own tree, and a
  /// diagnostic names the file it stands in.
  /// </summary>
  public ImportResult Run(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (node, what) in this.Missing)
      this.Report(new UnsupportedException(node, what));

    var functions = new List<IrFunction>();
    var classes = new List<(string Path, BoundModel Model, ClassDeclarationSyntax Type)>();
    var structs = new List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)>();
    var objects = new List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)>();
    var enums = new List<(string Path, BoundModel Model, EnumDeclarationSyntax Type)>();
    foreach (var part in parts) {
      path = part.Path;
      model = part.Model;
      try {
        var found = new List<TypeDeclarationSyntax>();
        var named = new List<EnumDeclarationSyntax>();
        var declared = this.StaticClasses(part.Root, found, named);
        structs.AddRange(found.Where(IsStruct).Select(declaration => (part.Path, part.Model, declaration)));
        objects.AddRange(found.Where(IsClass).Select(declaration => (part.Path, part.Model, declaration)));
        enums.AddRange(named.Select(declaration => (part.Path, part.Model, declaration)));
        classes.AddRange(declared.Select(type => (part.Path, part.Model, type)));
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    objects.RemoveAll(part => !StandsForItsClass(part));
    classes = this.HostLast(classes);
    var alone = this._class is null && this._diagnostics.Count == 0 ? this.TypeModule(parts) : "";
    this.HoldStructs(structs, objects);
    this.NameNestedTypes([
      .. structs.Concat(objects).Select(part => part.Model.GetDeclaredSymbol(part.Type)!), .. enums.Select(part => part.Model.GetDeclaredSymbol(part.Type)!)
    ]);
    this.FindShared(parts);
    this.FindStaticConstructors(parts);
    var name = this._class?.Name ?? alone;
    this.FindTuples(parts);
    this.DeclareEnums(enums);
    this.FindStackedStructs(parts, structs);
    this.DeclareStructs([.. structs.Where(part => !this.IsCursor(part))]);
    this.DeclareClasses(objects);
    this.DeclareCursors(structs, parts);
    // A delegate type beside the class is checked once the types it may name are declared.
    foreach (var (file, semantics, declared) in this._delegates) {
      (path, model) = (file, semantics);
      try {
        this.DelegateDeclaration(declared);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    this.NameStructMembers();
    this.FindStaticGetters(classes);
    List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> owners = [.. this._structParts, .. classes.Select(part => (part.Path, part.Model, (TypeDeclarationSyntax)part.Type))];
    this.DeclareOverloads(owners);
    this.FindWrittenArrays(parts);
    this.FindWholeTables(parts);
    this.FindHandedOnTables(parts);
    this.FindWalkedParameters(parts);
    this.FindNullTexts(parts);
    this.FindNullArrays(parts);
    foreach (var (file, semantics, type) in owners) {
      path = file;
      model = semantics;
      foreach (var member in type.Members) {
        try {
          if (IsStruct(type) && !IsShared(member))
            continue;

          if (member is FieldDeclarationSyntax field)
            this.Field(field);
          else if (member is PropertyDeclarationSyntax property && !this.IsGetter(semantics.GetDeclaredSymbol(property)!))
            this.ConstantProperty(property);
        } catch (UnsupportedException unsupported) {
          this.Report(unsupported);
        }
      }
    }

    this.RefuseNullTexts();
    this.ClassConstants();
    this.Globals();
    this.DeclareForeign(classes);
    foreach (var (file, semantics, type) in classes) {
      path = file;
      model = semantics;
      foreach (var member in type.Members.Where(member => member is not FieldDeclarationSyntax && !(member is PropertyDeclarationSyntax property && !this.IsGetter(semantics.GetDeclaredSymbol(property)!)) && !IsStruct(member) && !IsClass(member) && !IsStaticClass(member) && !IsEnumDeclaration(member) && !IsStaticConstructor(member))) {
        try {
          if (member is DelegateDeclarationSyntax delegateType) {
            this.DelegateDeclaration(delegateType);
            continue;
          }

          if (member is PropertyDeclarationSyntax computed) {
            functions.Add(this.StaticGetter(computed));
            functions.AddRange(this.LiftedFunctions());
            continue;
          }

          if (member is not MethodDeclarationSyntax method)
            throw new UnsupportedException(member, "a class member other than a static method or a constant");

          if (this.Intrinsics.ContainsKey(method.Identifier.Text) || IsForeignDeclaration(method))
            continue;

          if (method.TypeParameterList is not null) {
            this.Generic(method);
            continue;
          }

          functions.Add(this.Method(method));
          functions.AddRange(this.LiftedFunctions());
        } catch (UnsupportedException unsupported) {
          this.Report(unsupported);
        }
      }
    }

    functions.AddRange(this.ShownState());
    functions.AddRange(this.StructConstants());
    functions.AddRange(this.StructFunctions());
    functions.AddRange(this.StructMakers());
    functions.AddRange(this.StructOperatorBodies());
    functions.AddRange(this.ClassBodies());
    functions.AddRange(this.StaticConstructors());
    functions.AddRange(this._initials.Values.Select(initial => initial.Function));
    functions.AddRange(this.LiftedFunctions());
    functions.AddRange(this.DisposableSignature());
    functions.AddRange(this._added.Values);
    functions = this.Instantiations(functions);
    functions.AddRange(this._tupleMakers);
    functions.AddRange(this.OwnEqualities());
    if (this._diagnostics.Count == 0)
      this.RequireTypes(parts);
    if (this._diagnostics.Count == 0 && this._structConstants.Count > 0)
      functions = this.WithConstants(name, functions);
    if (this._diagnostics.Count == 0)
      this.CheckInitializers(name, functions);
    if (this._diagnostics.Count == 0)
      functions = this.CheckStaticConstructors(name, functions);
    if (this._diagnostics.Count == 0)
      this.CheckWhenAll(name, functions);

    var module = new IrModule(name, functions, [.. this._constants.Values, .. this.TupleColumns, .. this._literals.Values]) {
      Initializer = this._initializer, Types = [.. this._types], Globals = [.. this._initialized.Select(entry => entry.Global)],
      Caveats = [.. this._cultureImplied ? [CSharpFrontend.InvariantCulture] : (string[])[], .. this._declaresException ? [CSharpFrontend.ExceptionClass] : (string[])[], .. this._rents ? [CSharpFrontend.RentedArray] : (string[])[], .. this._disposesBuffers ? [CSharpFrontend.DisposedStream] : (string[])[], .. parts.Any(part => StreamClasses.Declares(part.Root)) ? [CSharpFrontend.MemoryStream] : (string[])[]],
      ForeignFunctions = this.ForeignFunctions, ScopeFunctions = this.ScopeFunctions(functions)
    };
    if (this._namesListInterface)
      module = module with { Caveats = [.. module.Caveats, CSharpFrontend.ListInterface] };
    if (parts.Any(part => TimeSource.Declares(part.Root)))
      module = module with { Caveats = [.. module.Caveats, CSharpFrontend.DateTime] };
    if (this._asksForNoText)
      module = module with { Caveats = [.. module.Caveats, CSharpFrontend.NullText] };
    if (this._sortsByComparison)
      module = module with { Caveats = [.. module.Caveats, CSharpFrontend.Sort] };
    if (this._hidesMethod)
      module = module with { Caveats = [.. module.Caveats, CSharpFrontend.MethodByReference] };
    if (this._diagnostics.Count == 0)
      this.Constructed(module);

    return this._diagnostics.Count > 0 ? new(null, this._diagnostics) : new(module, this._diagnostics);
  }

  /// <summary>
  /// A field is a constant of the module - a <c>const</c>, or a <c>static readonly</c> whose
  /// initializer is a constant or, for an array that is only read, a list of constants - or state,
  /// which <see cref="State"/> takes note of. An attribute such as <c>[ThreadStatic]</c> and a
  /// modifier such as <c>volatile</c> say something about threads, which the module does not have.
  /// </summary>
  private void Field(FieldDeclarationSyntax field) {
    var constant = field.Modifiers.Any(SyntaxKind.ConstKeyword);
    foreach (var modifier in field.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword
          or SyntaxKind.ConstKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.UnsafeKeyword))
        throw new UnsupportedException(field, modifier.Text);

    if (field.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on a field");

    foreach (var variable in field.Declaration.Variables) {
      var symbol = (IFieldSymbol)model.GetDeclaredSymbol(variable)!;
      if (this.IsTupleTable(field, variable, symbol))
        continue;

      var type = IsGrid(symbol.Type) ? this.GridType(field, variable, symbol) : this.Map(symbol.Type, field.Declaration.Type);
      if (!constant && this.IsState(field, variable, symbol)) {
        this.State(variable, variable.Initializer?.Value, symbol, type, field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword), false);
        continue;
      }

      if ((type.Element ?? type).IsStruct)
        throw new UnsupportedException(variable, $"a constant of the type {type}");

      if (variable.Initializer is null)
        throw new UnsupportedException(variable, "a field without an initializer");

      var initializer = variable.Initializer.Value;
      if ((type.Element ?? type).IsString) {
        var texts = type.IsArray ? this.ArrayOf(type, initializer).Arguments : [this.Value(initializer)];
        if (texts.FirstOrDefault(text => text is not IrStrConst) is { } computed)
          throw new UnsupportedException(initializer, "a field initializer that is not a constant");

        this._constants[symbol] = IrModuleConst.OfStrings(this.BaseName(symbol), type, [.. texts.Select(text => ((IrStrConst)text).Value)]);
        continue;
      }

      var values = type.IsArray
        ? this.ArrayOf(type, initializer).Arguments
        : [this.Value(initializer)];
      var mutable = values.FirstOrDefault(value => value is not IrConst);
      if (mutable is not null)
        throw new UnsupportedException(initializer, "a field initializer that is not a constant");

      this._constants[symbol] = new IrModuleConst(this.BaseName(symbol), type, values.Select(value => ((IrConst)value).Value).ToList());
    }
  }

  /// <summary>
  /// The array an initializer builds: <c>new T[] { … }</c>, <c>new[] { … }</c>, <c>{ … }</c> or
  /// <c>[ … ]</c>, with every element converted to the element type.
  /// </summary>
  private IrIntrinsic ArrayOf(IrType type, ExpressionSyntax initializer) {
    if ((Utf8Copy(initializer) ?? Decoded(model, initializer)) is { } bytes)
      return BytesOf(type, bytes);

    IEnumerable<ExpressionSyntax> elements = initializer switch {
      InitializerExpressionSyntax list => Cells(list),
      ArrayCreationExpressionSyntax { Initializer: { } list } => Cells(list),
      ImplicitArrayCreationExpressionSyntax creation => Cells(creation.Initializer),
      StackAllocArrayCreationExpressionSyntax { Initializer: { } list } => list.Expressions,
      ImplicitStackAllocArrayCreationExpressionSyntax creation => creation.Initializer.Expressions,
      CollectionExpressionSyntax collection => collection.Elements.Select(element
        => element is ExpressionElementSyntax single ? single.Expression : throw new UnsupportedException(element, element.Kind().ToString())),
      _ => throw new UnsupportedException(initializer, "an array initializer that is not a list of elements")
    };
    return new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, elements.Select(element => InArray(Convert(this.Value(element), type.Element!), type.Element!)).ToList());
  }

  /// <summary>What the source uses of a type of .NET that a module can declare itself, but not with that member (#4206).</summary>
  public IReadOnlyList<(SyntaxNode Node, string What)> Missing { get; init; } = [];

  private void Report(UnsupportedException unsupported) {
    var position = unsupported.Node.GetLocation().GetLineSpan().StartLinePosition;
    this._diagnostics.Add(CSharpFrontend.UnsupportedDescriptor.At(
      $"'{unsupported.What}' is not supported yet",
      unsupported.Node.SyntaxTree.FilePath,
      position.Line + 1,
      position.Character + 1));
  }

  private IrFunction Method(MethodDeclarationSyntax method) {
    NoAwaitUsing(method);
    foreach (var modifier in method.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.UnsafeKeyword or SyntaxKind.AsyncKeyword))
        throw new UnsupportedException(method, modifier.Text);

    var symbol = model.GetDeclaredSymbol(method)!;
    var name = symbol.IsGenericMethod ? IrGenerics.Mangle(this.BaseName(symbol), symbol.TypeArguments.Select(argument => this.Map(argument, method))) : this.NameOf(symbol);
    var function = this.Function(name, this.IsPublic(symbol), symbol, method, method.ParameterList.Parameters, null, null, method.Body, method.ExpressionBody?.Expression);
    return function with { OverloadOf = this._overloads.GetValueOrDefault(symbol).OverloadOf };
  }

  /// <summary>Forgets the function lowered last, before one of a name and with a receiver, if any, is lowered.</summary>
  private void Begin(string name, IrLocal? receiver) {
    this._variables.Clear();
    this._elements.Clear();
    this._locals.Clear();
    this._stepped.Clear();
    this._parts.Clear();
    this._read.Clear();
    this._nested.Clear();
    this._localBase = 0;
    this._function = name;
    this._receiver = receiver;
    this._bound.Clear();
    this._heldNames.Clear();
    this._lookups.Clear();
  }

  /// <summary>
  /// Refuses a variable with the name of a constant the function reads: in the generated module a constant is
  /// a name of the module, which the variable would hide from the function.
  /// </summary>
  private void RefuseHiding(SyntaxNode node, IEnumerable<IrLocal> parameters) {
    var hiding = parameters.Concat(this._locals).Concat(this._nested).FirstOrDefault(variable => this._read.Contains(variable.Name));
    if (hiding is not null)
      throw new UnsupportedException(node, $"a variable with the name of the field '{hiding.Name}' it is used next to");
  }

  /// <summary>
  /// A function: of the static class, or the body of a member of another class, which takes the
  /// receiver first and may begin with statements of its own - the chained constructor or the field
  /// initializers of a constructor.
  /// </summary>
  private IrFunction Function(
    string name, bool isPublic, IMethodSymbol symbol, SyntaxNode node, IEnumerable<ParameterSyntax> declared,
    IrLocal? receiver, Func<List<IrStmt>>? prologue, BlockSyntax? block, ExpressionSyntax? expressionBody) {
    this.Begin(name, receiver);
    RefuseSkipLocalsInit(node);
    this.RefuseUnordered(node, symbol);
    RefuseTruthSpans(symbol, node);
    var returnType = symbol.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ? this._making?.Type ?? IrType.Void : this.Map(symbol.ReturnType, node is MethodDeclarationSyntax method ? method.ReturnType : node);
    var parameters = receiver is null ? new List<IrLocal>() : [receiver];
    var syntax = declared.ToList();
    var defaults = new List<IrExpr>();
    var handed = new List<IrLocal>();
    for (var index = 0; index < symbol.Parameters.Length; ++index) {
      var parameterSymbol = symbol.Parameters[index];
      if (index < syntax.Count) {
        var parameter = syntax[index];
        if (PassingOf(parameter) is [var passing, ..] && !IsListed(parameterSymbol) && !this.TakesByReference(symbol, receiver, parameter))
          throw new UnsupportedException(parameter, passing.Text);

        this.RefuseGivenByField(parameterSymbol, parameter, (SyntaxNode?)block ?? expressionBody);

        if (parameterSymbol.IsOptional)
          Declare(defaults, this.DefaultOf(parameterSymbol, (SyntaxNode?)parameter.Default ?? parameter));
      }

      if (this.HandedCursor(parameterSymbol) is { } cursor) {
        handed.AddRange(this.HandedFields(cursor, parameterSymbol, node, handed));
        continue;
      }

      if (this.IsWalked(parameterSymbol)) {
        parameters.AddRange(this.WalkedParameter(parameterSymbol, node));
        continue;
      }

      var variable = new IrLocal(parameterSymbol.Name, this.Map(parameterSymbol.Type, index < syntax.Count ? syntax[index] : node)) { Mode = ModeOf(parameterSymbol.RefKind) };
      this._variables[parameterSymbol] = variable;
      parameters.Add(variable);
    }

    // The fields of a cursor are read behind the arguments, as C# passes where it is.
    if (handed.Count > 0) {
      parameters.AddRange(handed);
      defaults.Clear();
    }

    var statements = prologue?.Invoke() ?? [];
    if (block is not null) {
      statements.AddRange(this.Block(block).Statements);
    } else if (expressionBody is not null) {
      if ((returnType.IsAsync ? returnType.Element : returnType) != IrType.Void)
        this.Return(expressionBody, statements);
      else if (!this.IsFirstValue(expressionBody, statements))
        this.Effect(expressionBody, statements);
    }

    this.RefuseHiding(node, parameters);
    this.DeclareBound(statements, node);
    this._receiver = null;
    // No call reaches the defaults of an explicit implementation, which is called through its interface.
    var function = new IrFunction(name, isPublic, returnType, parameters, this._locals.ToList(), new IrBlock(statements)) {
      Defaults = symbol.ExplicitInterfaceImplementations.IsEmpty ? defaults : []
    };
    RefuseDangling(function, node);
    return function;
  }

  private IrType Map(ITypeSymbol? type, SyntaxNode node) {
    type = model.Close(type);
    if (this.Open(type, node) is { } open)
      return open;
    if (this.OptionalType(type, node) is { } optional)
      return optional;

    switch (type?.SpecialType) {
      case SpecialType.System_SByte:
        return IrType.I8;
      case SpecialType.System_Byte:
        return IrType.U8;
      case SpecialType.System_Int16:
        return IrType.I16;
      case SpecialType.System_UInt16:
        return IrType.U16;
      case SpecialType.System_Char:
        return CharType;
      case SpecialType.System_Int32:
        return IrType.I32;
      case SpecialType.System_UInt32:
        return IrType.U32;
      case SpecialType.System_Int64:
        return IrType.I64;
      case SpecialType.System_UInt64:
        return IrType.U64;
      case SpecialType.System_Single:
        return IrType.F32;
      case SpecialType.System_Double:
        return IrType.F64;
      case SpecialType.System_Boolean:
        return IrType.Bool;
      case SpecialType.System_Void:
        return IrType.Void;
      case SpecialType.System_String:
        return IrType.String;
    }

    if (this.PointerType(type, node) is { } pointer)
      return pointer;

    if (IsTruthSpan(type))
      return IrType.Array(IrType.Bool);

    if (this.ViewType(type, node) is { } view)
      return view;

    if (this.CollectionType(type, node) is { } collection)
      return collection;

    if (IsMemoryStream(type))
      return _bytes;

    if (this.SequenceType(type, node) is { } sequence)
      return sequence;

    if (this.AsyncType(type, node) is { } async)
      return async;

    if (type is INamedTypeSymbol stacked && this._cursors.ContainsKey(stacked))
      throw new UnsupportedException(node, $"{this._cursors[stacked].Described} as a value");

    if (type is INamedTypeSymbol named && this._structs.TryGetValue(named, out var declared))
      return IrType.Struct(declared);

    if (this.TupleType(type, node) is { } tuple)
      return tuple;

    if (this.EnumOf(type) is { } enumerated)
      return enumerated.Type;

    if (this.ReferenceOf(type) is { } reference)
      return reference;

    if (this.FunctionType(type, node) is { } function)
      return function;

    if (type is IArrayTypeSymbol { Rank: 1 } array) {
      var element = this.Map(array.ElementType, node);
      if (element.IsNumeric || element == IrType.Bool || element.IsStruct || element.IsString || element.IsFunction || this.IsStandIn(element) || IsRow(element) || this.IsObjectOfSource(element))
        return IrType.Array(element);
    }

    if (IsException(type))
      throw new UnsupportedException(node, $"the library exception class {type!.Name}");

    throw new UnsupportedException(node, type?.ToDisplayString() ?? node.Kind().ToString());
  }

  private IrBlock Block(BlockSyntax block) {
    if (block.Statements.OfType<LocalFunctionStatementSyntax>().ToList() is { Count: > 0 } functions)
      return this.BlockWithFunctions(block, functions);

    var statements = new List<IrStmt>();
    this.Statements(block.Statements, statements);
    return new IrBlock(statements);
  }

  private IrBlock Body(StatementSyntax statement) {
    if (statement is BlockSyntax block)
      return this.Block(block);

    var statements = new List<IrStmt>();
    this.Statement(statement, statements);
    return new IrBlock(statements);
  }

  /// <summary>A statement as it is; a loop or a <c>switch</c> comes here through <see cref="Statement(StatementSyntax, List{IrStmt})"/>, which knows the jumps out of it.</summary>
  private void Own(StatementSyntax statement, List<IrStmt> into) {
    if (statement switch { IfStatementSyntax { Condition: var condition } => condition, SwitchStatementSyntax { Expression: var selected } => selected, _ => null } is { } first)
      this.StepsInFront(first, into);

    if (statement is CommonForEachStatementSyntax { Expression: var walked })
      this.StepsInFront(walked, into);

    switch (statement) {
      case BlockSyntax block:
        into.Add(this.Block(block));
        break;
      case CheckedStatementSyntax context:
        into.Add(this.Block(context.Block));
        break;
      case LocalDeclarationStatementSyntax declaration:
        this.LocalDeclaration(declaration, into, null);
        break;
      case ExpressionStatementSyntax expression when this.IsFirstValue(expression.Expression, into):
        break;
      case ExpressionStatementSyntax expression:
        this.Effect(expression.Expression, into);
        break;
      case IfStatementSyntax conditional when this.TryGetIf(conditional, into):
        break;
      case IfStatementSyntax conditional when this.PatternIf(conditional, into):
        break;
      case IfStatementSyntax conditional:
        into.Add(new IrIf(
          this.Value(conditional.Condition),
          this.Body(conditional.Statement),
          conditional.Else is null ? null : this.Body(conditional.Else.Statement)));
        break;
      case WhileStatementSyntax loop:
        into.Add(this.While(loop));
        break;
      case DoStatementSyntax loop:
        into.Add(this.DoWhile(loop));
        break;
      case ForStatementSyntax loop:
        into.Add(this.For(loop));
        break;
      case CommonForEachStatementSyntax loop when this.TupleTableForEach(loop) is { } entries:
        into.Add(entries);
        break;
      case ForEachStatementSyntax loop when IsGrid(model.GetTypeInfo(loop.Expression).Type):
        into.Add(this.ForEach(loop));
        break;
      case ForEachStatementSyntax loop:
        into.Add(this.CollectionForEach(loop) ?? this.SequenceForEach(loop) ?? this.ForEach(loop));
        break;
      case ForEachVariableStatementSyntax loop when this.CollectionForEach(loop) is { } deconstructed:
        into.Add(deconstructed);
        break;
      case ForEachVariableStatementSyntax loop when this.IsTupleLoop(loop):
        into.Add(this.ForEach(loop));
        break;
      case SwitchStatementSyntax choice:
        this.Switch(choice, into);
        break;
      case EmptyStatementSyntax:
        break;
      case BreakStatementSyntax:
        this.Break(into);
        break;
      case ContinueStatementSyntax next:
        this.Continue(next, into);
        break;
      case GotoStatementSyntax jump:
        this.Goto(jump, into);
        break;
      case ReturnStatementSyntax result:
        this.NoSequenceReturn(result);
        if (result.Expression is { } returned)
          this.Return(returned, into);
        else
          into.Add(new IrReturn(this._making is null ? null : this.Made()));

        break;
      default:
        if (!this.ExceptionStatement(statement, into) && !this.ResourceStatement(statement, into) && !this.SequenceStatement(statement, into) && !this.PointerStatement(statement, into))
          throw new UnsupportedException(statement, statement.Kind().ToString());

        break;
    }
  }

  /// <summary>A <c>for</c> becomes a block holding its initializers and the loop.</summary>
  private IrBlock For(ForStatementSyntax loop) {
    var outer = new List<IrStmt>();
    if (loop.Declaration is not null)
      this.Declaration(loop.Declaration, outer, null);

    foreach (var initializer in loop.Initializers)
      this.Effect(initializer, outer);

    var condition = loop.Condition is null ? new IrConst(IrType.Bool, 1) : this.Value(loop.Condition);
    var body = this.Body(loop.Statement);
    var step = new List<IrStmt>();
    foreach (var incrementor in loop.Incrementors)
      this.Effect(incrementor, step);

    outer.Add(this.StepsReference(loop) ? ReferenceLoop(condition, body, step) : Loop(condition, body, step, loop.Statement));
    return new IrBlock(outer);
  }

  /// <summary>
  /// A <c>foreach</c> over an array becomes a counted loop: the array is evaluated once, every pass
  /// reads one element into the iteration variable, converted as the source says, and the counter
  /// advances after the pass. By reference, the iteration variable is the element itself.
  /// </summary>
  private IrBlock ForEach(CommonForEachStatementSyntax loop) {
    var outer = new List<IrStmt>();
    // The compiler converts the collection to IEnumerable; the loop is over the array itself, which a
    // variable of its own holds where the body gives the one it is read from another value (#4051).
    var moving = this._moving;
    // So may a field of a cursor, which is a variable, too (#4446).
    this._moving = [.. moving, .. this.MovedBy(loop.Statement), .. this.CursorFieldsIn(loop.Expression)];
    var array = this.Once(this.Read(loop.Expression), outer);
    this._moving = moving;
    var index = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    outer.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));

    // Over a string the loop reads code units, as C# enumerates a string.
    IrExpr read = array.Type.IsString ? Str(IrIntrinsicOp.StrCodeUnitAt, CharType, array, new IrLocalRef(index)) : new IrArrayLoad(array, new IrLocalRef(index));
    var pass = new List<IrStmt>();
    if (loop is ForEachStatementSyntax single) {
      var symbol = model.GetDeclaredSymbol(single)!;
      if (symbol.RefKind != RefKind.None)
        // A loop by reference has no variable: its name is the element, which a copy would leave as it was (#4442).
        // Only a span has one, so what is read is never a code unit of a string.
        this._elements[symbol] = (IrArrayLoad)read;
      else {
        var item = this.Local(symbol.Name, this.Map(symbol.Type, single.Type));
        this._variables[symbol] = item;
        pass.Add(new IrDeclare(item, this.Converted(read, item.Type, this.IsChecked(loop))));
      }
    } else {
      var element = this.Local($"$t{this._localBase + this._locals.Count}", read.Type);
      pass.Add(new IrDeclare(element, read));
      this.DeconstructElement((ForEachVariableStatementSyntax)loop, element, pass);
    }

    var body = new IrBlock([.. pass, .. this.Body(loop.Statement).Statements]);
    IrExpr length = array.Type.IsString ? Str(IrIntrinsicOp.StrLength, IrType.I32, array)
      : array.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [array])
      : new IrArrayLength(array);
    var condition = new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), length);
    IrStmt advance = new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)));
    outer.Add(Loop(condition, body, [advance], loop.Statement));
    return new IrBlock(outer);
  }

  /// <summary>The variables a statement writes, itself or by a local function or a lambda expression that may run inside it.</summary>
  private IEnumerable<IrLocal> MovedBy(StatementSyntax statement) => this.MovedBy(statement, statement);

  /// <summary>The variables the statements of a list from one to another write.</summary>
  private IEnumerable<IrLocal> MovedBy(StatementSyntax first, StatementSyntax last) {
    var written = model.Inner.AnalyzeDataFlow(first, last)!.WrittenInside.AsEnumerable();
    if (first.Parent!.DescendantNodes(TextSpan.FromBounds(first.SpanStart, last.Span.End)).Any(node => node is InvocationExpressionSyntax))
      written = written.Concat(first.Ancestors().OfType<MemberDeclarationSyntax>().First().DescendantNodes()
        .Select(node => node switch {
          LocalFunctionStatementSyntax function => model.Inner.AnalyzeDataFlow(function),
          AnonymousFunctionExpressionSyntax lambda => model.Inner.AnalyzeDataFlow(lambda),
          _ => null
        }).OfType<DataFlowAnalysis>().SelectMany(flow => flow.WrittenInside));

    return written.Select(symbol => this._variables.GetValueOrDefault(model.Close(symbol)!)).OfType<IrLocal>();
  }

  /// <summary>
  /// The loop for a body and the step that follows every pass. Without a <c>continue</c> that is a
  /// <c>while</c> whose body ends with the step; a <c>continue</c> must not skip the step, so a loop
  /// that has one keeps body and step apart.
  /// </summary>
  private static IrStmt Loop(IrExpr condition, IrBlock body, List<IrStmt> step, StatementSyntax source) {
    var continues = source
      .DescendantNodesAndSelf(node => node is not (WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax))
      .Any(node => node is ContinueStatementSyntax) || JumpsToTheEnd(source);
    return continues
      ? new IrFor(condition, body, new IrBlock(step))
      : new IrWhile(condition, new IrBlock([.. body.Statements, .. step]));
  }

  /// <summary>
  /// A <c>switch</c> on an integer with constant labels. C# has one scope for all sections, the IR one
  /// per section, so a local declared in a section is declared in front of the switch instead and the
  /// declaration becomes an assignment. Those declarations and the switch then share a block, which
  /// is the scope the switch had: the next switch may declare the same names.
  /// </summary>
  private void Switch(SwitchStatementSyntax choice, List<IrStmt> into) {
    // A tuple is tested part by part, so it is no value.
    var isTuple = Bare(choice.Expression) is TupleExpressionSyntax;
    var value = isTuple ? null : this.Value(choice.Expression);
    var before = new List<IrStmt>();
    var isPattern = isTuple || choice.Sections.Any(section => section.Labels.Any(label => label is CasePatternSwitchLabelSyntax));
    var byPosition = isPattern || value!.Type.IsString;
    if (isPattern)
      value = this.PatternSelector(choice, value, before);
    else if (byPosition)
      value = this.StringSelector(choice, value!, before);
    else if (!value!.Type.IsInteger)
      throw new UnsupportedException(choice.Expression, $"a switch on the type {value.Type}");

    var sections = new List<IrSwitchSection>();
    var shared = new List<IrStmt>();
    foreach (var section in choice.Sections) {
      var labels = new List<long>();
      var isDefault = false;
      foreach (var label in section.Labels)
        switch (label) {
          case DefaultSwitchLabelSyntax:
            isDefault = true;
            break;
          // A section of a switch on a string or with a pattern is chosen by its position, which the selector computed.
          case CaseSwitchLabelSyntax or CasePatternSwitchLabelSyntax when byPosition:
            if (labels.Count == 0)
              labels.Add(sections.Count);

            break;
          default:
            labels.Add(((IrConst)this.Value(((CaseSwitchLabelSyntax)label).Value)).Value);
            break;
        }

      var body = new List<IrStmt>();
      this.Listed(section.Statements, section.Statements.Count, body, shared);
      sections.Add(new IrSwitchSection(labels, isDefault, new IrBlock(body)));
    }

    IrStmt lowered = this.Chained(choice, value!, sections, before);
    into.Add(shared.Count == 0 && before.Count == 0 ? lowered : new IrBlock([.. shared, .. before, lowered]));
  }

  /// <summary>
  /// A declaration statement. A <c>const</c> declares nothing: the compiler has folded every use of
  /// it, and its type only has to be one of the subset.
  /// </summary>
  private void LocalDeclaration(LocalDeclarationStatementSyntax declaration, List<IrStmt> into, List<IrStmt>? scope) {
    if (declaration.IsConst) {
      this.Map(model.GetTypeInfo(declaration.Declaration.Type).Type, declaration.Declaration.Type);
      return;
    }

    var first = declaration.GetFirstToken();
    if (first != declaration.Declaration.GetFirstToken() && !(first.IsKind(SyntaxKind.UsingKeyword) && this.DeclaresBuffers(declaration.Declaration)))
      throw new UnsupportedException(declaration, first.Text);

    if (scope is null && this.Paired(declaration.Declaration, into))
      return;

    this.Declaration(declaration.Declaration, into, scope);
  }

  /// <summary>
  /// Declares locals. With a <paramref name="scope"/> the declarations go there, in front of the
  /// statement being lowered, and the initializers stay in place as assignments.
  /// </summary>
  private void Declaration(VariableDeclarationSyntax declaration, List<IrStmt> into, List<IrStmt>? scope) {
    // Any other resource of a using is a scope of its own.
    if (declaration.Parent is UsingStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 })
      this.EndOfBuffers(declaration);

    foreach (var variable in declaration.Variables) {
      var symbol = (ILocalSymbol)model.GetDeclaredSymbol(variable)!;
      if (symbol.Type is INamedTypeSymbol stacked && this._cursors.TryGetValue(stacked, out var cursor)) {
        this.CursorDeclaration(cursor, variable, into, scope);
        continue;
      }

      if (symbol.IsRef) {
        this.ReferenceDeclaration(symbol, variable, into);
        continue;
      }

      var local = this.Local(symbol.Name, IsGrid(symbol.Type) ? this.GridPlace(symbol, (IArrayTypeSymbol)symbol.Type, variable, declaration.Type) : this.Map(symbol.Type, declaration.Type));
      IrExpr? initializer = null;
      IrExpr? standing = null;
      List<IrStmt> after = [];
      List<ExpressionSyntax> behind = [];
      if (variable.Initializer?.Value is InitializerExpressionSyntax list)
        initializer = this.ArrayOf(local.Type, list);
      else if (variable.Initializer is { } given) {
        this.StepsInFront(given.Value, into, behind);
        (initializer, after) = this.Initialized(given.Value, into, local);
      } else
        standing = this.BesideJumps(declaration, local.Type) ?? (local.Type.IsStruct && this.IsFilledByFields(variable, symbol) ? this.Defaulted(local.Type, declaration) : null);

      this._variables[symbol] = local;
      if (scope is null) {
        into.Add(new IrDeclare(local, initializer ?? standing));
      } else {
        scope.Add(new IrDeclare(local, standing));
        if (initializer is not null)
          into.Add(new IrAssign(local, initializer));
      }

      into.AddRange(after);
      this.StepsBehind(behind, into);
    }
  }

  private IrLocal Local(string name, IrType type) {
    var local = new IrLocal(name, type);
    this._locals.Add(local);
    return local;
  }

  /// <summary>Lowers an expression that stands as a statement: an assignment, a step or a call.</summary>
  private void Effect(ExpressionSyntax expression, List<IrStmt> into) {
    // A step that is the whole statement has no value to keep, but what it steps may hold others.
    var behind = new List<ExpressionSyntax>();
    this.StepsInFront(StepOf(expression) ?? expression, into, behind);
    this.OwnEffect(expression, into);
    this.StepsBehind(behind, into);
  }

  /// <summary>Lowers such an expression without the steps that stand in front of it and behind it.</summary>
  private void OwnEffect(ExpressionSyntax expression, List<IrStmt> into) {
    switch (expression) {
      case AssignmentExpressionSyntax when this.Paired(expression, into):
        break;
      case AssignmentExpressionSyntax when this.Deconstruction(expression, into):
        break;
      case AssignmentExpressionSyntax discard when this.Discard(discard, into):
        break;
      case AssignmentExpressionSyntax assignment:
        this.Assignment(assignment, into);
        break;
      // As a statement the compiler accepts no unary operator but the increment and the decrement.
      case PrefixUnaryExpressionSyntax step:
        this.Step(step.Operand, step.IsKind(SyntaxKind.PreIncrementExpression), into);
        break;
      case PostfixUnaryExpressionSyntax step:
        this.Step(step.Operand, step.IsKind(SyntaxKind.PostIncrementExpression), into);
        break;
      case InvocationExpressionSyntax sort when this.Sort(sort, into):
      case InvocationExpressionSyntax when this.Paired(expression, into):
        break;
      case InvocationExpressionSyntax invocation when this.ConsoleWriteLine(invocation, into) || this.LookupStatement(invocation, into):
        break;
      case InvocationExpressionSyntax invocation when this.ArgumentGuard(invocation, into) || this.NullGuard(invocation, into) || this.WholeArrayCopy(invocation, into) || this.ArrayResize(invocation, into) || this.Reversal(invocation, into) || this.Returned(invocation) || this.TruthFill(invocation, into) || this.TruthCopy(invocation, into) || this.PartFill(invocation, into) || this.Appending(invocation, into) || this.Removal(invocation, into) || this.BufferWrite(invocation, into) || this.EndianStore(invocation, into) || this.UnsafeBlock(invocation, into) || this.UnalignedStore(invocation, into):
        break;
      // The body of what returns nothing, "=> throw e".
      case ThrowExpressionSyntax thrown:
        into.Add(new IrThrow(this.Thrown(thrown.Expression)));
        break;
      case AwaitExpressionSyntax:
      case InvocationExpressionSyntax:
      case BaseObjectCreationExpressionSyntax when this.ClassOf(model.GetTypeInfo(expression).Type) is not null:
        into.Add(new IrExprStmt(this.Value(expression)));
        break;
      default:
        throw new UnsupportedException(expression, expression.Kind().ToString());
    }
  }

  /// <summary>Lowers <c>System.Console.WriteLine(string)</c> to <see cref="IrWriteLine"/>; other overloads are refused.</summary>
  private bool ConsoleWriteLine(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
        || method.Name != "WriteLine"
        || method.ContainingType.ToDisplayString() != "System.Console")
      return false;

    if (method.Parameters is not [{ Type.SpecialType: SpecialType.System_String }])
      throw new UnsupportedException(invocation, Member(method));

    var argument = invocation.ArgumentList.Arguments[0].Expression;
    var value = model.GetConstantValue(argument) is { HasValue: true, Value: null }
      ? new IrNull(IrType.String)
      : this.Natural(argument, IrType.String);
    into.Add(new IrWriteLine(value));
    return true;
  }

  private void Assignment(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    this.RefuseMulticast(assignment);
    if (this.PointerAssignment(assignment, into))
      return;

    if (assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)) {
      this.CoalesceAssignment(assignment, into);
      return;
    }

    if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)) {
      this.RefuseSecondName(assignment);
      if (this.Chain(assignment, into))
        return;

      var simple = this.Target(assignment.Left, into, false);
      // An object initializer is stored into a temporary first, where nothing but a variable is evaluated before it.
      var value = assignment.Left is IdentifierNameSyntax ? this.Initialized(assignment.Right, into).Value : this.Value(assignment.Right);
      into.Add(simple.Write(value));
      return;
    }

    var target = this.Target(assignment.Left, into, true);
    into.Add(target.Write(this.CompoundValue(assignment, target.Read())));
  }

  /// <summary>What <c>x op= v</c> stores: <c>x op v</c> converted to the type of <c>x</c>.</summary>
  /// <param name="assignment">The assignment.</param>
  /// <param name="current">What its target holds.</param>
  private IrExpr CompoundValue(AssignmentExpressionSyntax assignment, IrExpr current) {
    if (assignment.IsKind(SyntaxKind.AddAssignmentExpression) && current.Type.IsString) {
      var pieces = new List<IrExpr> { this.OrEmpty(current, assignment.Left) };
      this.Pieces(assignment.Right, pieces);
      return Concatenated(pieces);
    }

    if (model.GetSymbolInfo(assignment).Symbol is not IMethodSymbol operation)
      throw new UnsupportedException(assignment, assignment.Kind().ToString());

    if (this.OperatorAssigned(assignment, operation, current) is { } combinedByOperator)
      return combinedByOperator;

    var op = assignment.Kind() switch {
      SyntaxKind.AddAssignmentExpression => IrBinaryOp.Add,
      SyntaxKind.SubtractAssignmentExpression => IrBinaryOp.Subtract,
      SyntaxKind.MultiplyAssignmentExpression => IrBinaryOp.Multiply,
      SyntaxKind.DivideAssignmentExpression => IrBinaryOp.Divide,
      SyntaxKind.ModuloAssignmentExpression => IrBinaryOp.Remainder,
      SyntaxKind.AndAssignmentExpression => IrBinaryOp.And,
      SyntaxKind.OrAssignmentExpression => IrBinaryOp.Or,
      SyntaxKind.ExclusiveOrAssignmentExpression => IrBinaryOp.Xor,
      SyntaxKind.LeftShiftAssignmentExpression => IrBinaryOp.ShiftLeft,
      SyntaxKind.RightShiftAssignmentExpression => IrBinaryOp.ShiftRight,
      _ => IrBinaryOp.ShiftRightLogical
    };

    var trap = this.IsChecked(assignment);
    var left = Convert(current, this.Map(operation.Parameters[0].Type, assignment));
    var right = this.Value(assignment.Right);
    var combined = left.Type.IsEnum || right.Type.IsEnum
      ? EnumBinary(op, left, right, this.Map(operation.ReturnType, assignment), assignment, trap)
      : this.TruthOperation(op, left, right, assignment.Left, assignment.Right) is { } truth ? truth
      : this.IsMath(assignment) ? MathBinary(op, left, right, assignment, trap)
      : Binary(op, left, right, assignment, trap);
    return Convert(combined, current.Type, trap);
  }

  /// <summary>
  /// A step as a statement: the variable or element plus or minus one, computed in the type C# promotes
  /// it to and converted back, which in a checked context traps instead of wrapping around.
  /// </summary>
  private void Step(ExpressionSyntax operand, bool increment, List<IrStmt> into) {
    if (this.PointerStep(operand, increment, into))
      return;

    var (read, write) = this.Target(operand, into, true);
    into.Add(write(this.Stepped(read(), operand, increment)));
  }

  /// <summary>What a step of an operand stores where it holds <paramref name="current"/>.</summary>
  private IrExpr Stepped(IrExpr current, ExpressionSyntax operand, bool increment) {
    var trap = this.IsChecked(operand);
    if (current.Type.IsOptional)
      throw new UnsupportedException(operand, $"a step of {current.Type}");

    // An enum steps as its underlying type does.
    var word = current.Type.IsEnum ? Promoted(current.Type) : current.Type.IsArithmetic ? current.Type : IrType.I32;
    var stepped = Binary(increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, Convert(current, word), One(word), operand, trap);
    return Convert(stepped, current.Type, trap);
  }

  /// <summary>
  /// Whether overflow traps where a node stands: inside the nearest enclosing <c>checked</c> or
  /// <c>unchecked</c>, and as the compilation says where there is neither.
  /// </summary>
  private bool IsChecked(SyntaxNode node) {
    for (var parent = node.Parent; parent is not null; parent = parent.Parent)
      switch (parent.Kind()) {
        case SyntaxKind.CheckedExpression or SyntaxKind.CheckedStatement:
          return true;
        case SyntaxKind.UncheckedExpression or SyntaxKind.UncheckedStatement:
          return false;
      }

    return model.Compilation.Options.CheckOverflow;
  }

  /// <summary>An index or a length of 32 bits: the 64-bit ones C# takes for an array are <see cref="ArrayIndex"/> and <see cref="ArrayLength"/>.</summary>
  private IrExpr Index(ExpressionSyntax expression) {
    var index = this.Value(expression);
    return index.Type.IsWord ? index : throw new UnsupportedException(expression, $"an array index or length of the type {index.Type}");
  }

  /// <summary>
  /// What an assignment writes to. When the target is also read, an array and an index that are more
  /// than a variable or a constant are evaluated once into a temporary, as C# evaluates them once.
  /// </summary>
  private (Func<IrExpr> Read, Func<IrExpr, IrStmt> Write) Target(ExpressionSyntax target, List<IrStmt> into, bool alsoRead) {
    this.RefuseMovedBuffer(target);
    if (this.PointerTarget(target, into, alsoRead) is { } pointed)
      return pointed;

    if (target is MemberAccessExpressionSyntax part && this.CursorVariable(part) is { } held)
      return (() => Held(held), value => held.IsReference ? new IrRefStore(held, value) : new IrAssign(held, value));

    if (this.ObjectTarget(target, into, alsoRead) is { } objectMember)
      return objectMember;

    if (this.CollectionTarget(target, into, alsoRead) is { } listElement)
      return listElement;

    if (this.IndexerTarget(target, into, alsoRead) is { } indexed)
      return indexed;

    switch (target) {
      case IdentifierNameSyntax or MemberAccessExpressionSyntax when this.GlobalOf(target) is { } global:
        if (global.Type.IsArray)
          throw new UnsupportedException(target, $"an assignment to the array field {global.Name}");

        var reference = new IrGlobalRef(global);
        return (() => reference, value => new IrGlobalAssign(global, value));
      case IdentifierNameSyntax when this.Value(target) is IrLocalRef variable:
        return (() => variable, value => new IrAssign(variable.Local, value));
      case IdentifierNameSyntax when this.Value(target) is IrRefLoad through:
        return (() => through, value => new IrRefStore(through.Reference, value));
      case IdentifierNameSyntax when this.ElementWritten(target) is { } named:
        return (() => named, value => new IrStore(named.Array, named.Index, value));
      case InvocationExpressionSyntax when this.ElementWritten(target) is { } behind:
        var origin = alsoRead ? new IrArrayLoad(this.Once(behind.Array, into), this.Once(behind.Index, into)) : behind;
        return (() => origin, value => new IrStore(origin.Array, origin.Index, value));
      case ElementAccessExpressionSyntax element when IsGrid(model.GetTypeInfo(element.Expression).Type):
        return this.GridTarget(element, into, alsoRead);
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element:
        var (array, index) = this.Written(this.Written(element.Expression), element, into, alsoRead);
        return (() => new IrArrayLoad(array, index), value => new IrStore(array, index, value));
      case ThisExpressionSyntax:
        throw new UnsupportedException(target, "this assigned as a whole");
      case MemberAccessExpressionSyntax member when this.FieldOf(member) is { } field:
        var place = this.Place(member.Expression, into, alsoRead);
        return (() => new IrFieldLoad(place, field), value => new IrFieldStore(place, field, value));
      default:
        throw new UnsupportedException(target, target.Kind().ToString());
    }
  }

  private IrExpr Once(IrExpr expression, List<IrStmt> into) {
    // An array global holds one array for good; any other global may change while the rest is evaluated.
    if (expression is IrConst or IrConstRef or IrGlobalRef { Type.IsArray: true } || (expression is IrLocalRef variable && !this._moving.Contains(variable.Local)))
      return expression;

    var temporary = this.Local($"$t{this._localBase + this._locals.Count}", expression.Type);
    into.Add(new IrDeclare(temporary, expression));
    return new IrLocalRef(temporary);
  }

  /// <summary>
  /// Lowers an expression to a value of the type the compiler converts it to. A table of the module
  /// is a value only as a read-only view: handing the array on would give it a second name under which it could be written.
  /// </summary>
  private IrExpr Value(ExpressionSyntax expression) {
    if (this.MemberOfStruct(expression) is { } member)
      throw new UnsupportedException(expression, member);

    // A ref expression has no type of its own; it is refused by what it takes a reference to.
    if (expression is RefExpressionSyntax reference)
      throw this.Reference(reference);

    this.RefuseOpen(expression);
    if (this.ForeignValue(expression) is { } foreign)
      return foreign;

    var info = model.GetTypeInfo(expression);
    RefuseDerivedArray(info, expression);
    if (expression is TupleExpressionSyntax literal)
      return this.TupleValue(literal, info.ConvertedType ?? info.Type);

    if (info.Type is IArrayTypeSymbol { Rank: > 1 } grid)
      return this.NewGrid(expression, grid);

    if (this.Defaulted(expression, info) is { } defaulted)
      return defaulted;

    if (this.FunctionValue(expression, info) is { } function)
      return function;

    if (this.ReferenceOf(info.ConvertedType) is { } nulled && expression is LiteralExpressionSyntax or DefaultExpressionSyntax && model.GetConstantValue(expression) is { HasValue: true, Value: null })
      return new IrNull(nulled);

    if (expression is LiteralExpressionSyntax or DefaultExpressionSyntax && model.GetConstantValue(expression) is { HasValue: true, Value: null }
        && (IsNullableValue(info.ConvertedType) || info.ConvertedType is IArrayTypeSymbol)) {
      var absent = this.Map(info.ConvertedType, expression);
      return absent.IsOptional ? new IrNone(absent) : new IrNull(absent);
    }

    if (IsTruthSpan(info.ConvertedType) && this.TruthSpan(expression, info) is { } marks)
      return marks;

    if (expression is StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax)
      return this.StackAlloc(expression, info.ConvertedType);
    if (info.ConvertedType?.SpecialType == SpecialType.System_String && model.GetConstantValue(expression) is { HasValue: true, Value: null })
      return new IrNull(IrType.String);

    if (expression is CollectionExpressionSyntax collection) {
      var type = this.Map(this.CollectionType(collection), expression);
      return this.Spread(collection, type) ?? (type.IsCollection ? EmptyCollection(collection, type) : type.IsView ? ToView(this.ArrayOf(IrType.Array(type.Element!), expression), type) : this.ArrayOf(type, expression));
    }

    if (this.InsertedConversion(expression, info) is { } inserted)
      return inserted;

    if (this.ReadOnlyWrapped(expression, info) is { } wrapped)
      return wrapped;

    // A target-typed expression, such as c ? 4 : null for an int?, has no type of its own: it has the one it is converted to.
    var natural = this.Natural(expression, this.Map(info.Type ?? info.ConvertedType, expression));
    var converted = this.Map(info.ConvertedType, expression);
    if (natural is IrConstRef { Type.IsArray: true } table && converted.Kind is not (IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory))
      throw new UnsupportedException(expression, $"the static readonly array '{table.Constant.Name}' used as a value");

    if (this.ToSequence(natural, converted, expression) is { } sequence)
      return sequence;

    if (converted.IsCollection && natural.Type != converted)
      return this.ToList(natural, converted, expression);

    return converted.IsView || converted.IsMemory ? this.ViewOfArray(natural, expression, converted)
      : converted.IsPointer ? ToPointer(natural, converted)
      : this.Converted(natural, converted);
  }

  /// <summary>
  /// An array that is only read, measured or copied from. The array itself is meant, not what the
  /// compiler converts it to for a parameter of the type <c>Array</c>; a table of the module may stand here.
  /// </summary>
  private IrExpr Read(ExpressionSyntax expression)
    => IsGrid(model.GetTypeInfo(expression).Type) ? this.Grid(expression).Array : this.Natural(expression, this.Map(model.GetTypeInfo(expression).Type, expression));

  /// <summary>An array whose elements are written, which a table of the module never is.</summary>
  private IrExpr Written(ExpressionSyntax expression) {
    var array = this.Read(expression);
    return array is IrConstRef table
      ? throw new UnsupportedException(expression, $"a write to the static readonly array '{table.Constant.Name}'")
      : array;
  }

  private IrExpr Natural(ExpressionSyntax expression, IrType type) {
    // A constant null, such as default(int[]), is not a value of the subset.
    if (type.IsString && model.GetConstantValue(expression) is { HasValue: true } text)
      return StringConstant(text.Value, expression);

    if (model.GetConstantValue(expression) is { HasValue: true, Value: { } folded })
      return new IrConst(type, Carried(folded));

    if (expression is AwaitExpressionSyntax awaited)
      return this.Await(awaited);

    if (this.LiteralView(expression, type) is { } nameless)
      return nameless;

    if (this.TupleTableValue(expression, type) is { } entry)
      return entry;

    if (this.PointerNatural(expression, type) is { } pointerNode)
      return pointerNode;

    if (this.ExceptionNatural(expression, type) is { } exceptionNode)
      return exceptionNode;

    if (this.StructOperator(expression, type) is { } operated)
      return operated;

    if (this.IndexerValue(expression, type) is { } indexed)
      return indexed;

    if (this.CursorMember(expression, type) is { } cursorMember)
      return cursorMember;

    if (this.StructMember(expression, type) is { } structMember)
      return structMember;

    if (this.StaticGetterCall(expression, type) is { } computed)
      return computed;

    if (this.NoElements(expression, type) is { } nothing)
      return nothing;

    if (this.OptionalNatural(expression, type) is { } optionalNode)
      return optionalNode;

    if (this.DelegateOperator(expression) is { } operation)
      return operation;

    if (this.ArrayClone(expression, type) is { } clone)
      return clone;

    if (this.GenericNatural(expression, type) is { } generic)
      return generic;

    if (this.BufferNatural(expression) is { } buffered)
      return buffered;

    if (this.TruthSpanMember(expression) is { } marks)
      return marks;

    if (this.CollectionNatural(expression, type) is { } collectionNode)
      return collectionNode;

    if (this.ObjectNatural(expression, type) is { } objectNode)
      return objectNode;

    switch (expression) {
      case ParenthesizedExpressionSyntax parenthesized:
        return this.Value(parenthesized.Expression);
      case CheckedExpressionSyntax context:
        return this.Value(context.Expression);
      case IdentifierNameSyntax identifier when model.GetSymbolInfo(identifier).Symbol is { } symbol && this._variables.TryGetValue(symbol, out var variable):
        // A parameter passed by reference is read through the reference (ADR 0013).
        if (this._lookups.TryGetValue(variable, out var lookup) && !this.IsFoundAt(lookup, identifier))
          return new IrCoalesce(new IrLocalRef(variable), this.Defaulted(variable.Type.Underlying!, identifier));

        return variable.IsReference ? new IrRefLoad(variable) : this._heldNames.Contains(variable) ? Held(new IrLocalRef(variable)) : new IrLocalRef(variable);
      case IdentifierNameSyntax when this.ElementNamed(expression) is { } named:
        return named;
      case InvocationExpressionSyntax when this.ElementBehind(expression) is { } behind:
        return behind;
      case InvocationExpressionSyntax when this.UnalignedLoad(expression, type) is { } unaligned:
        return unaligned;
      case IdentifierNameSyntax or MemberAccessExpressionSyntax when this.GlobalOf(expression) is { } global:
        return new IrGlobalRef(global);
      case PrefixUnaryExpressionSyntax unary when unary.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression:
        return this.StepValue(unary, unary.Operand, unary.IsKind(SyntaxKind.PreIncrementExpression), false);
      case PostfixUnaryExpressionSyntax unary when unary.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression:
        return this.StepValue(unary, unary.Operand, unary.IsKind(SyntaxKind.PostIncrementExpression), true);
      case PrefixUnaryExpressionSyntax unary:
        return this.Unary(unary);
      case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression } test when model.GetConstantValue(test.Right).HasValue:
        return this.IsConstant(test);
      case BinaryExpressionSyntax binary:
        return this.Binary(binary);
      case ConditionalExpressionSyntax choice:
        var (condition, whenTrue, whenFalse) = (this.Value(choice.Condition), this.Value(choice.WhenTrue), this.Value(choice.WhenFalse));
        return this.Chosen(condition, whenTrue, whenFalse, type, choice);
      case IsPatternExpressionSyntax test:
        return this.IsPattern(test);
      case SwitchExpressionSyntax choice:
        return this.SwitchExpression(choice, type);
      case CastExpressionSyntax cast when this.EnumCast(cast, type) is { } listed:
        return listed;
      case CastExpressionSyntax cast when (type.IsStruct || this.IsHeldTuple(type)) && Bare(cast.Expression) is TupleExpressionSyntax literal:
        return this.TupleCast(literal, type, this.IsChecked(cast));
      case CastExpressionSyntax cast when type.IsView || type.IsMemory:
        return this.ViewCast(Bare(cast.Expression), type);
      case CastExpressionSyntax cast when type.IsCollection:
        var held = this.Value(cast.Expression);
        return held.Type == type ? held : throw new UnsupportedException(cast, $"a cast of {held.Type} to {model.GetTypeInfo(cast).Type!.ToDisplayString()}");
      case CastExpressionSyntax cast:
        return this.Converted(this.Value(cast.Expression), type, this.IsChecked(cast));
      case ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax part }] } element when model.GetTypeInfo(element.Expression).Type?.SpecialType == SpecialType.System_String:
        return this.TextRange(element, part);
      case ElementAccessExpressionSyntax element when IsGrid(model.GetTypeInfo(element.Expression).Type):
        return this.GridElement(element);
      case InvocationExpressionSyntax call when this.MeasuredGrid(call) is { } table:
        return this.GridLength(call, table);
      case ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax range }] } element:
        return this.Range(element, range, type);
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element when model.GetTypeInfo(element.Expression).Type?.SpecialType == SpecialType.System_String:
        var letters = this.Value(element.Expression);
        return Str(IrIntrinsicOp.StrCodeUnitAt, CharType, letters, this.IndexIn(letters, element));
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element:
        return this.ElementIn(this.Read(element.Expression), element);
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } member when model.GetTypeInfo(member.Expression).Type?.SpecialType == SpecialType.System_String:
        return Str(IrIntrinsicOp.StrLength, IrType.I32, this.Value(member.Expression));
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Empty" } member when model.GetSymbolInfo(member).Symbol is IFieldSymbol { ContainingType.SpecialType: SpecialType.System_String }:
        return new IrStrConst("");
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "MaxLength" } member when model.GetSymbolInfo(member).Symbol is IPropertySymbol { ContainingType.SpecialType: SpecialType.System_Array }:
        return new IrConst(IrType.I32, Carried(System.Array.MaxLength));
      case BaseObjectCreationExpressionSyntax creation when type.IsString:
        return this.StringCreation(creation);
      case InterpolatedStringExpressionSyntax interpolated:
        return this.Interpolated(interpolated);
      case MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax inner } part
        when model.GetSymbolInfo(inner).Symbol is IMethodSymbol { Name: "SinCos" or "SinCosPi" } sinCos && inner.ArgumentList.Arguments.Count == 1:
        return this.SinCos(sinCos, inner.ArgumentList.Arguments[0].Expression, part.Name.Identifier.Text, type)
          ?? throw new UnsupportedException(expression, $"{sinCos.ContainingType.Name}.{sinCos.Name}");
      case MemberAccessExpressionSyntax member when this.FieldOf(member) is { } field:
        return new IrFieldLoad(this.Value(member.Expression), field);
      case BaseObjectCreationExpressionSyntax creation when type.IsView || type.IsMemory:
        return this.ViewCreation(creation, type);
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Span" } member when this.ViewType(model.GetTypeInfo(member.Expression).Type, member) is { IsMemory: true } memory:
        return new IrIntrinsic(IrIntrinsicOp.ViewOf, memory.Kind == IrTypeKind.Memory ? IrType.Span(memory.Element!) : IrType.ReadOnlySpan(memory.Element!), [this.Value(member.Expression)]);
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" or "IsEmpty" } member when this.ViewType(model.GetTypeInfo(member.Expression).Type, member) is not null:
        var measured = this.Read(member.Expression);
        IrExpr length = measured.Type.IsArray ? new IrArrayLength(measured) : new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [measured]);
        return member.Name.Identifier.Text == "Length" ? length : new IrBinary(IrBinaryOp.Equal, length, new IrConst(IrType.I32, 0));
      case BaseObjectCreationExpressionSyntax creation when type.IsStruct:
        return this.Creation(creation, type);
      case DefaultExpressionSyntax or LiteralExpressionSyntax when type.IsStruct:
        return this.Default(type, expression);
      case DefaultExpressionSyntax or LiteralExpressionSyntax when this.IsHeldValue(type):
        throw this.NoDefault(type, expression);
      case WithExpressionSyntax copy:
        return this.Copy(copy, type);
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } member when model.GetTypeInfo(member.Expression).Type is IArrayTypeSymbol:
        return new IrArrayLength(this.Read(member.Expression));
      case IdentifierNameSyntax or MemberAccessExpressionSyntax
        when model.GetSymbolInfo(expression).Symbol is { } field && this._constants.TryGetValue(field, out var global):
        this._read.Add(global.Name);
        return new IrConstRef(global);
      case ArrayCreationExpressionSyntax { Initializer: null } creation when type.Element!.IsString:
        throw new UnsupportedException(creation, "new string[n], an array of strings without its elements, which .NET fills with null");
      case ArrayCreationExpressionSyntax { Initializer: null } creation:
        this.RequireRows(creation, type);
        if (type.Element!.IsStruct)
          this.Default(type.Element, creation);

        var size = this.ArrayLength(creation.Type.RankSpecifiers[0].Sizes[0]);
        if (size is not IrConst { Value: 0 })
          this.RefuseDefault(type.Element!, creation);

        return new IrNewArray(type, size);
      case ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax:
        return this.ArrayOf(type, expression);
      case InvocationExpressionSyntax invocation:
        return this.Call(invocation, type);
      case QueryExpressionSyntax query:
        return this.Query(query);
      case AssignmentExpressionSyntax assignment:
        return this.AssignmentValue(assignment);
      default:
        throw new UnsupportedException(expression, expression.Kind().ToString());
    }
  }

  /// <summary>A <c>++</c> or <c>--</c> whose value is used: the step of a variable or of an array element.</summary>
  private IrExpr StepValue(ExpressionSyntax step, ExpressionSyntax operand, bool increment, bool postfix) {
    if (this._stepped.TryGetValue(step, out var taken))
      return taken;

    IrExpr target = operand switch {
      IdentifierNameSyntax or MemberAccessExpressionSyntax when this.GlobalOf(operand) is { } global => new IrGlobalRef(global),
      IdentifierNameSyntax when this.Value(operand) is IrLocalRef variable => variable,
      IdentifierNameSyntax or InvocationExpressionSyntax when this.ElementWritten(operand) is { } named => named,
      MemberAccessExpressionSyntax part when this.CursorVariable(part) is { IsReference: false } variable => new IrLocalRef(variable),
      ElementAccessExpressionSyntax when this.IndexerOf(operand) is not null => throw new UnsupportedException(operand, "a step of an indexer whose value is used"),
      IdentifierNameSyntax when this.Value(operand) is IrRefLoad => throw new UnsupportedException(operand, "a step of a parameter passed by reference whose value is used"),
      ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element when this.CollectionOf(element.Expression) is not null
        => throw new UnsupportedException(operand, "a step of a list element whose value is used"),
      ElementAccessExpressionSyntax element when IsGrid(model.GetTypeInfo(element.Expression).Type) => this.GridElement(element),
      ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element
        => this.ElementIn(this.Written(element.Expression), element),
      IdentifierNameSyntax or MemberAccessExpressionSyntax when !this.IsComputed(operand) => throw new UnsupportedException(operand, "a step of a field whose value is used"),
      _ => throw new UnsupportedException(operand, operand.Kind().ToString())
    };
    if (target.Type.IsOptional)
      throw new UnsupportedException(operand, $"a step of {target.Type}");

    return new IrStep(target, increment, postfix, target.Type.IsInteger && this.IsChecked(step));
  }

  /// <summary>
  /// A prefix operator on a value. The steps were taken before, and the compiler gives no other
  /// prefix operator a type of the subset, so what is neither plus, minus nor complement is the negation.
  /// </summary>
  private IrExpr Unary(PrefixUnaryExpressionSyntax unary) {
    IrUnaryOp op;
    switch (unary.Kind()) {
      case SyntaxKind.UnaryPlusExpression:
        return this.Value(unary.Operand);
      case SyntaxKind.UnaryMinusExpression:
        op = IrUnaryOp.Negate;
        break;
      case SyntaxKind.BitwiseNotExpression:
        op = IrUnaryOp.BitNot;
        break;
      default:
        op = IrUnaryOp.LogicalNot;
        break;
    }

    var operand = this.Value(unary.Operand);
    // C# has no operator on one enum but the complement.
    if (operand.Type.IsEnum)
      return EnumComplement(operand);

    if (this.IsMath(unary))
      return MathUnary(op, operand, unary, this.IsChecked(unary));

    if (op == IrUnaryOp.Negate && operand.Type.IsInteger && this.IsChecked(unary))
      op = IrUnaryOp.NegateChecked;

    return new IrUnary(op, operand);
  }

  private IrExpr Binary(BinaryExpressionSyntax binary) {
    IrBinaryOp? op = binary.Kind() switch {
      SyntaxKind.AddExpression => IrBinaryOp.Add,
      SyntaxKind.SubtractExpression => IrBinaryOp.Subtract,
      SyntaxKind.MultiplyExpression => IrBinaryOp.Multiply,
      SyntaxKind.DivideExpression => IrBinaryOp.Divide,
      SyntaxKind.ModuloExpression => IrBinaryOp.Remainder,
      SyntaxKind.BitwiseAndExpression => IrBinaryOp.And,
      SyntaxKind.BitwiseOrExpression => IrBinaryOp.Or,
      SyntaxKind.ExclusiveOrExpression => IrBinaryOp.Xor,
      SyntaxKind.LeftShiftExpression => IrBinaryOp.ShiftLeft,
      SyntaxKind.RightShiftExpression => IrBinaryOp.ShiftRight,
      SyntaxKind.UnsignedRightShiftExpression => IrBinaryOp.ShiftRightLogical,
      SyntaxKind.EqualsExpression => IrBinaryOp.Equal,
      SyntaxKind.NotEqualsExpression => IrBinaryOp.NotEqual,
      SyntaxKind.LessThanExpression => IrBinaryOp.Less,
      SyntaxKind.LessThanOrEqualExpression => IrBinaryOp.LessOrEqual,
      SyntaxKind.GreaterThanExpression => IrBinaryOp.Greater,
      SyntaxKind.GreaterThanOrEqualExpression => IrBinaryOp.GreaterOrEqual,
      SyntaxKind.LogicalAndExpression => IrBinaryOp.LogicalAnd,
      SyntaxKind.LogicalOrExpression => IrBinaryOp.LogicalOr,
      _ => null
    };
    if (op is null)
      throw new UnsupportedException(binary, binary.Kind().ToString());

    if (this.StringBinary(binary) is { } text)
      return text;

    if (IsView(binary.Left) && IsView(binary.Right))
      throw new UnsupportedException(binary, "a comparison of two spans");

    bool IsView(ExpressionSyntax operand) => model.GetTypeInfo(operand).ConvertedType is INamedTypeSymbol operandType && ViewKind(operandType) is not null;

    if (this.ObjectEquality(binary) is { } identity)
      return identity;

    if (this.TupleEquality(binary) is { } equality)
      return equality;

    var left = this.Value(binary.Left);
    var right = this.Value(binary.Right);
    if (left.Type.IsEnum || right.Type.IsEnum)
      return EnumBinary(op.Value, left, right, this.Map(model.GetTypeInfo(binary).Type, binary), binary, this.IsChecked(binary));

    if (this.TruthOperation(op.Value, left, right, binary.Left, binary.Right) is { } truth)
      return truth;

    if (this.IsMath(binary))
      return MathBinary(op.Value, left, right, binary, this.IsChecked(binary));

    return left.Type.IsStruct
      ? this.Equality(op.Value, left, right, binary)
      : Binary(op.Value, left, right, binary, this.IsChecked(binary));
  }

  private static IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right, SyntaxNode node, bool trap) {
    if (trap && left.Type.IsInteger)
      op = op switch {
        IrBinaryOp.Add => IrBinaryOp.AddChecked,
        IrBinaryOp.Subtract => IrBinaryOp.SubtractChecked,
        IrBinaryOp.Multiply => IrBinaryOp.MultiplyChecked,
        _ => op
      };

    if (!IrOperators.Accepts(op, left.Type, right.Type))
      throw new UnsupportedException(node, $"{node.Kind()} on {left.Type} and {right.Type}");

    return new IrBinary(op, left, right);
  }

  private IrExpr Call(InvocationExpressionSyntax invocation, IrType type) {
    var arguments = invocation.ArgumentList.Arguments;
    var method = this.MethodOf(invocation);
    if (this.SequenceCall(invocation, method, type) is { } sequence)
      return sequence;

    if (this.Invocation(invocation, method) is { } invoked)
      return invoked;

    if (this.GenericOperation(invocation, method) is { } generic)
      return generic;

    // Equals(T) of a record struct is its field-wise equality; Equals(object) is another method.
    if (method is { Name: "Equals", Parameters: [{ Type: INamedTypeSymbol other }] } && this._structs.ContainsKey(method.ContainingType)
        && SymbolEqualityComparer.Default.Equals(other, method.ContainingType) && invocation.Expression is MemberAccessExpressionSyntax receiver)
      return this.Equality(IrBinaryOp.Equal, this.Value(receiver.Expression), this.Value(arguments[0].Expression), invocation);

    if (this.Rented(invocation) is { } rented)
      return rented;

    if (this.ViewCall(invocation, method, type) is { } view)
      return view;

    var own = this.IsOwn(method) && !this.Intrinsics.ContainsKey(method.Name);
    if (method.MethodKind != MethodKind.Ordinary || !own && arguments.Any(argument => argument.NameColon is not null))
      throw new UnsupportedException(invocation, invocation.Kind().ToString());

    var operands = arguments.Select(argument => argument.Expression).ToList();
    if (this.EnumCall(invocation, method, operands) is { } named)
      return named;
    if (this.NumberTextCall(invocation, method, operands) is { } number)
      return number;
    if (this.StringCall(invocation, method, operands) is { } text)
      return text;

    if (this.IsOwn(method) && this.Intrinsics.TryGetValue(method.Name, out var standsFor))
      return this.Exact(standsFor, type, operands) ?? throw new UnsupportedException(invocation, $"{standsFor} on these operands");

    if (this.Decoding(invocation, method, type) is { } decoded)
      return decoded;
    if (this.EncodingCall(invocation, method, type) is { } encoded)
      return encoded;
    if (this.RadixParser(invocation, method, type) is { } parsed)
      return parsed;
    if (this.ByteWriter(invocation, method, type) is { } written)
      return written;

    if (own)
      return new IrCall(method.IsGenericMethod ? this.Instance(method, invocation) : this.NameOf(method), type, this.Arguments(method, arguments, invocation));

    return this.Library(method, operands, type)
      ?? throw new UnsupportedException(invocation, $"{method.ContainingType.Name}.{method.Name}");
  }

  /// <summary>
  /// A call into the base library, as the one operation of the IR it means exactly; <see langword="null"/>
  /// for a method, or an overload of one, that has no such operation.
  /// </summary>
  private IrExpr? Library(IMethodSymbol method, List<ExpressionSyntax> operands, IrType type) {
    // The integer and bit operations of the base library, which CSharpIntegerApi lists.
    if (this.Integer(method, operands, type) is { } integer)
      return integer;

    this.RefuseWholeRows(method, operands);
    RefuseTruthBlock(model, method, operands);
    if (CSharpFloatApi.Find(method.ContainingType.ToDisplayString(), method.Name, operands.Count) is { } member)
      return this.Floating(member, method, operands, type);

    if (operands.Count > 0 && this.ArrayPart(method, operands, type) is { } part)
      return part;

    switch (method.ContainingType.ToDisplayString(), method.Name, operands.Count) {
      case ("System.Array", "Fill", 2):
        return new IrIntrinsic(IrIntrinsicOp.ArrayFill, type, [this.Written(operands[0]), this.Value(operands[1])]);
      case ("System.Array", "Clear", 1):
        var emptied = this.Written(operands[0]);
        this.RefuseDefault(emptied.Type.Element!, operands[0]);
        return new IrIntrinsic(IrIntrinsicOp.ArrayClear, type, [emptied]);
      case ("System.Math" or "System.MathF", "Round", 2) when method.Parameters[1].Type.Name == "MidpointRounding":
        // The mode has to be one of the two the IR has, written as a constant.
        return model.GetConstantValue(operands[1]).Value switch {
          (int)MidpointRounding.ToEven => this.Exact(IrIntrinsicOp.RoundEven, type, operands.Take(1)),
          (int)MidpointRounding.AwayFromZero => this.Exact(IrIntrinsicOp.RoundAway, type, operands.Take(1)),
          _ => null
        };
    }

    IrIntrinsicOp? op = (method.ContainingType.ToDisplayString(), method.Name) switch {
      ("System.Math" or "System.MathF", "Abs") => IrIntrinsicOp.Abs,
      ("System.Math" or "System.MathF", "Min") => IrIntrinsicOp.Min,
      ("System.Math" or "System.MathF", "Max") => IrIntrinsicOp.Max,
      ("System.Math" or "System.MathF", "Sign") => IrIntrinsicOp.Sign,
      ("System.Math" or "System.MathF", "Sqrt") => IrIntrinsicOp.Sqrt,
      ("System.Math" or "System.MathF", "Floor") => IrIntrinsicOp.Floor,
      ("System.Math" or "System.MathF", "Ceiling") => IrIntrinsicOp.Ceiling,
      ("System.Math" or "System.MathF", "Truncate") => IrIntrinsicOp.Truncate,
      ("System.Math" or "System.MathF", "Round") => IrIntrinsicOp.RoundEven,
      ("System.BitConverter", "DoubleToInt64Bits" or "SingleToInt32Bits") => IrIntrinsicOp.FloatBits,
      ("System.BitConverter", "Int64BitsToDouble" or "Int32BitsToSingle") => IrIntrinsicOp.BitsFloat,
      _ => null
    };
    if (op is null && this.UnsignedBits(method, operands, type) is { } bits)
      return bits;

    return op is null ? null : this.Exact(op.Value, type, operands);
  }

  /// <summary>
  /// One part of <c>Math.SinCos</c>, <c>MathF.SinCos</c> or <c>double.SinCos</c>: the sine as <c>Sin</c>
  /// or <c>Item1</c>, the cosine as <c>Cos</c> or <c>Item2</c>. The pair as a value is outside the subset.
  /// </summary>
  private IrExpr? SinCos(IMethodSymbol method, ExpressionSyntax operand, string part, IrType type) {
    if (method.Name != "SinCos" || method.ContainingType.ToDisplayString() is not ("System.Math" or "System.MathF" or "double" or "float"))
      return null;

    var op = part is "Sin" or "Item1" ? IrIntrinsicOp.Sin : IrIntrinsicOp.Cos;
    return new IrIntrinsic(op, type, [this.Value(operand)]);
  }

  /// <summary>
  /// A floating-point member of the table, when the overload the compiler chose is one its operation
  /// is defined on: an overload on integers (<c>Math.Clamp(int, int, int)</c>) is refused by name.
  /// </summary>
  private IrExpr? Floating(CSharpFloatMember member, IMethodSymbol method, List<ExpressionSyntax> operands, IrType type) {
    if (!method.Parameters.Any(parameter => parameter.Type.SpecialType is SpecialType.System_Double or SpecialType.System_Single))
      return null;

    // A mode of MidpointRounding is no value of the subset: it is read as the constant it has to be.
    var arguments = new List<IrExpr>();
    for (var index = 0; index < operands.Count; ++index) {
      if (method.Parameters[index].Type.TypeKind != TypeKind.Enum)
        arguments.Add(this.Value(operands[index]));
      else if (model.GetConstantValue(operands[index]) is { HasValue: true, Value: int mode })
        arguments.Add(new IrConst(IrType.I32, mode));
      else
        return null;
    }

    var call = new CSharpFloatCall(
      arguments,
      operands.Select(operand => model.GetConstantValue(operand) is { HasValue: true } constant ? constant.Value : null).ToList(),
      method.Parameters.Select(parameter => parameter.Type.ToDisplayString()).ToList(),
      type);
    return member.Lower(call);
  }

  /// <summary>
  /// The intrinsic for a library method, when the overload the compiler chose is one the operation is
  /// defined on: its typing rule decides, so an overload on a type outside it is refused by name.
  /// </summary>
  private IrIntrinsic? Exact(IrIntrinsicOp op, IrType type, IEnumerable<ExpressionSyntax> operands) {
    var arguments = operands.Select(this.Value).ToList();
    return IrOperators.Accepts(op, type, arguments.Select(argument => argument.Type).ToList())
      ? new IrIntrinsic(op, type, arguments)
      : null;
  }

  /// <summary>
  /// Converts between numeric types. A constant is converted here when the conversion is one the
  /// compiler applies silently; a conversion between integers that could lose something traps when
  /// it stands in a checked context and wraps around otherwise.
  /// <para>
  /// A floating-point number converted to an integer traps in a checked context. Otherwise it is
  /// converted as the runtime converts it (ADR 0002, measured on .NET 10): saturating, with a NaN
  /// becoming 0, and for a target narrower than <c>int</c> saturating to <c>int</c> first and then
  /// keeping the low bits.
  /// </para>
  /// </summary>
  private static IrExpr Convert(IrExpr value, IrType type, bool trap = false) {
    var from = value.Type;
    if (from == type || from.IsAssignableTo(type))
      return value;

    if (from.IsEnum || type.IsEnum)
      return ConvertEnum(value, type, trap);

    if (type.IsFloat)
      return value is IrConst number
        ? new IrConst(type, IrOperators.Bits(type, Rounded(number, type)))
        : new IrConvert(type, value);

    if (from.IsFloat) {
      if (trap)
        return new IrConvert(type, value, IrConversion.Trap);

      return type.Bits < 32
        ? new IrConvert(type, new IrConvert(IrType.I32, value, IrConversion.Saturate))
        : new IrConvert(type, value, IrConversion.Saturate);
    }

    var lossy = trap && !IrOperators.Contains(type, from);
    return value is IrConst constant && !lossy
      ? new IrConst(type, IrOperators.Wrap(type, constant.Value))
      : new IrConvert(type, value, lossy ? IrConversion.Trap : IrConversion.Wrap);
  }

  /// <summary>A constant as a floating-point number of a type, rounded as the runtime rounds the conversion.</summary>
  private static double Rounded(IrConst constant, IrType type) {
    var from = constant.Type;
    if (from.IsFloat)
      return IrOperators.Float(from, constant.Value);

    if (type == IrType.F32)
      return from == IrType.U64 ? (float)(ulong)constant.Value : (float)constant.Value;

    return from == IrType.U64 ? (double)(ulong)constant.Value : (double)constant.Value;
  }

  /// <summary>The constant 1 of an arithmetic type, which a step adds or subtracts.</summary>
  private static IrConst One(IrType type) => new(type, type.IsFloat ? IrOperators.Bits(type, 1) : 1);

  /// <summary>A constant of the compiler as the IR carries it.</summary>
  private static long Carried(object value) => value switch {
    ulong large => (long)large,
    char unit => unit,
    float single => IrOperators.Bits(IrType.F32, single),
    double number => IrOperators.Bits(IrType.F64, number),
    _ => System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)
  };

  private sealed class UnsupportedException(SyntaxNode node, string what) : Exception {

    public SyntaxNode Node { get; } = node;

    public string What { get; } = what;

  }

}
