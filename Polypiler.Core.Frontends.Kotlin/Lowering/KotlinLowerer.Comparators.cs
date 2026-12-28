using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>Comparator&lt;T&gt;</c> (#3191): a value of the function type <c>(T, T) -&gt; Int</c>, a class or an object
/// that implements it a value of its own whose <c>compare</c> is that function; the builders of
/// <c>kotlin.comparisons</c> - <c>compareBy</c>, <c>compareByDescending</c>, <c>thenBy</c>,
/// <c>thenByDescending</c>, <c>then</c>, <c>reversed</c>, <c>Comparator { a, b -&gt; … }</c> - lambdas over
/// functions of the module that compare as <c>compareValues</c> does: <c>null</c> first, integers and
/// booleans -1, 0 or 1, <c>Byte</c> and <c>Short</c> their difference, floating-point numbers as
/// <c>compareTo</c> orders them, strings as <c>String.compareTo</c> (<see cref="StringCompared"/>), entries
/// of an enum by their ordinals' difference. <c>sortedWith</c> is a stable insertion sort that reads only
/// the sign; <c>minWithOrNull</c> and <c>maxWithOrNull</c> keep the first of equal elements.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Comparator

  /// <summary>The names <c>Comparator</c> has: Kotlin's, which is the JDK's.</summary>
  private static bool IsComparatorName(string name) => name is "Comparator" or "kotlin.Comparator" or "kotlin.comparisons.Comparator" or "java.util.Comparator";

  /// <summary>The function type a comparator of elements of a type is.</summary>
  private static IrType ComparatorType(IrType element) => IrType.Function(new IrFunctionType([element, element], IrType.I32));

  /// <summary>The element type of a value that compares two of them: one of the function type <c>(T, T) -&gt; Int</c>.</summary>
  private static IrType? ComparedBy(IrType type) => type.Signature is { Parameters: [var left, var right], Result: var result } && left == right && result == IrType.I32 ? left : null;

  /// <summary><c>Comparator&lt;T&gt;</c> as a type; <see langword="null"/> where the type is another.</summary>
  private IrType? ComparatorTypeNamed(KTypeRef type) {
    if (!IsComparatorName(type.Name) || this.TypeNamed(type.Name) is not null)
      return null;

    return type.Arguments is [{ } element] ? ComparatorType(this.TypeOf(element))
      : throw Refuse(KotlinFrontend.Type, type, "Comparator takes the type of the elements it compares");
  }

  /// <summary>
  /// <c>: Comparator&lt;T&gt;</c> as a supertype of a class or an object: its <c>override fun compare(a: T, b: T): Int</c>
  /// is the comparator its instances are; <see langword="false"/> where the supertype is another.
  /// </summary>
  private bool ComparatorSupertype(Container container, KSupertype supertype) {
    if (!IsComparatorName(supertype.Type.Name) || this.TypeNamed(supertype.Type.Name) is not null)
      return false;

    if (supertype.Arguments is not null)
      throw Refuse(KotlinFrontend.Type, supertype, "the interface 'Comparator' has no constructor to call");

    if (container.Interface is not null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the interface '{container.Name}' extending Comparator is outside the imported subset");

    container.Compared = ComparedBy(this.ComparatorTypeNamed(supertype.Type)!);
    return true;
  }

  /// <summary>The element type a class or an object compares as a <c>Comparator</c>, its own or a base class's; <see langword="null"/> where it is none.</summary>
  private static IrType? ComparedOf(Container container) => container.Supers.Select(super => super.Compared).FirstOrDefault(found => found is not null);

  /// <summary>Whether a function of a class is the <c>compare</c> of the <c>Comparator</c> it implements.</summary>
  private static bool IsComparatorCompare(Container container, string name, IReadOnlyList<IrType> parameters)
    => name == "compare" && ComparedOf(container) is { } element && parameters.SequenceEqual([element, element]);

  /// <summary>
  /// A value as a comparator: one of the function type itself, an instance of a class that implements
  /// <c>Comparator</c> a lambda that calls its <c>compare</c>; <see langword="null"/> where it is neither.
  /// </summary>
  private IrExpr? ComparatorValue(IrExpr value, KNode at) {
    if (ComparedBy(value.Type) is not null)
      return value;

    if (value.Type.IsOptional || this.ContainerOf(value.Type) is not { } container || ComparedOf(container) is not { } element)
      return null;

    var compare = this.MethodsOf(container, "compare")?.FirstOrDefault(signature => signature.Parameters.SequenceEqual([element, element]) && signature.Method is not null)
      ?? throw Refuse(KotlinFrontend.Type, at, $"the class '{container.Name}' implements Comparator without a compare of its own");
    var self = this.Once(value, "comparator");
    return this.Comparing(element, (a, b) => new IrMethodCall(IrType.I32, compare.Method!, self, [a, b]) { Kind = this.CallKind(compare.Method!) });
  }

  /// <summary>A comparator of a type whose body is one expression of its two parameters.</summary>
  private IrExpr Comparing(IrType element, Func<IrExpr, IrExpr, IrExpr> body) {
    var a = this.NewLocal("a", element, declare: false);
    var b = this.NewLocal("b", element, declare: false);
    return IrLambda.Of([a, b], IrType.I32, [], new IrBlock([new IrReturn(body(new IrLocalRef(a), new IrLocalRef(b)))]));
  }

  /// <summary>A comparator argument of a call, of elements of a type, evaluated once.</summary>
  private IrExpr ComparatorArgument(KExpression argument, IrType element, string name) {
    var wanted = ComparatorType(element);
    var value = this.Value(this.Expression(argument, wanted));
    return (this.ComparatorValue(value, argument) is { } comparator && comparator.Type == wanted ? this.Once(comparator, "comparator") : null)
      ?? throw Refuse(KotlinFrontend.Function, argument, $"{name} takes a Comparator of {Spelled(element)} here, not a {Spelled(value.Type)}");
  }

  /// <summary>
  /// A selector of <c>compareBy</c> and <c>thenBy</c>: a lambda, a callable reference or a value of a
  /// function type that takes an element, evaluated once.
  /// </summary>
  private IrExpr Selector(KExpression argument, IrType element, string name) {
    if (argument is KReference { Name: not "class" } reference)
      argument = this.ReferenceLambda(reference, null).Lambda;

    if (argument is KLambda lambda)
      return this.Once(this.LambdaValue(lambda, IrType.Function(new IrFunctionType([element], this.InferResult(lambda, [element], name, nullable: true)))), "selector");

    var value = this.Value(this.Expression(argument, null));
    return value.Type.Signature is { Parameters: [var parameter] } && parameter == element ? this.Once(value, "selector")
      : throw Refuse(KotlinFrontend.Function, argument, $"{name} takes a lambda of one {Spelled(element)} here, not a {Spelled(value.Type)}");
  }

  /// <summary>
  /// <c>compareValues(a, b)</c> of a type as a function of the module: <c>null</c> below any value, then the
  /// order of the values' <c>compareTo</c>.
  /// </summary>
  private string ValuesCompared(IrType type, KNode at) {
    var plain = type.IsOptional ? type.Underlying! : type;
    if (plain == IrType.U16)
      throw Refuse(KotlinFrontend.Function, at, "compareValues of a Char or a UShort, whose comparisons the IR's u16 does not tell apart, is outside the imported subset");

    if (!plain.IsInteger && !plain.IsFloat && !plain.IsString && plain != IrType.Bool && plain.EnumType is null)
      throw Refuse(KotlinFrontend.Function, at, $"comparing {Spelled(type)} values is outside the imported subset: the subset orders numbers, booleans, strings and enums");

    var order = plain.IsFloat ? this.FloatOrder(plain) : null;
    var text = plain.IsString ? this.StringCompared() : null;
    return this.Helper($"compare values {type}", IrType.I32, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
      IrExpr a = new IrLocalRef(parameters[0]), b = new IrLocalRef(parameters[1]);
      IrExpr Number(int value) => new IrConst(IrType.I32, value);
      IrExpr Sign(IrExpr left, IrExpr right) => new IrConditional(new IrBinary(IrBinaryOp.Less, left, right), Number(-1), new IrConditional(new IrBinary(IrBinaryOp.Greater, left, right), Number(1), Number(0)));
      IrExpr Compared(IrExpr left, IrExpr right) => plain switch {
        { IsString: true } => new IrCall(text!, IrType.I32, [left, right]),
        { IsFloat: true } => Sign(new IrCall(order!, plain == IrType.F64 ? IrType.I64 : IrType.I32, [left]), new IrCall(order!, plain == IrType.F64 ? IrType.I64 : IrType.I32, [right])),
        { EnumType: not null } => new IrBinary(IrBinaryOp.Subtract, Ordinal(left), Ordinal(right)),
        _ when plain == IrType.Bool => new IrConditional(new IrBinary(IrBinaryOp.Equal, left, right), Number(0), new IrConditional(left, Number(1), Number(-1))),
        _ when plain == IrType.I8 || plain == IrType.I16 => new IrBinary(IrBinaryOp.Subtract, new IrConvert(IrType.I32, left), new IrConvert(IrType.I32, right)),
        _ => Sign(left, right)
      };

      if (!type.IsOptional)
        return [new IrReturn(Compared(a, b))];

      return [
        new IrIf(new IrIsNone(a), new IrBlock([new IrReturn(new IrConditional(new IrIsNone(b), Number(0), Number(-1)))]), null),
        new IrIf(new IrIsNone(b), new IrBlock([new IrReturn(Number(1))]), null),
        new IrReturn(Compared(new IrUnwrap(a) { IsTested = true }, new IrUnwrap(b) { IsTested = true }))
      ];
    });
  }

  /// <summary>A comparator by a selector: the selector's values of both elements, compared as <c>compareValues</c> does, or by a comparator of them.</summary>
  private IrExpr By(IrType element, IrExpr selector, IrExpr? comparator, bool descending, KNode at) {
    var key = selector.Type.Signature!.Result;
    if (comparator is not null && ComparedBy(comparator.Type) != key)
      throw Refuse(KotlinFrontend.Function, at, $"a Comparator of {Spelled(ComparedBy(comparator.Type)!)} compares no {Spelled(key)} values");

    var compared = comparator is null ? this.ValuesCompared(key, at) : null;
    return this.Comparing(element, (a, b) => {
      var (first, second) = descending ? (b, a) : (a, b);
      IrExpr left = new IrInvoke(key, selector, [first]), right = new IrInvoke(key, selector, [second]);
      return comparator is null ? new IrCall(compared!, IrType.I32, [left, right]) : new IrInvoke(IrType.I32, comparator, [left, right]);
    });
  }

  /// <summary>One comparator, then another where the first finds the elements equal.</summary>
  private IrExpr Then(IrType element, IrExpr first, IrExpr second) {
    var type = ComparatorType(element);
    var name = this.Helper($"then {element}", IrType.I32, [new IrLocal("first", type), new IrLocal("second", type), new IrLocal("a", element), new IrLocal("b", element)], parameters => {
      var order = new IrLocal("order", IrType.I32);
      IrExpr Ref(int index) => new IrLocalRef(parameters[index]);
      return [
        new IrDeclare(order, new IrInvoke(IrType.I32, Ref(0), [Ref(2), Ref(3)])),
        new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(order), new IrConst(IrType.I32, 0)), new IrBlock([new IrReturn(new IrLocalRef(order))]), null),
        new IrReturn(new IrInvoke(IrType.I32, Ref(1), [Ref(2), Ref(3)]))
      ];
    });
    var (once, other) = (this.Once(first, "comparator"), this.Once(second, "comparator"));
    return this.Comparing(element, (a, b) => new IrCall(name, IrType.I32, [once, other, a, b]));
  }

  /// <summary>The element type of a builder of comparators: its type argument, else that of the comparator expected.</summary>
  private IrType BuiltElement(KCall call, IrType? expected, string name)
    => call.TypeArguments is [{ } argument] ? this.TypeOf(argument)
      : ComparedBy(expected is { IsOptional: true } ? expected.Underlying! : expected ?? IrType.Void)
        ?? throw Refuse(KotlinFrontend.Function, call, $"{name} without its type argument where no Comparator is expected is outside the imported subset");

  /// <summary>
  /// The functions of <c>kotlin.comparisons</c> by their names: <c>compareBy</c>, <c>compareByDescending</c>,
  /// <c>Comparator { … }</c> and <c>compareValues</c>; <see langword="null"/> where the call is none of them.
  /// </summary>
  private IrExpr? ComparatorCall(string name, KCall call, IrType? expected) {
    var arguments = call.Trailing is { } trailing ? [.. call.Arguments, trailing] : call.Arguments.ToList();
    if (name is "nullsFirst" or "nullsLast" or "naturalOrder" or "reverseOrder")
      throw Refuse(KotlinFrontend.Function, call, $"{name} of kotlin.comparisons is outside the imported subset");

    if (name is not ("compareBy" or "compareByDescending" or "Comparator" or "compareValues"))
      return null;

    if (arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"{name} with named or spread arguments is outside the imported subset");

    switch (name) {
      case "compareValues" when arguments.Count == 2: {
        var first = this.Expression(arguments[0], null);
        var second = this.Expression(arguments[1], first.Type);
        var type = first.Type.IsOptional || second.Type.IsOptional ? IrType.Optional(first.Type.IsOptional ? first.Type.Underlying! : first.Type) : first.Type;
        return new IrCall(this.ValuesCompared(type, call), IrType.I32, [this.Coerce(first, type, arguments[0]), this.Coerce(second, type, arguments[1])]);
      }
      case "Comparator" when arguments is [KLambda lambda]: {
        var element = this.BuiltElement(call, expected, name);
        return this.LambdaValue(lambda, ComparatorType(element));
      }
      case "compareBy" or "compareByDescending" when arguments.Count >= 1: {
        var element = this.BuiltElement(call, expected, name);
        var descending = name == "compareByDescending";
        // compareBy(comparator) { selector }: the selector's values by the comparator.
        if (arguments.Count == 2 && arguments[0] is not (KLambda or KReference) && this.ProbedComparator(arguments[0]) is { } key) {
          var comparator = this.ComparatorArgument(arguments[0], key, name);
          return this.By(element, this.Selector(arguments[1], element, name), comparator, descending, call);
        }

        if (descending && arguments.Count > 1)
          throw Refuse(KotlinFrontend.Function, call, "compareByDescending takes one selector");

        var selectors = arguments.Select(argument => this.Selector(argument, element, name)).ToList();
        return selectors.Skip(1).Aggregate(this.By(element, selectors[0], null, descending, call), (built, next) => this.Then(element, built, this.By(element, next, null, false, call)));
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, $"{name} with {arguments.Count} arguments is outside the imported subset");
    }
  }

  /// <summary>The element type an argument compares where it is a comparator by its value alone; <see langword="null"/> where it is none.</summary>
  private IrType? ProbedComparator(KExpression argument) {
    try {
      return this.Probe(() => this.ComparatorValue(this.Value(this.Expression(argument, null)), argument) is { } comparator ? ComparedBy(comparator.Type) : null);
    } catch (KotlinRefusal) {
      return null;
    }
  }

  /// <summary>
  /// The functions of a comparator: <c>compare</c>, <c>thenBy</c>, <c>thenByDescending</c>, <c>then</c>,
  /// <c>thenDescending</c> and <c>reversed</c>; <see langword="null"/> where the receiver is no comparator
  /// or the call none of them.
  /// </summary>
  private IrExpr? ComparatorMember(IrExpr receiver, KMember member, KCall call) {
    var name = member.Name;
    if (name is not ("compare" or "thenBy" or "thenByDescending" or "then" or "thenDescending" or "reversed" or "thenComparator"))
      return null;

    if (this.ContainerOf(receiver.Type) is { } container && this.MethodsOf(container, name) is not null)
      return null;

    if (this.ComparatorValue(receiver, member) is not { } value)
      return null;

    var element = ComparedBy(value.Type)!;
    var arguments = call.Trailing is { } trailing ? [.. call.Arguments, trailing] : call.Arguments.ToList();
    if (arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"{name} with named or spread arguments is outside the imported subset");

    if (name == "thenComparator")
      throw Refuse(KotlinFrontend.Function, call, "thenComparator of a Comparator is outside the imported subset");

    var self = this.Once(value, "comparator");
    switch (name) {
      case "compare" when arguments.Count == 2:
        return new IrInvoke(IrType.I32, self, [this.Coerce(this.Expression(arguments[0], element), element, arguments[0]), this.Coerce(this.Expression(arguments[1], element), element, arguments[1])]);
      case "reversed" when arguments.Count == 0:
        return this.Comparing(element, (a, b) => new IrInvoke(IrType.I32, self, [b, a]));
      case "then" or "thenDescending" when arguments.Count == 1: {
        var other = this.ComparatorArgument(arguments[0], element, name);
        return this.Then(element, self, name == "then" ? other : this.Comparing(element, (a, b) => new IrInvoke(IrType.I32, other, [b, a])));
      }
      case "thenBy" or "thenByDescending" when arguments.Count == 1:
        return this.Then(element, self, this.By(element, this.Selector(arguments[0], element, name), null, name == "thenByDescending", call));
      case "thenBy" or "thenByDescending" when arguments.Count == 2 && arguments[0] is not (KLambda or KReference) && this.ProbedComparator(arguments[0]) is { } key: {
        var comparator = this.ComparatorArgument(arguments[0], key, name);
        return this.Then(element, self, this.By(element, this.Selector(arguments[1], element, name), comparator, name == "thenByDescending", call));
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, $"{name} of a Comparator with {arguments.Count} arguments is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>sortedWith</c>, <c>minWithOrNull</c> and <c>maxWithOrNull</c> of a list, a set or an array: the
  /// elements gathered in order, then the comparator - evaluated after the receiver - sorting them stably or
  /// picking the first least or greatest; <see langword="null"/> where the call is none of them.
  /// </summary>
  private IrExpr? ComparedElements(KMember member, KCall call) {
    var name = member.Name;
    if (name is "sortWith" or "minWith" or "maxWith" or "minOfWith" or "maxOfWith" or "minOfWithOrNull" or "maxOfWithOrNull" && call.Arguments.Count >= 1
        && this.ProbedType(member.Receiver) is { } probed && (probed.IsList || probed.IsArray || probed.Kind == IrTypeKind.Set))
      throw Refuse(KotlinFrontend.Function, call, $"{name} with a Comparator is outside the imported subset");

    if (name is not ("sortedWith" or "minWithOrNull" or "maxWithOrNull") || call is not { Arguments: [var argument], Trailing: null } || argument is KNamedArgument or KSpread)
      return null;

    var probedType = this.ProbedType(member.Receiver);
    // The receiver of xs?.sortedWith(…) is known to hold a value here.
    if ((probedType is { IsOptional: true } ? probedType.Underlying : probedType) is not { } type || !(type.IsList || type.IsArray || type.Kind == IrTypeKind.Set))
      return null;

    var element = type.Element!;
    if (element == IrType.U16)
      throw Refuse(KotlinFrontend.Type, call, $"{name} of Char elements is outside the imported subset: the IR's list holds their codes");

    var listType = this.Checked(IrType.List(element), call);
    var source = this.Value(this.Expression(member.Receiver, null));
    var items = type.IsArray ? new IrCollection(IrCollectionOp.ListFromArray, listType, [source]) : this.Copy(source, listType);
    var before = this._pending.Count;
    var comparator = this.ComparatorArgument(argument, element, name);
    // What the comparator needs evaluated goes before the statement, and the receiver before that; a lambda alone evaluates nothing.
    if (this._pending.Skip(before).Any(statement => statement is not IrDeclare { Initializer: IrLambda })) {
      var gathered = this.NewLocal("items", listType);
      this._pending.Insert(before, new IrDeclare(gathered, items));
      items = new IrLocalRef(gathered);
    }

    return name == "sortedWith" ? new IrCall(this.SortedWith(listType), listType, [items, comparator])
      : new IrCall(this.Extreme(listType, name == "maxWithOrNull"), Nullable(element, call), [items, comparator]);
  }

  /// <summary>
  /// A stable insertion sort of a list by a comparator, in place, the list its result: an element moves
  /// only past those the comparator puts strictly after it, so only the sign of its value counts.
  /// </summary>
  private string SortedWith(IrType listType) {
    var element = listType.Element!;
    return this.Helper($"sort with {listType}", listType, [new IrLocal("items", listType), new IrLocal("comparator", ComparatorType(element))], parameters => {
      var (items, comparator) = (parameters[0], parameters[1]);
      var i = new IrLocal("i", IrType.I32);
      var j = new IrLocal("j", IrType.I32);
      var held = new IrLocal("held", element);
      IrExpr At(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, element, [new IrLocalRef(items), index]);
      IrExpr Before() => new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(j), new IrConst(IrType.I32, 1));
      IrStmt Set(IrExpr index, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [new IrLocalRef(items), index, value]));
      var after = new IrBinary(IrBinaryOp.Greater, new IrInvoke(IrType.I32, new IrLocalRef(comparator), [At(Before()), new IrLocalRef(held)]), new IrConst(IrType.I32, 0));
      return [
        new IrDeclare(i, new IrConst(IrType.I32, 1)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(items)])), new IrBlock([
          new IrDeclare(held, At(new IrLocalRef(i))),
          new IrDeclare(j, new IrLocalRef(i)),
          new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Greater, new IrLocalRef(j), new IrConst(IrType.I32, 0)), after), new IrBlock([
            Set(new IrLocalRef(j), At(Before())),
            new IrAssign(j, Before())
          ])),
          Set(new IrLocalRef(j), new IrLocalRef(held)),
          new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))
        ])),
        new IrReturn(new IrLocalRef(items))
      ];
    });
  }

  /// <summary>
  /// The least or the greatest element of a list by a comparator, <c>null</c> for none: the first, replaced
  /// by each later one the comparator puts strictly before it (or after it, for the greatest), as the
  /// library walks it.
  /// </summary>
  private string Extreme(IrType listType, bool greatest) {
    var element = listType.Element!;
    // The least of nullable elements may be the null itself, which is the result's null.
    var result = element.IsOptional ? element : IrType.Optional(element);
    return this.Helper($"{(greatest ? "max" : "min")} with {listType}", result, [new IrLocal("items", listType), new IrLocal("comparator", ComparatorType(element))], parameters => {
      var (items, comparator) = (parameters[0], parameters[1]);
      var i = new IrLocal("i", IrType.I32);
      var best = new IrLocal("best", element);
      var next = new IrLocal("next", element);
      IrExpr At(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, element, [new IrLocalRef(items), index]);
      IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(items)]);
      var replaced = new IrBinary(greatest ? IrBinaryOp.Less : IrBinaryOp.Greater, new IrInvoke(IrType.I32, new IrLocalRef(comparator), [new IrLocalRef(best), new IrLocalRef(next)]), new IrConst(IrType.I32, 0));
      return [
        new IrIf(new IrBinary(IrBinaryOp.Equal, Count(), new IrConst(IrType.I32, 0)), new IrBlock([new IrReturn(new IrNone(result))]), null),
        new IrDeclare(best, At(new IrConst(IrType.I32, 0))),
        new IrDeclare(i, new IrConst(IrType.I32, 1)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), Count()), new IrBlock([
          new IrDeclare(next, At(new IrLocalRef(i))),
          new IrIf(replaced, new IrBlock([new IrAssign(best, new IrLocalRef(next))]), null),
          new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))
        ])),
        new IrReturn(AsNullable(new IrLocalRef(best), result))
      ];
    });
  }

  #endregion

}
