using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The collections of <c>System.Collections.Generic</c>. <c>List&lt;T&gt;</c>: its constructors,
/// collection initializers and collection expressions, <c>Add</c>, <c>Insert</c>, <c>RemoveAt</c>,
/// <c>Clear</c>, <c>Count</c>, the indexer, <c>Contains</c>, <c>IndexOf</c>, <c>ToArray</c>.
/// <c>Dictionary&lt;TKey, TValue&gt;</c>, whose order is that of its slots: initializers, the indexer,
/// <c>Add</c>, <c>TryAdd</c>, <c>TryGetValue</c>, <c>GetValueOrDefault</c>, <c>ContainsKey</c>,
/// <c>Remove</c>, <c>Clear</c>, <c>Count</c>, <c>Keys</c>, <c>Values</c> and its entries with
/// <c>Key</c> and <c>Value</c> or deconstructed. <c>HashSet&lt;T&gt;</c>: <c>Add</c>, <c>Remove</c>,
/// <c>Contains</c>, <c>Clear</c>, <c>Count</c>. A <c>foreach</c> over any of them checks for changes as
/// .NET's enumerators do. Every other member and every other collection type is refused by name.
/// </summary>
internal sealed partial class Lowering {

  private const string GenericCollections = "System.Collections.Generic";

  /// <summary>The key and the value an entry of a dictionary enumerated by <c>foreach</c> stands for, by its variable.</summary>
  private readonly Dictionary<ISymbol, (IrLocal Key, IrLocal Value)> _entries = new(SymbolEqualityComparer.Default);

  /// <summary>The metadata name of a generic collection type of <c>System.Collections.Generic</c> - <c>List`1</c> - or <see langword="null"/>.</summary>
  private static string? CollectionName(ITypeSymbol? type)
    => type is INamedTypeSymbol { IsGenericType: true } named && named.ContainingNamespace.ToDisplayString() == GenericCollections ? named.OriginalDefinition.MetadataName : null;

  /// <summary>The IR type of a collection the IR has, or <see langword="null"/> for any other type.</summary>
  private IrType? CollectionType(ITypeSymbol? type, SyntaxNode node) {
    var arguments = type is INamedTypeSymbol named ? named.TypeArguments : [];
    IrType collection;
    switch (CollectionName(type)) {
      case "List`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IList`1":
        this._namesListInterface |= IsListInterface(type);
        collection = IrType.List(this.Map(arguments[0], node));
        break;
      case "Dictionary`2":
        collection = IrType.Map(this.Map(arguments[0], node), this.Map(arguments[1], node), MapOrder.SlotReuse);
        break;
      case "HashSet`1":
        collection = IrType.Set(this.Map(arguments[0], node), MapOrder.SlotReuse);
        break;
      default:
        return null;
    }

    if ((collection.Key ?? (collection.Kind == IrTypeKind.Set ? collection.Element : null)) is { } key) {
      // A Dictionary throws for a null key, which the IR's map takes as one more (#4345).
      if (key.IsOptional)
        throw new UnsupportedException(node, type!.ToDisplayString());

      this.RefuseComparison(key, node, "a key that is");
      // A key of the IR that is an object is the object itself, whatever its class compares (#4484).
      if (key.ClassType is { IsRecord: true })
        throw new UnsupportedException(node, $"a key that is the record {key}, which .NET compares by its fields");
    }

    return collection.IsStorable ? collection : throw new UnsupportedException(node, type!.ToDisplayString());
  }

  /// <summary>The methods of a list the IR has, and the operations they are.</summary>
  private static readonly Dictionary<string, IrCollectionOp> _listMethods = new() {
    ["Add"] = IrCollectionOp.ListAdd,
    ["Insert"] = IrCollectionOp.ListInsert,
    ["RemoveAt"] = IrCollectionOp.ListRemoveAt,
    ["Clear"] = IrCollectionOp.ListClear,
    ["Contains"] = IrCollectionOp.ListContains,
    ["IndexOf"] = IrCollectionOp.ListIndexOfEquals,
    ["ToArray"] = IrCollectionOp.ListCopyToArray
  };

  /// <summary>The methods of a dictionary the IR has, and the operations they are.</summary>
  private static readonly Dictionary<string, IrCollectionOp> _mapMethods = new() {
    ["Add"] = IrCollectionOp.MapAdd,
    ["TryAdd"] = IrCollectionOp.MapTryAdd,
    ["ContainsKey"] = IrCollectionOp.MapContainsKey,
    ["Remove"] = IrCollectionOp.MapRemove,
    ["Clear"] = IrCollectionOp.MapClear
  };

  /// <summary>The methods of a set the IR has, and the operations they are.</summary>
  private static readonly Dictionary<string, IrCollectionOp> _setMethods = new() {
    ["Add"] = IrCollectionOp.SetAdd,
    ["Remove"] = IrCollectionOp.SetRemove,
    ["Contains"] = IrCollectionOp.SetContains,
    ["Clear"] = IrCollectionOp.SetClear
  };

  /// <summary>An operation on a collection, of the type its signature gives.</summary>
  private static IrCollection CollectionOp(IrCollectionOp op, IrType collection, params IrExpr[] arguments)
    => new(op, IrCollections.Signature(op, collection).Result!, arguments);

  /// <summary>
  /// What a collection gives as a value - a creation, a count, an element, the value of a method, the
  /// key or the value of an entry - or <see langword="null"/> where the expression is about no collection.
  /// </summary>
  private IrExpr? CollectionNatural(ExpressionSyntax expression, IrType type) {
    this.RefuseFilledBuffer(expression);
    switch (expression) {
      case BaseObjectCreationExpressionSyntax { Initializer: { } initializer } when type.IsCollection:
        throw new UnsupportedException(initializer, "a collection initializer other than the value of a variable or a return");
      case BaseObjectCreationExpressionSyntax creation when type.IsCollection:
        return this.CollectionCreation(creation, type);
      // Any other use of an entry has its type, KeyValuePair, which the IR has not and which is refused by name.
      case MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax entry, Name.Identifier.Text: var part } when part is "Key" or "Value" && model.GetSymbolInfo(entry).Symbol is { } symbol
          && this._entries.TryGetValue(symbol, out var pair):
        return new IrLocalRef(part == "Key" ? pair.Key : pair.Value);
      case MemberAccessExpressionSyntax member when this.CollectionOf(member.Expression) is { } owner:
        var count = owner.Kind switch {
          IrTypeKind.List => IrCollectionOp.ListCount,
          IrTypeKind.Map => IrCollectionOp.MapCount,
          _ => IrCollectionOp.SetCount
        };
        return member.Name.Identifier.Text == "Count"
          ? new IrCollection(count, IrType.I32, [this.Read(member.Expression)])
          : throw new UnsupportedException(member, Member(model.GetTypeInfo(member.Expression).Type!, member.Name.Identifier.Text));
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element when this.CollectionOf(element.Expression) is { IsList: true } list:
        var items = this.Read(element.Expression);
        return CollectionOp(IrCollectionOp.ListGet, list, items, this.IndexIn(items, element));
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element when this.CollectionOf(element.Expression) is { Kind: IrTypeKind.Map } map:
        return CollectionOp(IrCollectionOp.MapGet, map, this.Read(element.Expression), this.Value(element.ArgumentList.Arguments[0].Expression));
      case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation when this.CollectionOf(member.Expression) is { } owner && !this.IsLinq(invocation):
        return this.CollectionCall(invocation, member, owner);
      default:
        return null;
    }
  }

  /// <summary>The collection type of an expression, or <see langword="null"/> when it is no collection.</summary>
  private IrType? CollectionOf(ExpressionSyntax expression)
    => CollectionName(model.GetTypeInfo(expression).Type) is "List`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IList`1" or "Dictionary`2" or "HashSet`1"
      && this.Map(model.GetTypeInfo(expression).Type, expression) is { IsCollection: true } type ? type : null;

  /// <summary>A member of a collection type as a diagnostic names it: <c>List&lt;int&gt;.Sort</c>.</summary>
  private static string Member(ITypeSymbol type, string name) => $"{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}.{name}";

  /// <summary>An empty collection.</summary>
  private static IrCollection NewCollection(IrType type)
    => CollectionOp(type.Kind switch { IrTypeKind.List => IrCollectionOp.ListNew, IrTypeKind.Map => IrCollectionOp.MapNew, _ => IrCollectionOp.SetNew }, type);

  /// <summary>
  /// <c>[]</c> as a collection inside an expression. One with elements is made in front of a statement by
  /// <see cref="CollectionInitialized"/>, so any other place refuses it.
  /// </summary>
  private static IrCollection EmptyCollection(CollectionExpressionSyntax expression, IrType type)
    => expression.Elements.Count == 0 ? NewCollection(type)
      : throw new UnsupportedException(expression, "a collection initializer other than the value of a variable or a return");

  /// <summary>
  /// <c>new List&lt;T&gt;()</c>, <c>new List&lt;T&gt;(source)</c> of an array, a list or a sequence, <c>new Dictionary&lt;TKey, TValue&gt;()</c>
  /// and <c>new HashSet&lt;T&gt;()</c>, each also with a capacity, and what <see cref="CopyInFront"/> made; a comparer and any other argument is refused.
  /// </summary>
  private IrExpr CollectionCreation(BaseObjectCreationExpressionSyntax creation, IrType type) {
    if (this._stepped.TryGetValue(creation, out var made))
      return made;

    var arguments = creation.ArgumentList?.Arguments ?? [];
    if (arguments.Count == 0 || (this.CapacityOf(creation) is { } capacity && this.IsSized(creation, capacity)))
      return NewCollection(type);

    var created = model.GetTypeInfo(creation).Type!;
    var refused = $"new {created.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}({string.Join(", ", arguments.Select(argument => model.GetTypeInfo(argument.Expression).Type?.ToDisplayString()))})";
    if (this.CapacityOf(creation) is not null)
      throw new UnsupportedException(creation, UncheckedCapacity(refused));
    if (!type.IsList || arguments.Count != 1)
      throw new UnsupportedException(creation, refused);

    var source = this.Read(arguments[0].Expression);
    if (source.Type.Element != type.Element || (source is IrConstRef && !type.Element!.IsNumeric))
      throw new UnsupportedException(creation, refused);

    // A table of the module is no value: a view of it is copied.
    if (source is IrConstRef)
      source = new IrIntrinsic(IrIntrinsicOp.ViewToArray, source.Type, [ToView(source, IrType.ReadOnlySpan(type.Element!))]);

    return source.Type.IsArray ? CollectionOp(IrCollectionOp.ListFromArray, type, source)
      : source.Type.IsList ? CollectionOp(IrCollectionOp.ListFromArray, type, CollectionOp(IrCollectionOp.ListCopyToArray, type, source))
      : source.Type.IsLazySequence ? IrSequenceOps.Of(IrSequenceOp.ToList, source)
      : throw new UnsupportedException(creation, refused);
  }

  /// <summary>A method of a collection the IR has; any other is refused by name.</summary>
  private IrExpr CollectionCall(InvocationExpressionSyntax invocation, MemberAccessExpressionSyntax member, IrType owner) {
    var name = member.Name.Identifier.Text;
    var arguments = invocation.ArgumentList.Arguments;
    var methods = owner.Kind switch {
      IrTypeKind.List => _listMethods,
      IrTypeKind.Map => _mapMethods,
      _ => _setMethods
    };
    if (methods.TryGetValue(name, out var op) && arguments.Count == IrCollections.Signature(op, owner).Operands.Count
        && arguments.All(argument => argument.RefKindKeyword.IsKind(SyntaxKind.None))) {
      if (op is IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals)
        this.RefuseComparison(owner.Element!, invocation, $"{name} of");

      var target = this.Read(member.Expression);
      return CollectionOp(op, owner, [target, .. arguments.Select(argument => this.Value(argument.Expression))]);
    }

    return this.RemovalValue(invocation) ?? this.LookupValue(invocation) ?? this.DefaultedLookup(invocation, member, owner)
      ?? throw new UnsupportedException(invocation, Member(model.GetTypeInfo(member.Expression).Type!, name));
  }

  /// <summary>
  /// A collection with its elements, as the value of a variable, of a field where it is declared or of a return: a
  /// creation with a collection initializer, or a collection expression of a list or, without a spread, a set. The collection is made in a
  /// temporary, or in the variable declared, and every element added after - to a dictionary by
  /// <c>Add</c> for <c>{ k, v }</c>, which traps for a key present, and by the indexer for
  /// <c>[k] = v</c>; <see langword="null"/> for any other value.
  /// </summary>
  private (IrExpr Value, List<IrStmt> After)? CollectionInitialized(ExpressionSyntax value, List<IrStmt> into, IrLocal? declared) {
    this.RefuseFilledBuffer(value);
    IrType type;
    IEnumerable<ExpressionSyntax> elements;
    IrExpr start;
    List<IrStmt> copied = [];
    switch (value) {
      case BaseObjectCreationExpressionSyntax creation when !this._stepped.ContainsKey(creation) && this.CopiedBy(creation) is { } argument && this.Copied(creation, argument, into, declared) is { } copy:
        type = this.Map(model.GetTypeInfo(creation).Type, creation);
        (start, copied) = copy;
        elements = creation.Initializer?.Expressions ?? [];
        break;
      case BaseObjectCreationExpressionSyntax { Initializer: { } initializer } creation when this.Map(model.GetTypeInfo(creation).Type, creation) is { IsCollection: true } collection:
        type = collection;
        start = this.CollectionCreation(creation, collection);
        elements = initializer.Expressions;
        break;
      case CollectionExpressionSyntax expression when this.Map(model.GetTypeInfo(expression).ConvertedType, expression) is { IsList: true } list:
        if (this._stepped.TryGetValue(expression, out var joined))
          return (joined, []);

        if (SpreadOf(expression) is { } spread)
          return this.SpreadInitialized(expression, spread, list, into, declared);

        type = list;
        start = NewCollection(list);
        elements = expression.Elements.Cast<ExpressionElementSyntax>().Select(element => element.Expression);
        break;
      case CollectionExpressionSyntax expression when this.Map(model.GetTypeInfo(expression).ConvertedType, expression) is { Kind: IrTypeKind.Set } set && expression.Elements.All(element => element is ExpressionElementSyntax):
        type = set;
        start = NewCollection(set);
        elements = expression.Elements.Cast<ExpressionElementSyntax>().Select(element => element.Expression);
        break;
      default:
        return null;
    }

    if (this.Map(model.GetTypeInfo(value).ConvertedType, value) is { IsCollection: true } converted && converted != type)
      throw this.OtherCollection(type, value);

    var target = declared ?? (start as IrLocalRef)?.Local ?? this.Local($"$t{this._locals.Count}", type);
    var reference = new IrLocalRef(target);
    var adds = new List<IrStmt>();
    foreach (var element in elements)
      adds.Add(new IrExprStmt(type.Kind switch {
        IrTypeKind.List => CollectionOp(IrCollectionOp.ListAdd, type, reference, Element(element)),
        IrTypeKind.Set => CollectionOp(IrCollectionOp.SetAdd, type, reference, Element(element)),
        // The compiler takes nothing else in the initializer of a dictionary: { k, v } calls Add, [k] = v sets the indexer.
        _ => element is InitializerExpressionSyntax { Expressions: [var key, var entry] }
          ? CollectionOp(IrCollectionOp.MapAdd, type, reference, this.Value(key), this.IsStill(key, this.EffectsOf(entry)) ? Element(entry) : this.Value(entry))
          : this.IndexerEntry((AssignmentExpressionSyntax)element, type, reference)
      }));

    if (declared is not null)
      return (start, [.. copied, .. adds]);

    if (start is not IrLocalRef)
      into.Add(new IrDeclare(target, start));

    into.AddRange(adds);
    return (new IrLocalRef(target), []);

    // An object with entries is made between the elements before it and its own addition.
    IrExpr Element(ExpressionSyntax element) => this.IsFilled(element) ? this.Initialized(element, adds).Value : this.Value(element);
  }

  /// <summary>An entry <c>[k] = v</c> of the initializer of a dictionary: the indexer set.</summary>
  private IrCollection IndexerEntry(AssignmentExpressionSyntax entry, IrType type, IrExpr map)
    => CollectionOp(IrCollectionOp.MapPut, type, map, this.Value(((ImplicitElementAccessSyntax)entry.Left).ArgumentList.Arguments[0].Expression), this.Value(entry.Right));

  /// <summary>
  /// The element of a list or the value of a key of a dictionary as the target of an assignment or a
  /// step: read and written at one index or key evaluated once. A write to a dictionary inserts the
  /// key or replaces its value.
  /// </summary>
  private (Func<IrExpr> Read, Func<IrExpr, IrStmt> Write)? CollectionTarget(ExpressionSyntax target, List<IrStmt> into, bool alsoRead) {
    if (target is not ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element || this.CollectionOf(element.Expression) is not { Kind: IrTypeKind.List or IrTypeKind.Map } owner)
      return null;

    var collection = this.Read(element.Expression);
    if (owner.IsList) {
      var (list, index) = this.Written(collection, element, into, alsoRead);
      return (() => CollectionOp(IrCollectionOp.ListGet, owner, list, index), value => new IrExprStmt(CollectionOp(IrCollectionOp.ListSet, owner, list, index, value)));
    }

    var key = this.Value(element.ArgumentList.Arguments[0].Expression);
    if (alsoRead) {
      collection = this.Once(collection, into);
      key = this.Once(key, into);
    }

    return (() => CollectionOp(IrCollectionOp.MapGet, owner, collection, key), value => new IrExprStmt(CollectionOp(IrCollectionOp.MapPut, owner, collection, key, value)));
  }

  /// <summary>
  /// <c>if (d.TryGetValue(k, out var v)) S else E</c>, also negated, or with <c>&amp;&amp; c</c> behind it and no <c>else</c>, where <c>if (c) S</c> is what runs: the value is read where the key is
  /// present and the default value of its type assigned where it is not, as .NET assigns it. The out
  /// variable is declared in front of the <c>if</c>, where C# scopes it. <see langword="false"/> for any other statement.
  /// </summary>
  private bool TryGetIf(IfStatementSyntax conditional, List<IrStmt> into) {
    var condition = conditional.Condition;
    var negated = false;
    if (condition is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not) {
      condition = not.Operand;
      negated = true;
    }

    List<ExpressionSyntax> also = [];
    if (!negated && conditional.Else is null)
      (condition, also) = (AllOf(condition).First(), [.. AllOf(condition).Skip(1)]);

    if (Bare(condition) is not InvocationExpressionSyntax invocation || !this.IsLookup(invocation, out var dictionary, out var key, out var output, out var map))
      return false;

    var collection = this.Once(this.Read(dictionary), into);
    var lookup = this.Once(this.Value(key), into);
    var value = map.Element!;
    IrLocal variable;
    ISymbol symbol;
    switch (output) {
      case DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation }:
        symbol = model.GetDeclaredSymbol(designation)!;
        variable = this.Local(symbol.Name, value);
        this._variables[symbol] = variable;
        into.Add(new IrDeclare(variable, null));
        break;
      case IdentifierNameSyntax when this.Value(output) is IrLocalRef { Local: var assigned } && assigned.Type == value:
        variable = assigned;
        symbol = model.GetSymbolInfo(output).Symbol!;
        break;
      default:
        throw new UnsupportedException(output, "an out argument of TryGetValue other than a variable of the value type");
    }

    IrStmt[] found = [new IrAssign(variable, CollectionOp(IrCollectionOp.MapGet, map, collection, lookup))];
    var isNulled = this.IsNulled(value);
    if (isNulled && this.IsReadWhereMissing(symbol, conditional, negated ? conditional.Statement : conditional.Else?.Statement))
      throw this.NullOfMissing(value, output);

    IrStmt[] missing = isNulled ? [] : [new IrAssign(variable, this.Defaulted(value, output))];
    var tested = new List<IrStmt>();
    if (also.Count > 0) {
      this.StepsInFront(also[0], tested);
      tested.Add(new IrIf(also.Select(this.Value).Aggregate((all, next) => new IrBinary(IrBinaryOp.LogicalAnd, all, next)), this.Body(conditional.Statement), null));
    }

    var then = also.Count > 0 ? tested : this.Body(conditional.Statement).Statements;
    IReadOnlyList<IrStmt> otherwise = conditional.Else is null ? [] : this.Body(conditional.Else.Statement).Statements;
    var (whenFound, whenMissing) = negated ? (otherwise, then) : (then, otherwise);
    var test = CollectionOp(IrCollectionOp.MapContainsKey, map, collection, lookup);
    var present = new IrBlock([.. found, .. whenFound]);
    var absent = new IrBlock([.. missing, .. whenMissing]);
    into.Add(negated
      ? new IrIf(new IrUnary(IrUnaryOp.LogicalNot, test), absent, present.Statements.Count == 0 ? null : present)
      : new IrIf(test, present, absent.Statements.Count == 0 ? null : absent));
    return true;
  }

  /// <summary>
  /// Whether the out variable of a <c>TryGetValue</c> may be read, before it is written, with the null .NET gives it
  /// where the key is missing (#3745), as the data flow of the compiler tells.
  /// </summary>
  /// <param name="variable">The variable.</param>
  /// <param name="conditional">The <c>if</c> the call is the condition of.</param>
  /// <param name="missing">What runs where the key is missing, or <see langword="null"/>.</param>
  /// <returns><see langword="false"/> only where no such read is.</returns>
  private bool IsReadWhereMissing(ISymbol variable, IfStatementSyntax conditional, StatementSyntax? missing) {
    var whole = model.Inner.AnalyzeDataFlow(conditional)!;
    // A closure may read it at any time.
    if (whole.Captured.Contains(variable, SymbolEqualityComparer.Default))
      return true;

    var isReadBehind = whole.DataFlowsOut.Contains(variable, SymbolEqualityComparer.Default);
    if (missing is null)
      return isReadBehind;

    var flow = model.Inner.AnalyzeDataFlow(missing)!;
    if (flow.DataFlowsIn.Contains(variable, SymbolEqualityComparer.Default))
      return true;

    // A throw or a return reaches the catch and finally blocks of a try the variable outlives.
    if (isReadBehind && conditional.Ancestors().OfType<TryStatementSyntax>().Any(attempt => variable.DeclaringSyntaxReferences.Any(reference => !attempt.Span.Contains(reference.Span))))
      return true;

    if (!isReadBehind || flow.AlwaysAssigned.Contains(variable, SymbolEqualityComparer.Default))
      return false;

    var leaving = model.Inner.AnalyzeControlFlow(missing)!;
    // A break or a continue leaves the scope of a variable the call declares, not that of any other.
    var isDeclared = variable.DeclaringSyntaxReferences.Any(reference => conditional.Condition.Span.Contains(reference.Span));
    return leaving.EndPointIsReachable || leaving.ExitPoints.Any(exit => exit is not ReturnStatementSyntax && !(isDeclared && exit is BreakStatementSyntax or ContinueStatementSyntax));
  }

  /// <summary>The default value of a type, as .NET gives it to an out variable: zero, false, the default struct, null.</summary>
  private IrExpr Defaulted(IrType type, SyntaxNode node) {
    this.RefuseDefault(type, node);
    return type.IsStruct ? this.Default(type, node)
      : type.IsObject ? new IrNull(type)
      : new IrConst(type, type.IsFloat ? IrOperators.Bits(type, 0.0) : 0);
  }

  /// <summary>
  /// A <c>foreach</c> over a collection: a checked loop, as .NET's enumerators check for changes. The
  /// element is converted to the type of the iteration variable where the source says so. Over a
  /// dictionary the variable is an entry, whose <c>Key</c> and <c>Value</c> are the two locals of the
  /// loop, or the pair it is deconstructed into; over its <c>Keys</c> or <c>Values</c> one of them.
  /// </summary>
  private IrStmt? CollectionForEach(CommonForEachStatementSyntax loop) {
    var source = loop.Expression;
    string? part = null;
    if (source is MemberAccessExpressionSyntax { Name.Identifier.Text: "Keys" or "Values" } keys && this.CollectionOf(keys.Expression) is { Kind: IrTypeKind.Map }) {
      part = keys.Name.Identifier.Text;
      source = keys.Expression;
    }

    if (this.CollectionOf(source) is not { } type)
      return null;

    var collection = this.Read(source);
    var body = new List<IrStmt>();
    IrLocal? element = null;
    IrLocal? value = null;
    if (type.Kind == IrTypeKind.Map && part is null) {
      element = this.Local($"$t{this._locals.Count}", type.Key!);
      value = this.Local($"$t{this._locals.Count}", type.Element!);
      switch (loop) {
        case ForEachStatementSyntax entry:
          this._entries[model.GetDeclaredSymbol(entry)!] = (element, value);
          break;
        case ForEachVariableStatementSyntax { Variable: DeclarationExpressionSyntax { Designation: ParenthesizedVariableDesignationSyntax { Variables: [SingleVariableDesignationSyntax k, SingleVariableDesignationSyntax v] } } }:
          this.Bound(model.GetDeclaredSymbol(k)!, element, body, loop, null);
          this.Bound(model.GetDeclaredSymbol(v)!, value, body, loop, null);
          break;
        default:
          throw new UnsupportedException(loop, "a foreach over a dictionary that deconstructs its entry into anything but two new variables");
      }
    } else if (loop is ForEachVariableStatementSyntax parts && part is null && this.IsTuple(type.Element!)) {
      element = this.Local($"$t{this._locals.Count}", type.Element!);
      this.DeconstructElement(parts, element, body);
    } else if (loop is not ForEachStatementSyntax single) {
      // A deconstruction of an element, which no element type of the IR has, is refused as the statement it is.
      return null;
    } else {
      var symbol = model.GetDeclaredSymbol(single)!;
      var held = part == "Values" ? type.Element! : type.Key ?? type.Element!;
      // The variable is the local of the loop where it has the element type.
      var item = this.Local(this.Map(symbol.Type, single.Type) == held ? symbol.Name : $"$t{this._locals.Count}", held);
      if (part == "Values")
        value = item;
      else
        element = item;

      if (item.Name == symbol.Name)
        this._variables[symbol] = item;
      else
        this.Bound(symbol, item, body, loop, single.Type);
    }

    body.AddRange(this.Body(loop.Statement).Statements);
    return new IrForEachCollection(collection, EnumerationMode.Checked, element, value, new IrBlock(body));
  }

  /// <summary>An iteration variable as a variable of its own that the element is converted to at the start of every pass.</summary>
  private void Bound(ISymbol symbol, IrLocal local, List<IrStmt> body, SyntaxNode loop, TypeSyntax? written) {
    var declared = this.Map(((ILocalSymbol)symbol).Type, (SyntaxNode?)written ?? loop);
    var converted = this.Local(symbol.Name, declared);
    this._variables[symbol] = converted;
    body.Add(new IrDeclare(converted, this.Converted(new IrLocalRef(local), declared, this.IsChecked(loop))));
  }

}
