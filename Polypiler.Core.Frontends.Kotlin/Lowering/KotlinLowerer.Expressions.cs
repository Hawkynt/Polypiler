using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>The expressions whose Kotlin type is <c>Char</c>, which the IR holds as the <c>u16</c> of the code unit.</summary>
  private readonly HashSet<IrExpr> _chars = new(ReferenceEqualityComparer.Instance);

  /// <summary>The locals whose Kotlin type is <c>Char</c>.</summary>
  private readonly HashSet<IrLocal> _charLocals = [];

  private T Char<T>(T expression) where T : IrExpr {
    this._chars.Add(expression);
    return expression;
  }

  /// <summary>
  /// Whether a value is a <c>Char</c> or a <c>Char?</c>: any <c>u16</c> of files that name no <c>UShort</c>, the one other type the
  /// IR holds in 16 unsigned bits (#4828); beside one only a value the lowering knows as a character.
  /// </summary>
  private bool IsChar(IrExpr expression) => !this.NamesUShort && Plain(expression.Type) == IrType.U16
    || this._chars.Contains(expression) || expression is IrLocalRef reference && this._charLocals.Contains(reference.Local)
    || expression is IrFieldLoad load && this._charFields.Contains(load.Field)
    || expression is IrGlobalRef global && this._charStatics.Contains(global.Global)
    || expression is IrConstRef constant && this._charStatics.Contains(constant.Constant)
    || expression is IrBlockValue block && this.IsChar(block.Value);

  /// <summary>Whether a file names <c>UShort</c>, whose values the IR's <c>u16</c> does not tell from a <c>Char</c>'s (#4828).</summary>
  public bool NamesUShort { get; init; }

  /// <summary>A type without its <c>null</c>.</summary>
  private static IrType Plain(IrType type) => type.IsOptional ? type.Underlying! : type;

  /// <summary>
  /// Refuses a <c>Char</c> in a collection, a pair, a <c>Result</c> or a sequence of files that name <c>UShort</c> (#4828): read
  /// back it is a <c>u16</c>, and nothing tells which of the two it was.
  /// </summary>
  private void RequireChars(KNode at, string holder = "a collection") {
    if (this.NamesUShort)
      throw Refuse(KotlinFrontend.Type, at, $"{holder} of Char beside a UShort is outside the imported subset: both are 16 bits here, and its elements would be numbers");
  }

  /// <summary>The fields of properties declared <c>Char</c> or <c>Char?</c>, whose values are characters, not numbers.</summary>
  private readonly HashSet<IrField> _charFields = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The globals and module constants of the properties of the file and of objects whose values are characters (#3187):
  /// declared <c>Char</c>, or inferred from a value that is one.
  /// </summary>
  private readonly HashSet<object> _charStatics = new(ReferenceEqualityComparer.Instance);

  /// <summary>Marks a local as a <c>Char</c> where its declared type, or else its value, is one.</summary>
  private void MarkChar(IrLocal local, KTypeRef? type, KExpression? value = null) {
    if (type?.Name is "Char" || type is null && value is KChar)
      this._charLocals.Add(local);
  }

  /// <summary>
  /// A value as a place of a type takes it: a constant integer that fits the type as a constant of it,
  /// as Kotlin types an integer literal by its expected type; any value of the type as itself.
  /// Kotlin converts nothing else implicitly.
  /// </summary>
  private IrExpr Coerce(IrExpr value, IrType type, KNode at) {
    if (value.Type == type)
      return value;

    // A value where a nullable one goes holds it; a nullable one where a value goes is the value it
    // holds, which kotlinc proved it has (a smart cast).
    if (type.IsOptional && !value.Type.IsOptional)
      return new IrSome(this.Coerce(value, type.Underlying!, at));

    if (value.Type.IsOptional && !type.IsOptional)
      return this.Coerce(this.Value(value), type, at);

    // A nullable class where a nullable supertype goes (#2921): null stays null, a value is upcast.
    if (value.Type.IsOptional && type.IsOptional && value.Type.Underlying!.IsObject && type.Underlying!.IsObject && value.Type.Underlying.IsAssignableTo(type.Underlying)) {
      var held = this.Once(value, "upcast");
      return new IrConditional(new IrIsNone(held), new IrNone(type), new IrSome(new IrCast(type.Underlying, new IrUnwrap(held)), type.Missing));
    }

    // A class to a supertype, or to the subtype a smart cast proved it is of.
    if (value.Type.IsObject && type.IsObject && (value.Type.IsAssignableTo(type) || type.IsAssignableTo(value.Type)))
      return new IrCast(type, value);

    // A list, set or map of objects of a class where one of a supertype goes (#2921).
    if (this.Covariant(value, type, at) is { } upcast)
      return upcast;

    if (value is IrConst constant && constant.Type.IsInteger && type.IsInteger && Fits(IrOperators.Number(constant.Type, constant.Value), type))
      return new IrConst(type, IrOperators.Wrap(type, (long)IrOperators.Number(constant.Type, constant.Value)));

    // An instance of a class that implements Comparator where the comparator goes (#3191).
    if (ComparedBy(type) is not null && this.ComparatorValue(value, at) is { } comparator && comparator.Type == type)
      return comparator;

    if (value.Type.Signature is not null && type.Signature is not null)
      throw Refuse(KotlinFrontend.Function, at, $"a function value of {this.Spelled(value)} where one of {this.Spelled(type)} is expected");

    // A HashMap or HashSet in the JVM's order where a map or set of the order of insertion goes (#2777):
    // a declared Map, MutableMap, Set or MutableSet takes the order in the next lowering (#2796).
    if (value.Type.Order == MapOrder.JavaHash && value.Type.IsCollection && type.IsCollection) {
      this.NoteJavaOrdered(value.Type, type);
      throw Refuse(KotlinFrontend.Type, at, $"{this.An(value)} in the JVM's order of hashes where {this.An(type)} is expected is outside the imported subset: declare the parameter, the property or the variable a HashMap or a HashSet");
    }

    // One declared type takes one order: a HashMap at one place and a map of the order of insertion at another (#2796).
    if (type.Order == MapOrder.JavaHash && value.Type.IsCollection && type.IsCollection)
      throw Refuse(KotlinFrontend.Type, at, $"{this.An(value)} in the order of insertion where {this.An(type)} in the JVM's order of hashes is expected, as a HashMap or a HashSet reaches it elsewhere, is outside the imported subset");

    throw Refuse(KotlinFrontend.Scalar, at, $"{this.An(value)} where {this.An(type)} is expected: Kotlin converts numbers only explicitly");
  }

  /// <summary>The functions of the library that return a new collection, which nothing else holds.</summary>
  private static readonly HashSet<string> _freshCollections = new(StringComparer.Ordinal) {
    "listOf", "setOf", "mapOf", "mutableListOf", "mutableSetOf", "mutableMapOf", "arrayListOf", "linkedSetOf", "linkedMapOf", "listOfNotNull", "toSortedMap",
    "buildList", "buildSet", "buildMap", "map", "mapNotNull", "mapIndexed", "filter", "filterNot", "filterIsInstance", "sorted", "sortedBy",
    "sortedByDescending", "sortedDescending", "sortedWith", "reversed", "distinct", "distinctBy", "toList", "toMutableList", "toSet", "toMutableSet",
    "take", "drop", "takeLast", "dropLast", "flatMap", "plus", "minus", "associate", "associateBy", "associateWith", "filterKeys", "filterValues", "mapValues", "toMap", "zipWithNext"
  };

  /// <summary>
  /// A read-only collection of objects where one of a supertype of them goes (#2921), <c>List&lt;Movie&gt;</c> as a
  /// <c>List&lt;Item&gt;</c>: Kotlin's is the same collection, which the IR, whose collections are of one element
  /// type, copies element by element. The copy is the same only where nothing else holds the collection, so only a
  /// new one - the result of <c>listOf</c>, <c>map</c>, <c>filter</c>, a builder … - is copied; one a variable, a
  /// property or a function hands over is refused. <see langword="null"/> where the types are no such collections.
  /// </summary>
  private IrExpr? Covariant(IrExpr value, IrType type, KNode at) {
    var (from, to) = (value.Type, type);
    // A nullable one, xs?.map(::f): null stays null, a collection is copied.
    if (from is { IsOptional: true, Underlying: { } inner } && to is { IsOptional: true, Underlying: { } outer } && CollectionUpcast(inner, outer)) {
      var held = this.Once(value, "upcast");
      return new IrConditional(new IrIsNone(held), new IrNone(to), new IrSome(this.Covariant(new IrUnwrap(held), outer, at)!, to.Missing));
    }

    if (!CollectionUpcast(from, to))
      return null;

    var (element, wanted) = (from.Element!, to.Element!);

    var fresh = at switch {
      KCall { Callee: KName { Name: var called } } => _freshCollections.Contains(called) && this.Scope.FindFunction(called) is null && !this._functions.ContainsKey(called),
      KCall { Callee: KMember { Name: var called } } => _freshCollections.Contains(called),
      _ => false
    };
    if (!fresh)
      throw Refuse(KotlinFrontend.Type, at, $"{this.An(from)} where {this.An(to)} is expected: Kotlin's is the same collection, which a copy is only where nothing else holds it - give the collection its wider type where it is made");

    var helper = this.Helper($"upcast {from} {to}", to, [new IrLocal("source", from)], parameters => {
      var copy = new IrLocal("copy", to);
      if (from.Kind == IrTypeKind.Map) {
        var (key, item) = (new IrLocal("key", from.Key!), new IrLocal("value", element));
        return [
          new IrDeclare(copy, new IrCollection(IrCollectionOp.MapNew, to, [])),
          new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, key, item,
            new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(copy), Local(key), this.Coerce(Local(item), wanted, at)]))])),
          new IrReturn(Local(copy))
        ];
      }

      var each = new IrLocal("element", element);
      return [
        new IrDeclare(copy, new IrCollection(to.IsList ? IrCollectionOp.ListNew : IrCollectionOp.SetNew, to, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, each, null,
          new IrBlock([new IrExprStmt(new IrCollection(to.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd, to.IsList ? IrType.Void : IrType.Bool, [Local(copy), this.Coerce(Local(each), wanted, at)]))])),
        new IrReturn(Local(copy))
      ];
    });
    return new IrCall(helper, to, [value]);
  }

  /// <summary>
  /// Whether a collection type is one of the same kind whose elements - the values of a map - are of a supertype, or the nullable numbers of its numbers;
  /// not one in the JVM's order where the other is in the order of insertion, which <see cref="Coerce(IrExpr, IrType, KNode)"/> settles by the declared type (#2796).
  /// </summary>
  private static bool CollectionUpcast(IrType from, IrType to) {
    if (!from.IsCollection || from.Kind != to.Kind || from.Kind == IrTypeKind.Map && from.Key != to.Key || from == to
        || from.Order == MapOrder.JavaHash != (to.Order == MapOrder.JavaHash))
      return false;

    var (element, wanted) = (from.Element!, to.Element!);
    // A collection of nullable objects the subset refuses; one of nullable numbers it has (#2676).
    return element.IsObject && wanted.IsObject && element.IsAssignableTo(wanted) || wanted.IsOptional && element == wanted.Underlying;
  }

  private static bool Fits(Int128 value, IrType type) => value >= IrOperators.Minimum(type) && value <= IrOperators.Maximum(type);

  private IrExpr Expression(KExpression expression, IrType? expected) {
    var outer = this.EnterSource(expression);
    try {
      return this._ahead.TryGetValue(expression, out var held) ? new IrLocalRef(held)
        : this.JumpsInside(expression) ? this.InOrder(expression, expected)
        : this.Ordered(Operands(expression), () => this.InOrder(expression, expected));
    } finally {
      this._source = outer;
    }
  }

  /// <summary>An expression whose operands are lowered where they stand.</summary>
  private IrExpr InOrder(KExpression expression, IrType? expected) {
    switch (expression) {
      case KInteger integer:
        return Integer(integer, expected);
      case KFloat number:
        return number.Single
          ? new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, (float)number.Value))
          : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, number.Value));
      case KBoolean truth:
        return new IrConst(IrType.Bool, truth.Value ? 1 : 0);
      case KChar character:
        return this.Char(new IrConst(IrType.U16, character.Value));
      case KString text:
        return new IrStrConst(text.Value);
      case KTemplate template:
        return this.Template(template);
      case KName name:
        return this.Name(name);
      case KCall or KMember when this.Caught(expression) is { } caught:
        return this.TryValue(caught, expected);
      case KCall defaulting when this.Defaulted(defaulting) is { } defaulted:
        return this.EagerDefault(defaulted.Run, defaulted.Fallback, defaulting, expected);
      case KMember member:
        return this.Member(member);
      case KCall call:
        // Regex.escape keeps its own order: what it binds is read again by the pattern it stands in (#3761).
        return this.IsRegexEscape(call) ? this.RegexEscape(call) : this.InPlace(call, () => this.ReadBefore(call) is { Count: > 0 } read
          ? this.After(read, () => this.Call(call, expected)) : this.Call(call, expected));
      case KIndex index:
        return this.Index(index);
      case KPrefix prefix:
        return this.Prefix(prefix, expected);
      case KPostfix { Operator: "++" or "--" } postfix:
        return this.Step(postfix.Operand, postfix.Operator == "++", true);
      case KPostfix { Operator: "!!" } assertion:
        return this.NotNull(assertion, expected);
      case KBinary binary:
        return this.Binary(binary, expected);
      case KIf conditional:
        return this.Conditional(conditional, expected);
      case KWhen choice:
        return this.WhenValue(choice, expected);
      case KTry attempt:
        return this.TryValue(attempt, expected);
      case KObjectExpression value:
        return this.ObjectValue(value, expected);
      case KThrowExpression raise when expected is not null && expected != IrType.Void:
        return new IrThrowExpression(expected, this.Expression(raise.Value, null));
      case KNull literal:
        return Null(literal, expected);
      case KLambda lambda:
        return this.LambdaValue(lambda, expected);
      case KReference reference:
        return this.ReferenceValue(reference, expected);
      case KIs test:
        return this.DomTypeTest(test) ?? this.TypeTest(this.Expression(test.Value, null), test.Type, test.Negated, test);
      case KAs cast:
        return this.DomCast(cast) ?? this.Cast(cast);
      case KSuper super:
        throw Refuse(KotlinFrontend.Function, super, "super is no value: it reaches a member of a supertype");
      case KNamedArgument named:
        throw Refuse(KotlinFrontend.Function, named, $"the named argument '{named.Name}' of a function of the library is outside the imported subset");
      case KVarargs varargs:
        return this.Varargs(varargs, expected);
      case KSpread spread:
        throw Refuse(KotlinFrontend.Function, spread, "a spread argument of a parameter that is no vararg");
      default:
        throw Refuse(KotlinFrontend.Scalar, expression, $"the expression '{expression.GetType().Name[1..]}' is outside the imported subset");
    }
  }

  /// <summary>
  /// An integer literal typed as Kotlin types it: by its suffix - <c>L</c> a <c>Long</c>, <c>u</c> a
  /// <c>UInt</c> or, when it does not fit, a <c>ULong</c>, <c>uL</c> a <c>ULong</c> - otherwise by the
  /// expected integer type it fits, else an <c>Int</c>, else a <c>Long</c>.
  /// </summary>
  private static IrConst Integer(KInteger integer, IrType? expected) {
    var value = (Int128)integer.Value;
    IrType type;
    if (integer.Unsigned)
      type = integer.Long ? IrType.U64 : expected is { IsInteger: true, IsSigned: false } && Fits(value, expected) ? expected : Fits(value, IrType.U32) ? IrType.U32 : IrType.U64;
    else if (integer.Long)
      type = Fits(value, IrType.I64) ? IrType.I64 : throw new KotlinRefusal(KotlinFrontend.Scalar, integer.At, $"the literal {integer.Value}L does not fit a Long");
    else if (expected is { IsInteger: true, IsSigned: true } && Fits(value, expected))
      type = expected;
    else
      type = Fits(value, IrType.I32) ? IrType.I32 : Fits(value, IrType.I64) ? IrType.I64 : throw new KotlinRefusal(KotlinFrontend.Scalar, integer.At, $"the literal {integer.Value} does not fit a Long");

    return new IrConst(type, IrOperators.Wrap(type, (long)integer.Value));
  }

  /// <summary>A variable, a parameter or a property of the file.</summary>
  private IrExpr Name(KName name) {
    if (this.Scope.Find(name.Name) is { } variable)
      return this._operatingSystemNames.Contains(variable.Local) ? throw Refuse(KotlinFrontend.Function, name, PropertyRefused) : new IrLocalRef(variable.Local);

    if (this.BuilderName(name) is { } builder)
      return builder;

    if (name.Name is "this" or ExtensionReceiver && this._this is { } self)
      return new IrLocalRef(self);

    if (name.Name.StartsWith("this@", StringComparison.Ordinal))
      return this.LabeledThis(name);

    if (this.ReceiverHas(name) is { } own)
      return this.Member(own);

    if (this.PropertyName(name) is { } property)
      return property;

    if (name.Name is "PI" or "E" && this._imports.Any(import => import == "kotlin.math." + name.Name || import == "kotlin.math.*"))
      return new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, name.Name == "PI" ? Math.PI : Math.E));

    if (this.SingletonValue(name) is { } instance)
      return instance;

    if (this.StaticContainer(name) is { } owner)
      throw Refuse(KotlinFrontend.Type, name, $"the {(owner.Class is null ? "object" : "class")} '{owner.Name}' used as a value is outside the imported subset");

    if (this.Implicit(name.Name, name) is { } through)
      return this.Member(through);

    // Unit where a function or a lambda gives nothing stands where its value is dropped; one that is
    // kept - stored, compared, printed, gathered - is no value of the imported subset.
    if (name.Name == "Unit")
      return this._dropping ? Unit : throw Refuse(KotlinFrontend.Function, name, "Unit as a value is outside the imported subset");

    throw Refuse(KotlinFrontend.Function, name, $"the name '{name.Name}' is not declared");
  }

  #region Members

  /// <summary>
  /// A member read: a constant of a number type (<c>Int.MAX_VALUE</c>, <c>Double.NaN</c>), the size of
  /// an array, the length of a string, the code of a character, the last index.
  /// </summary>
  private IrExpr Member(KMember member) {
    // kotlin.Unit written out in full: a value of Unit that is kept is refused as one, not as an undeclared name.
    if (member.Receiver is KName { Name: "kotlin" } && member.Name == "Unit")
      throw Refuse(KotlinFrontend.Function, member, "Unit as a value is outside the imported subset");

    if (member.Safe)
      return this.Safe(member.Receiver, receiver => member with { Receiver = receiver, Safe = false }, null);

    if (this.GroupCount(member) is { } count)
      return count;

    this.NoteReadView(member);

    if (member.Receiver is KReference { Name: "class" } literal)
      return this.ClassName(literal, member);

    if (member.Receiver is KSuper super)
      return this.SuperRead(super, member);

    if (member.Receiver is KName { Name: var owner } && Scalar(owner) is { } type && this.Scope.Find(owner) is null)
      return this.TypeConstant(type, member);

    // IntRange.EMPTY and LongRange.EMPTY (#4328): the standard library's 1..0, unless the program declares the name.
    if (member is { Name: "EMPTY", Receiver: KName { Name: "IntRange" or "LongRange" } range } && this.Scope.Find(range.Name) is null && this.NamedContainer(range) is null) {
      var element = ProgressionElementNamed(range.Name)!;
      return this.NewProgression(member, element, Number(element, 1), Number(element, 0), Number(element, 1));
    }

    if (member.Receiver is KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "lang" }, Name: var boxed } && this.JavaIsThePackage)
      return this.JavaLangConstant(boxed, member);

    if (this.SingletonValue(member) is { } instance)
      return instance;

    if (this.StaticMemberRead(member) is { } staticRead)
      return staticRead;

    if (this.JavaNioConstant(member) is { } nio)
      return nio;

    if (this.JavaXmlConstant(member) is { } xmlConstant)
      return xmlConstant;

    if (this.CharsetConstant(member) is { } charset)
      return charset;

    var raw = this.Expression(member.Receiver, null);
    if (raw.Type.IsOptional && this.ExtensionRead(raw, member) is { } nullableRead)
      return nullableRead;

    var receiver = this.Narrow(member.Receiver, this.Value(raw), member.Name);
    if (this.JavaXmlRead(receiver, member) is { } xml)
      return xml;

    if (this.IsStringBuilder(receiver.Type))
      return this.ExtensionRead(receiver, member) ?? this.StringBuilderRead(receiver, member);

    if (this.InstanceMemberRead(receiver, member) is { } read)
      return read;

    if (this.ExtensionRead(receiver, member) is { } extensionRead)
      return extensionRead;

    if (receiver.Type.IsCollection && this.CollectionProperty(receiver, member) is { } property)
      return property;

    switch (member.Name) {
      case "size" when receiver.Type.IsArray:
        return new IrArrayLength(receiver);
      case "length" when receiver.Type.IsString:
      case "size" when receiver.Type.IsString && this._indexEnds.Contains(member):
        return new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [receiver]);
      case "indices" when receiver.Type.IsArray || receiver.Type.IsString:
        return this.Indices(receiver.Type.IsArray ? new IrArrayLength(receiver) : new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [receiver]), member);
      case "lastIndex" when receiver.Type.IsArray || receiver.Type.IsString:
        return new IrBinary(IrBinaryOp.Subtract, receiver.Type.IsArray ? new IrArrayLength(receiver) : new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [receiver]), new IrConst(IrType.I32, 1));
      case "code" when this.IsChar(receiver):
        return new IrConvert(IrType.I32, receiver);
      case "absoluteValue" when receiver.Type.IsNumeric:
        return Absolute(receiver, member);
      case "message" or "cause" when this.ExceptionMember(receiver, member) is { } ofException:
        return ofException;
      default:
        throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of {this.An(receiver)} is outside the imported subset");
    }
  }

  /// <summary>Of two types of classes or interfaces, the one the other derives from; <see langword="null"/> where neither does.</summary>
  private IrType? Wider(IrType left, IrType right)
    => this.ContainerOf(left) is not { } one || this.ContainerOf(right) is not { } other ? null
      : one.Supers.Contains(other) ? right : other.Supers.Contains(one) ? left : null;

  /// <summary><c>Int.MAX_VALUE</c> and its siblings, <c>SIZE_BITS</c>, <c>SIZE_BYTES</c>, and the special values of the floating-point types.</summary>
  private IrExpr TypeConstant(IrType type, KMember member) {
    if (type.IsInteger) {
      return member.Name switch {
        "MAX_VALUE" => new IrConst(type, IrOperators.Wrap(type, (long)IrOperators.Maximum(type))),
        "MIN_VALUE" => new IrConst(type, IrOperators.Wrap(type, (long)IrOperators.Minimum(type))),
        "SIZE_BITS" => new IrConst(IrType.I32, type.Bits),
        "SIZE_BYTES" => new IrConst(IrType.I32, type.Bits / 8),
        _ => throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of {this.Spelled(type)} is outside the imported subset")
      };
    }

    // Java's NaN, whose sign is clear, as toRawBits reads it (#2724); .NET's double.NaN has it set.
    if (type.IsFloat && member.Name == "NaN")
      return new IrConst(type, type == IrType.F32 ? JavaFloatNaN : JavaDoubleNaN);

    // Float.SIZE_BYTES and its siblings, which Kotlin has since 1.4 (#2975).
    if (type.IsFloat && member.Name is "SIZE_BITS" or "SIZE_BYTES") {
      var bits = type == IrType.F32 ? 32 : 64;
      return new IrConst(IrType.I32, member.Name == "SIZE_BITS" ? bits : bits / 8);
    }

    if (type.IsFloat) {
      var value = member.Name switch {
        "POSITIVE_INFINITY" => double.PositiveInfinity,
        "NEGATIVE_INFINITY" => double.NegativeInfinity,
        "MAX_VALUE" => type == IrType.F32 ? float.MaxValue : double.MaxValue,
        "MIN_VALUE" => type == IrType.F32 ? float.Epsilon : double.Epsilon,
        _ => throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of {this.Spelled(type)} is outside the imported subset")
      };
      return new IrConst(type, type == IrType.F32 ? IrOperators.Bits(type, (float)value) : IrOperators.Bits(type, value));
    }

    throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of {this.Spelled(type)} is outside the imported subset");
  }

  /// <summary>
  /// A constant of <c>java.lang.Double</c>, <c>Float</c>, <c>Integer</c> or <c>Long</c> by its full name (#3829):
  /// <c>MIN_NORMAL</c>, the smallest normal value, and <c>SIZE</c> and <c>BYTES</c>, beside those Kotlin's
  /// own types have, as the Java SE API defines them.
  /// </summary>
  private IrExpr JavaLangConstant(string boxed, KMember member) {
    static int Width(IrType type) => type == IrType.F64 ? 64 : type == IrType.F32 ? 32 : type.Bits;

    var type = boxed switch {
      "Double" => IrType.F64,
      "Float" => IrType.F32,
      "Integer" => IrType.I32,
      "Long" => IrType.I64,
      _ => throw Refuse(KotlinFrontend.Function, member, $"the constants of java.lang.{boxed} are outside the imported subset: those of Double, Float, Integer and Long are in it")
    };
    return member.Name switch {
      "MIN_NORMAL" when type == IrType.F64 => new IrConst(type, 0x0010_0000_0000_0000L),
      "MIN_NORMAL" when type == IrType.F32 => new IrConst(type, 0x0080_0000L),
      "SIZE" => new IrConst(IrType.I32, Width(type)),
      "BYTES" => new IrConst(IrType.I32, Width(type) / 8),
      "MAX_VALUE" or "MIN_VALUE" or "POSITIVE_INFINITY" or "NEGATIVE_INFINITY" or "NaN" => this.TypeConstant(type, member),
      _ => throw Refuse(KotlinFrontend.Function, member, $"the constant '{member.Name}' of java.lang.{boxed} is outside the imported subset")
    };
  }

  /// <summary>The absolute value as Kotlin's <c>abs</c> gives it: of the smallest signed value the value itself, which the IR's checked <c>Abs</c> would trap on.</summary>
  private IrExpr Absolute(IrExpr value, KNode at) => value.Type.IsFloat
    ? new IrIntrinsic(IrIntrinsicOp.Abs, value.Type, [value])
    : value.Type == IrType.I32 || value.Type == IrType.I64
      ? new IrIntrinsic(IrIntrinsicOp.AbsWrap, value.Type, [value])
      : throw Refuse(KotlinFrontend.Scalar, at, $"abs of {this.An(value)}, which Kotlin does not have");

  #endregion

  #region Operators

  private IrExpr Prefix(KPrefix prefix, IrType? expected) {
    switch (prefix.Operator) {
      case "!" when this.ProbedType(prefix.Operand) is { IsObject: true }:
        return this.OperatorUnary(prefix, this.Value(this.Expression(prefix.Operand, null)));
      case "!":
        return new IrUnary(IrUnaryOp.LogicalNot, this.Condition(prefix.Operand));
      case "++" or "--":
        return this.Step(prefix.Operand, prefix.Operator == "++", false);
    }

    var operand = this.Value(this.Expression(prefix.Operand, expected));
    if (operand.Type.IsObject)
      return this.OperatorUnary(prefix, operand);

    if (!operand.Type.IsNumeric || operand.Type.IsInteger && !operand.Type.IsSigned)
      throw Refuse(KotlinFrontend.Scalar, prefix, $"the operator '{prefix.Operator}' of {this.An(operand)}, which Kotlin does not have");

    // Kotlin's unary operators of Byte and Short give an Int.
    var type = operand.Type.IsFloat ? operand.Type : operand.Type == IrType.I64 ? IrType.I64 : IrType.I32;
    if (operand is IrConst constant && type.IsInteger) {
      var number = IrOperators.Number(constant.Type, constant.Value);
      return prefix.Operator == "+" ? new IrConst(type, (long)number) : new IrConst(type, IrOperators.Wrap(type, (long)-number));
    }

    if (operand is IrConst floating && type.IsFloat && prefix.Operator == "-")
      return new IrConst(type, type == IrType.F32
        ? IrOperators.Bits(type, -BitConverter.Int32BitsToSingle((int)floating.Value))
        : IrOperators.Bits(type, -BitConverter.Int64BitsToDouble(floating.Value)));

    var widened = Widen(operand, type);
    return prefix.Operator == "+" ? widened : new IrUnary(IrUnaryOp.Negate, widened);
  }

  /// <summary>A value of a smaller integer type in a larger one, as Kotlin's operators widen <c>Byte</c> and <c>Short</c>; a value of the type as itself.</summary>
  private static IrExpr Widen(IrExpr value, IrType type)
    => value.Type == type ? value : value is IrConst constant && !type.IsFloat ? new IrConst(type, IrOperators.Wrap(type, (long)IrOperators.Number(constant.Type, constant.Value)))
      : value is IrConst number && type.IsFloat && number.Type.IsFloat && type == IrType.F64 ? new IrConst(type, IrOperators.Bits(type, BitConverter.Int32BitsToSingle((int)number.Value)))
      : new IrConvert(type, value);

  /// <summary><c>x++</c>, <c>++x</c>: a step of a variable or an array element, which wraps as Kotlin's <c>inc</c> does; a <c>Char</c> stays one.</summary>
  private IrExpr Step(KExpression target, bool increment, bool postfix) {
    if ((target is KName { Name: var named } && this.Scope.Find(named) is null || target is KMember { Receiver: KName, Safe: false }) && this.IsBackingField(target))
      return this.PropertyStep(target, increment, postfix);

    if (this.IsListElement(target))
      return this.ElementStep((KIndex)target, increment, postfix);

    if (target is KName or KMember { Receiver: KName, Safe: false } && this.ReadsGetter(target))
      return this.AccessorStep(target, increment, postfix);

    IrExpr place;
    switch (target) {
      case KName name:
        place = this.Assignable(name);
        if (this.OperatorStep(name, place, increment, postfix) is { } stepped)
          return stepped;

        break;
      case KIndex index: {
        var receiver = this.Value(this.Expression(index.Receiver, null));
        if (this.OperatorStep(index, receiver, increment, postfix) is { } element)
          return element;

        place = this.Index(index, receiver);
        break;
      }
      default:
        throw Refuse(KotlinFrontend.Scalar, target, "the step of anything but a variable or an array element");
    }

    if (place is IrIntrinsic)
      throw Refuse(KotlinFrontend.Memory, target, "a string cannot be changed: Kotlin's String has no set operator");

    if (!place.Type.IsNumeric)
      throw Refuse(KotlinFrontend.Scalar, target, $"the step of {this.An(place)}");

    // A Char of the file is a u16 the global does not mark as a character, so u16 globals keep their refusal beside a UShort.
    // The read of an object's property comes after the object's initializer (#3879).
    var stored = place is IrBlockValue { Value: IrGlobalRef global } ? global : place;
    if (stored is IrGlobalRef && (place.Type != IrType.U16 || !this.NamesUShort))
      return this.PropertyStep(target, increment, postfix);

    if (stored is IrConstRef or IrGlobalRef)
      throw Refuse(KotlinFrontend.Scalar, target, "the step of a constant, or of a Char or UShort property of the file, is outside the imported subset");

    var step = new IrStep(place, increment, postfix, false);
    return this.IsChar(place) ? this.Char(step) : step;
  }

  /// <summary>Whether a name or a member reads a field of an object without an accessor, so that reading it again after a write gives what was written.</summary>
  private bool IsBackingField(KExpression target) {
    try {
      return this.Probe(() => this.Expression(target, null)) is IrFieldLoad;
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>
  /// <c>++count</c>, <c>count++</c>, <c>this.count++</c> of a property backed by a field, used as a value (#2840): the
  /// assignment <c>count += 1</c> the statement is, inside an expression that runs it where it stands and
  /// is the value after it (a prefix) or the value read before it (a postfix). A property is no place of
  /// the IR's step, which a variable and an array element are.
  /// </summary>
  private IrExpr PropertyStep(KExpression target, bool increment, bool postfix) {
    var outer = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var body = new List<IrStmt>();
    try {
      IrLocal? old = null;
      if (postfix) {
        var before = this.Value(this.Expression(target, null));
        old = this.NewLocal("old", before.Type);
        this.Flush(body);
        body.Add(new IrDeclare(old, before));
      }

      this.Assignment(new KAssignment(target, increment ? "+=" : "-=", new KInteger(1, false, false) { At = target.At }) { At = target.At }, body);
      var value = old is null ? this.Value(this.Expression(target, null)) : new IrLocalRef(old);
      this.Flush(body);
      return new IrBlockValue(new IrBlock(body), value);
    } finally {
      this._pending.InsertRange(0, outer);
    }
  }

  /// <summary>Whether a name or a member reads a number or a character through the getter of an instance.</summary>
  private bool ReadsGetter(KExpression target) {
    try {
      return this.Probe(() => this.Value(this.Expression(target, null))) is IrMethodCall { Type.IsNumeric: true, Method.Kind: IrMethodKind.Getter };
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>
  /// <c>i.x++</c>, <c>++i.x</c> of a property with accessors, used as a value (#5006): the getter once, the setter with the
  /// value a step on, and for a prefix the getter again, as Kotlin calls them.
  /// </summary>
  private IrExpr AccessorStep(KExpression target, bool increment, bool postfix) {
    var outer = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var body = new List<IrStmt>();
    try {
      var (type, store) = target is KMember member && this.MemberPlace(member, once: false) is var (held, written, _) ? (held, written) : this.Place((KName)target);
      var before = this.Value(this.Expression(target, null));
      var old = this.NewLocal("old", before.Type);
      this.Flush(body);
      body.Add(new IrDeclare(old, before));
      var stepped = this.Compound(increment ? "+" : "-", this.IsChar(before) ? this.Char(new IrLocalRef(old)) : new IrLocalRef(old), new KInteger(1, false, false) { At = target.At }, type, target);
      this.Flush(body);
      body.Add(store(stepped));
      var value = postfix ? new IrLocalRef(old) : this.Value(this.Expression(target, null));
      this.Flush(body);
      return this.IsChar(before) ? this.Char(new IrBlockValue(new IrBlock(body), value)) : new IrBlockValue(new IrBlock(body), value);
    } finally {
      this._pending.InsertRange(0, outer);
    }
  }

  /// <summary>A name that may be assigned, as its value: a <c>var</c>, or a <c>var</c> property of the file.</summary>
  private IrExpr Assignable(KName name) {
    _ = this.Place(name);
    return this.Name(name);
  }

  /// <summary>The type of the elements of a list or a set, or of the keys of a map, an expression is; <see langword="null"/> for anything else.</summary>
  private IrType? KeyOf(KExpression container) {
    try {
      var type = this.Probe(() => this.Value(this.Expression(container, null))).Type;
      return type.IsCollection ? type.Key ?? type.Element : null;
    } catch (KotlinRefusal) {
      return null;
    }
  }

  /// <summary>
  /// <c>value in container</c> and <c>value !in container</c>. Kotlin calls <c>contains</c> of the container: it, or the ends of a
  /// range written there, comes before the value (#4544), held where the program could tell. kotlinc compiles <c>a..b</c> and
  /// <c>a until b</c> to comparisons that read an end that is a variable of the function after the value, which is kept.
  /// </summary>
  private IrExpr Membership(KBinary binary) {
    var compared = binary.Right is KBinary { Operator: ".." or "..<" or "until" };
    List<KExpression> container = [.. RangeOperands(binary.Right).Where(end => !compared || this.HoldsJump(binary.Right) || end is not KName name || this.Scope.Find(name.Name) is null)];
    IrExpr Tested() => this.HoldsJump(binary.Right) || container.Any(operand => this.OrderMatters(operand, binary.Left))
      ? this.After(container, () => this.Inside(binary))
      : this.Inside(binary);

    return this.FollowsInOrder(binary) ? this.Standing(Tested) : Tested();
  }

  private IrExpr Inside(KBinary binary) {
    // null in s: the null of the elements or the keys of the collection (#4345).
    var value = this.Once(this.Expression(binary.Left, binary.Left is KNull ? this.KeyOf(binary.Right) : null), "value");
    var inside = this.OperatorContains(binary.Right, value, binary) ?? this.Contains(binary.Right, value, binary);
    return binary.Operator == "in" ? inside : new IrUnary(IrUnaryOp.LogicalNot, inside);
  }

  private IrExpr Binary(KBinary binary, IrType? expected) {
    switch (binary.Operator) {
      case "&&" or "||":
        return this.ShortCircuit(binary);
      case "in" or "!in":
        return this.Membership(binary);
      case ".." or "..<" or "until" or "downTo" or "step":
        return this.ProgressionValue(binary);
      case "?:":
        return this.Elvis(binary, expected);
      case "to":
        return this.NewTuple([binary.Left, binary.Right], expected, binary);
    }

    var equality = binary.Operator is "==" or "!=" or "===" or "!==";
    if (equality && binary.Left is KNull && binary.Right is not KNull)
      return this.Binary(binary with { Left = binary.Right, Right = binary.Left }, expected);

    var left = this.Expression(binary.Left, expected is { IsNumeric: true } ? expected : null);
    if (!equality)
      left = this.Value(left);

    if (!equality && left.Type.IsObject && this.OperatorBinary(left, binary.Operator, binary.Right, binary) is { } called)
      return called;

    var operand = left.Type.IsOptional ? left.Type.Underlying! : left.Type;
    var right = binary.Right is KNull
      ? left.Type.IsOptional ? new IrNone(left.Type) : new IrNone(IrType.Optional(IrType.Bool))
      : this.Expression(binary.Right, binary.Operator is "shl" or "shr" or "ushr" ? IrType.I32 : operand.IsNumeric || operand.IsObject ? operand : null);
    if (!equality && !(left.Type.IsString && binary.Operator == "+"))
      right = this.Value(right);
    // A literal on the left takes the type of the operand on the right.
    if (binary.Left is KInteger && left is IrConst && right.Type.IsInteger && left.Type != right.Type && !this.IsChar(right))
      left = this.Expression(binary.Left, right.Type);

    return this.Operator(left, binary.Operator, right, binary);
  }

  /// <summary>
  /// A binary operator of Kotlin on two lowered operands: the operands converted to the type Kotlin's
  /// operator gives them (<see cref="Arithmetic"/>), the comparison of strings and characters, the
  /// concatenation of a string with the text of any value, the infix bit functions of one type, and
  /// the quotient and remainder of a signed type through the module's functions that wrap the
  /// smallest value divided by -1.
  /// </summary>
  private IrExpr Operator(IrExpr left, string op, IrExpr right, KNode at) {
    if (op is "==" or "!=" or "===" or "!==" && (left.Type.IsOptional || right.Type.IsOptional))
      return this.NullableEquality(left, op, right, at);

    if (left.Type.IsString && op == "+")
      return Concat(left, this.Text(right, at));

    // a + b of two primitive arrays of one type: a new array of a's elements and then b's (#4322).
    if (op == "+" && left.Type is { IsArray: true, Element: { IsNumeric: true } or { Kind: IrTypeKind.Bool } } && right.Type == left.Type && !this.IsCharArray(left))
      return new IrCall(this.ArrayPlus(left.Type), left.Type, [left, right]);

    if (left.Type.IsString && right.Type.IsString && op is "==" or "!=" or "<" or "<=" or ">" or ">=") {
      if (op is "==" or "!=") {
        var equal = new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);
        return op == "==" ? equal : new IrUnary(IrUnaryOp.LogicalNot, equal);
      }

      return new IrBinary(Comparison(op), new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [left, right]), new IrConst(IrType.I32, 0));
    }

    if (this.IsChar(left))
      return this.CharOperator(left, op, right, at);

    if (left.Type.IsEnum || right.Type.IsEnum) {
      if (left.Type != right.Type)
        throw Refuse(KotlinFrontend.Type, at, $"the comparison of {this.An(left)} and {this.An(right)}, which are never equal");

      // Entries are equal where they are the same, and compare by their ordinals.
      var operation = op switch { "===" => "==", "!==" => "!=", _ => op };
      return operation is "==" or "!=" or "<" or "<=" or ">" or ">="
        ? new IrBinary(Comparison(operation), Ordinal(left), Ordinal(right))
        : throw Refuse(KotlinFrontend.Scalar, at, $"the operator '{op}' of {this.An(left)} and {this.An(right)}, which Kotlin does not have");
    }

    if (left.Type.Kind == IrTypeKind.Map && op == "+" && this.ContainerOf(right.Type) is { } pair && this.IsTuple(pair) && !this._entries.Contains(pair) && pair.Fields.Count == 2)
      return this.MapPlus(left, right, pair, at);

    if (op == "+" && (left.Type.IsList || left.Type.Kind == IrTypeKind.Set))
      return this.CollectionPlus(left, right, at);

    if (op == "-" && (left.Type.IsList || left.Type.Kind == IrTypeKind.Set))
      return this.CollectionMinus(left, right, at);

    if (op == "+" && left.Type.Kind == IrTypeKind.Array && IsPrimitiveElement(left.Type.Element!))
      return this.ArrayPlus(left, right, at);

    if (left.Type.IsCollection && op is "==" or "!=" or "===" or "!==") {
      if (left.Type != right.Type)
        throw Refuse(KotlinFrontend.Type, at, $"the comparison of {this.An(left)} and {this.An(right)}, which are never equal");

      IrExpr same = op is "==" or "!=" ? new IrCall(this.CollectionEquals(left.Type), IrType.Bool, [left, right]) : new IrReferenceEquals(left, right);
      return op is "==" or "===" ? same : Not(same);
    }

    if (left.Type.IsObject && right.Type.IsObject && op is "==" or "!=" or "===" or "!==") {
      if (op is "==" or "!=" && this.OwnEquals(left, right, at) is { } own)
        return op == "==" ? own : new IrUnary(IrUnaryOp.LogicalNot, own);

      // A value of a supertype and one of a class below it, neither a data class, are equal where they are the same object: P.Restart == p.
      if (left.Type != right.Type && this.DataClassOf(left.Type) is null && this.DataClassOf(right.Type) is null && this.Wider(left.Type, right.Type) is { } wider) {
        IrExpr identical = new IrReferenceEquals(this.Coerce(left, wider, at), this.Coerce(right, wider, at));
        return op is "==" or "===" ? identical : new IrUnary(IrUnaryOp.LogicalNot, identical);
      }

      if (left.Type != right.Type)
        throw Refuse(KotlinFrontend.Type, at, $"the comparison of {this.An(left)} and {this.An(right)}, which are never equal");

      // The JVM makes a group anew at each read of a match's groups, which the translation does not (#3865).
      if (op is "===" or "!==" && this.IsGroup(left.Type))
        throw Refuse(KotlinFrontend.Function, at, "the identity of a MatchGroup is outside the imported subset: == compares its value and range");

      IrExpr same = op is "==" or "!=" && this.IsProgression(left.Type) ? new IrCall(this.ProgressionEquals(at, left.Type), IrType.Bool, [left, right])
        : op is "==" or "!=" && this.IsJavaFile(left.Type) ? new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [this.PathOf(left), this.PathOf(right)])
        : op is "==" or "!=" && this.IsByteOrder(left.Type) ? Binary(IrBinaryOp.Equal, this.OrderLittle(left), this.OrderLittle(right))
        : op is "==" or "!=" && this.ResultValue(left.Type) is not null ? throw Refuse(KotlinFrontend.Function, at, "== of two Results is outside the imported subset")
        : op is "==" or "!=" && this.IsCharset(left.Type) ? Binary(IrBinaryOp.Equal, this.CharsetCode(left), this.CharsetCode(right))
        : op is "==" or "!=" && (this.IsByteBuffer(left.Type) || this.IsBufferView(left.Type)) ? new IrCall(this.BufferEquals(left.Type), IrType.Bool, [left, right])
        : this.IsNodeList(left.Type) ? this.NodeListEquals(left, right)
        : op is "==" or "!=" && this.IsJavaProperties(left.Type) ? this.SameProperties(left, right)
        : op is "==" or "!=" && this.DataClassOf(left.Type) is { } container ? new IrCall(this.DataEquals(container), IrType.Bool, [left, right])
        : new IrReferenceEquals(left, right);
      return op is "==" or "===" ? same : new IrUnary(IrUnaryOp.LogicalNot, same);
    }

    if (left.Type == IrType.Bool && right.Type == IrType.Bool) {
      // Kotlin's and, or and xor of Booleans evaluate both operands, which the IR's bit operations of
      // 32 bits do on the truth values as 1 and 0; xor is the inequality.
      IrExpr Bit(IrExpr truth) => new IrConditional(truth, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0));
      IrExpr Both(IrBinaryOp bit) => new IrBinary(IrBinaryOp.NotEqual, new IrBinary(bit, Bit(left), Bit(right)), new IrConst(IrType.I32, 0));
      return op switch {
        "==" => new IrBinary(IrBinaryOp.Equal, left, right),
        "!=" or "xor" => new IrBinary(IrBinaryOp.NotEqual, left, right),
        "and" => Both(IrBinaryOp.And),
        "or" => Both(IrBinaryOp.Or),
        _ => throw Refuse(KotlinFrontend.Scalar, at, $"the operator '{op}' of two Booleans")
      };
    }

    switch (op) {
      case "shl" or "shr" or "ushr": {
        if (!(left.Type.IsWideInteger) || right.Type != IrType.I32)
          throw Refuse(KotlinFrontend.Scalar, at, $"'{op}' of {this.An(left)} by {this.An(right)}: Kotlin shifts Int, Long, UInt and ULong by an Int");

        var shift = op switch {
          "shl" => IrBinaryOp.ShiftLeft,
          "shr" => IrBinaryOp.ShiftRight,
          _ when left.Type.IsSigned => IrBinaryOp.ShiftRightLogical,
          _ => throw Refuse(KotlinFrontend.Scalar, at, $"'ushr' of {this.An(left)}, which Kotlin does not have: shr of an unsigned type is logical")
        };
        return new IrBinary(shift, left, right);
      }
      case "and" or "or" or "xor": {
        if (!left.Type.IsInteger || left.Type != right.Type || left.Type.IsSigned && !left.Type.IsWideInteger)
          throw Refuse(KotlinFrontend.Scalar, at, $"'{op}' of {this.An(left)} and {this.An(right)}: Kotlin's bit functions take two values of one of Int, Long, UByte, UShort, UInt and ULong");

        var bit = op == "and" ? IrBinaryOp.And : op == "or" ? IrBinaryOp.Or : IrBinaryOp.Xor;
        // UByte and UShort have the bit functions of Kotlin; the IR has them on 32 bits, which change nothing of the low ones.
        return left.Type.IsWideInteger ? new IrBinary(bit, left, right) : new IrConvert(left.Type, new IrBinary(bit, Widen(left, IrType.U32), Widen(right, IrType.U32)));
      }
    }

    var type = Arithmetic(left.Type, right.Type)
      ?? throw Refuse(KotlinFrontend.Scalar, at, $"the operator '{op}' of {this.An(left)} and {this.An(right)}, which Kotlin does not have");
    var (a, b) = (Widen(left, type), Widen(right, type));
    switch (op) {
      case "+":
        return new IrBinary(IrBinaryOp.Add, a, b);
      case "-":
        return new IrBinary(IrBinaryOp.Subtract, a, b);
      case "*":
        return new IrBinary(IrBinaryOp.Multiply, a, b);
      case "/" or "%" when type.IsSigned && !(b is IrConst { Value: not -1 and not 0 }):
        return new IrCall(this.DivisionHelper(op == "/", type), type, [a, b]);
      case "/":
        return new IrBinary(IrBinaryOp.Divide, a, b);
      case "%":
        return new IrBinary(IrBinaryOp.Remainder, a, b);
      case "==" or "!=" or "<" or "<=" or ">" or ">=" or "===" or "!==":
        return new IrBinary(Comparison(op), a, b);
      default:
        throw Refuse(KotlinFrontend.Scalar, at, $"the operator or infix function '{op}' is outside the imported subset");
    }
  }

  private static IrBinaryOp Comparison(string op) => op switch {
    "==" or "===" => IrBinaryOp.Equal,
    "!=" or "!==" => IrBinaryOp.NotEqual,
    "<" => IrBinaryOp.Less,
    "<=" => IrBinaryOp.LessOrEqual,
    ">" => IrBinaryOp.Greater,
    _ => IrBinaryOp.GreaterOrEqual
  };

  /// <summary>
  /// An operator of a <c>Char</c>: the comparisons with another, the distance to another (an
  /// <c>Int</c>), and a <c>Char</c> moved by an <c>Int</c>, which wraps within the 16 bits.
  /// </summary>
  private IrExpr CharOperator(IrExpr left, string op, IrExpr right, KNode at) {
    if (this.IsChar(right) || right is IrConst { Type.Kind: IrTypeKind.U16 }) {
      // The IR compares and subtracts 32-bit values: a code unit is widened first.
      return op switch {
        "-" => new IrBinary(IrBinaryOp.Subtract, Widen(left, IrType.I32), Widen(right, IrType.I32)),
        "==" or "!=" or "<" or "<=" or ">" or ">=" => new IrBinary(Comparison(op), Widen(left, IrType.I32), Widen(right, IrType.I32)),
        _ => throw Refuse(KotlinFrontend.Scalar, at, $"the operator '{op}' of two Chars")
      };
    }

    if (right.Type == IrType.I32 && op is "+" or "-")
      return this.Char(new IrConvert(IrType.U16, new IrBinary(op == "+" ? IrBinaryOp.Add : IrBinaryOp.Subtract, new IrConvert(IrType.I32, left), right)));

    throw Refuse(KotlinFrontend.Scalar, at, $"the operator '{op}' of a Char and {this.An(right)}");
  }

  /// <summary>
  /// The function of the module for Kotlin's quotient or remainder of a signed type: the IR's division
  /// traps on the smallest value divided by -1, Kotlin's wraps to the smallest value and its remainder
  /// is 0; a zero divisor throws in both.
  /// </summary>
  private string DivisionHelper(bool divide, IrType type) {
    var name = $"kotlin_{(divide ? "divide" : "remainder")}_{type}";
    if (this._helpers.ContainsKey(name))
      return name;

    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    IrExpr minusOne = new IrConst(type, -1);
    var body = new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(b), minusOne),
        new IrBlock([new IrReturn(divide ? new IrUnary(IrUnaryOp.Negate, new IrLocalRef(a)) : new IrConst(type, 0))]), null),
      new IrReturn(new IrBinary(divide ? IrBinaryOp.Divide : IrBinaryOp.Remainder, new IrLocalRef(a), new IrLocalRef(b)))
    ]);
    this._irNames.Add(name);
    this._helpers[name] = new IrFunction(name, false, type, [a, b], [], body);
    return name;
  }

  /// <summary>Two strings one after the other.</summary>
  private static IrExpr Concat(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]);

  /// <summary>
  /// <c>a &amp;&amp; b</c> and <c>a || b</c>: <c>b</c> evaluated only where <c>a</c> does not decide;
  /// statements <c>b</c> needs - the loop of <c>any { … }</c> - run only then, in a branch of their own.
  /// </summary>
  private IrExpr ShortCircuit(KBinary binary) {
    var and = binary.Operator == "&&";
    var left = this.Condition(binary.Left);
    var saved = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var right = this.Narrowed(this.Proven(binary.Left, and), () => this.Condition(binary.Right));
    if (this._pending.Count == 0) {
      this._pending.AddRange(saved);
      return new IrBinary(and ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, left, right);
    }

    var needed = new List<IrStmt>(this._pending);
    this._pending.Clear();
    this._pending.AddRange(saved);
    var result = this.NewLocal(and ? "both" : "either", IrType.Bool);
    this._pending.Add(new IrDeclare(result, left));
    IrExpr undecided = and ? new IrLocalRef(result) : new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(result));
    this._pending.Add(new IrIf(undecided, new IrBlock([.. needed, new IrAssign(result, right)]), null));
    return new IrLocalRef(result);
  }

  /// <summary>
  /// The text of a value as Kotlin's <c>toString</c> gives it, where the IR has the same: a string as
  /// itself, an integer in decimal, a truth value as <c>true</c> or <c>false</c>, a character as the
  /// string of its code unit, a floating-point number as the JVM writes it (<see cref="FloatText"/>, #3304).
  /// </summary>
  private IrExpr Text(IrExpr value, KNode at) {
    if (this.IsUnit(value))
      return this.UnitText(value, at);

    if (value.Type.IsOptional)
      return this.NullableText(value, at);

    if (value.Type.IsString)
      return value;

    if (this.IsChar(value))
      return new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [value]);

    if (this.IsStringBuilder(value.Type))
      return this.TextOf(value);

    if (value.Type == IrType.Bool)
      return new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, [value]);

    if (value.Type.IsFloat)
      return new IrCall(this.FloatText(value.Type), IrType.String, [value]);

    if (value.Type.IsEnum)
      return new IrIntrinsic(IrIntrinsicOp.EnumToString, IrType.String, [value]);

    if (value.Type.IsInteger)
      return new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [value]);

    if (value.Type.IsCollection)
      return this.CollectionText(value, at);

    if (value.Type.IsObject && this.OwnText(value, at) is { } own)
      return own;

    if (this.DataClassOf(value.Type) is { } data && !this.IsGroup(value.Type))
      return this.DataText(data, value, at);

    if (this.IsJavaFile(value.Type))
      return this.PathOf(value);

    if (this.IsByteOrder(value.Type))
      return this.OrderText(value);

    if (this.IsCharset(value.Type))
      return this.CharsetName(value);

    // The JDK names the class of a view after its order and where its bytes live: ByteBufferAsShortBufferB, DirectShortBufferU …
    if (this.IsBufferView(value.Type))
      throw Refuse(KotlinFrontend.Function, at, "the text of a view of a ByteBuffer is outside the imported subset");

    if (this.IsByteBuffer(value.Type))
      return new IrCall(this.BufferText(at), IrType.String, [value]);

    // Kotlin writes a failure with the JVM's name of its exception's class, which the translation does not keep (#3342).
    if (this.ResultValue(value.Type) is not null)
      throw Refuse(KotlinFrontend.Function, at, "the text of a Result is outside the imported subset");

    if (this.DataObjectOf(value.Type) is { } named)
      return new IrCall(this.DataObjectText(named), IrType.String, [value]);

    throw Refuse(KotlinFrontend.Memory, at, $"the text of {this.An(value)} is the JVM's, which the imported subset does not write");
  }

  #endregion

  #region Conditional values

  /// <summary><c>if (c) a else b</c> as a value of one expression per branch; the branches must have one type.</summary>
  private IrExpr Conditional(KIf conditional, IrType? expected) {
    if (conditional.Else is null)
      throw Refuse(KotlinFrontend.Control, conditional, "an if without an else has no value");

    if (this.JumpingValue(conditional, [conditional.Then, conditional.Else], expected) is { } jumping)
      return jumping;

    if (Last(conditional.Then) is not { } then || Last(conditional.Else) is not { } otherwise || IsStatements(conditional.Then) || IsStatements(conditional.Else))
      throw Refuse(KotlinFrontend.Control, conditional, "an if whose branches hold statements has a value only as an initializer, an assignment or a return");

    var condition = this.Condition(conditional.Condition);
    var (a, b) = this.Branches(then, otherwise, expected, conditional, this.Proven(conditional.Condition, true), this.Proven(conditional.Condition, false));
    return this.Choice(condition, a, b);
  }

  /// <summary>One of two values of one type; a character where either is one, the other being one or a throw (#3187).</summary>
  private IrExpr Choice(IrExpr condition, IrExpr first, IrExpr second) {
    var choice = new IrConditional(condition, first, second);
    return this.IsChar(first) || this.IsChar(second) ? this.Char(choice) : choice;
  }

  /// <summary>
  /// The nearest supertype two objects, nullable or not, share: a class or an interface of the module, nullable
  /// where either is (#2921); <see langword="null"/> where they share none, or are no objects.
  /// </summary>
  private IrType? SharedSupertype(IrType first, IrType second) {
    var (a, b) = (first.IsOptional ? first.Underlying! : first, second.IsOptional ? second.Underlying! : second);
    if (!a.IsObject || !b.IsObject || a == b && first.IsOptional == second.IsOptional)
      return null;

    var common = a.IsAssignableTo(b) ? b : b.IsAssignableTo(a) ? a : this.CommonType([a, b]);
    if (!a.IsAssignableTo(common) || !b.IsAssignableTo(common))
      return null;

    var optional = first.IsOptional ? first : second.IsOptional ? second : null;
    return optional is null ? common : IrType.Optional(common, optional.Missing);
  }

  /// <summary>Two branch values of one type: a literal of one takes the other's type.</summary>
  private (IrExpr First, IrExpr Second) Branches(KExpression first, KExpression second, IrType? expected, KNode at,
    IReadOnlyList<(string Name, IrType Type)>? firstProven = null, IReadOnlyList<(string Name, IrType Type)>? secondProven = null) {
    IrExpr First(IrType? type) => this.Branch(() => this.Narrowed(firstProven ?? [], () => this.Expression(first, type)));
    IrExpr Second(IrType? type) => this.Branch(() => this.Narrowed(secondProven ?? [], () => this.Expression(second, type)));
    if (first is KNull && expected is null) {
      var value = Second(null);
      var type = Nullable(value.Type, at);
      var nullable = AsNullable(value, type);
      return (new IrNone(type), this.IsChar(value) ? this.Char(nullable) : nullable);
    }

    // A branch that throws has the type of the other: if (c) throw e else value.
    if (Throws(first) && expected is null) {
      var value = Second(null);
      return (First(value.Type), value);
    }

    var a = First(expected);
    var b = Second(expected ?? (second is KNull ? Nullable(a.Type, at) : a.Type));
    if (a.Type != b.Type && first is KInteger)
      a = First(b.Type);

    // Two classes have the class or interface expected in common.
    if (expected is { IsObject: true } or { IsOptional: true, Underlying.IsObject: true } && a.Type != b.Type) {
      a = this.Coerce(a, expected, first);
      b = this.Coerce(b, expected, second);
    }

    // Objects of two classes, none expected, have the nearest supertype they share (#2921).
    if (expected is null && a.Type != b.Type && this.SharedSupertype(a.Type, b.Type) is { } shared) {
      a = this.Coerce(a, shared, first);
      b = this.Coerce(b, shared, second);
    }

    // A value and a nullable value of its type have the nullable type in common.
    var isChar = this.IsChar(a) || this.IsChar(b);
    if (a.Type.IsOptional && a.Type.Underlying == b.Type)
      b = new IrSome(b);
    else if (b.Type.IsOptional && b.Type.Underlying == a.Type)
      a = new IrSome(a);

    if (a.Type != b.Type)
      throw Refuse(KotlinFrontend.Scalar, at, $"branches of {this.An(a)} and {this.An(b)}, whose common type the imported subset does not have");

    return isChar ? (this.Char(a), this.Char(b)) : (a, b);
  }

  /// <summary>
  /// A value that runs only where its branch is taken - a branch of an <c>if</c> or a <c>when</c>, or a
  /// condition of a <c>when</c> after the first: the statements it needs are kept with it in an
  /// <see cref="IrBlockValue"/> instead of running before the whole expression.
  /// </summary>
  private IrExpr Branch(Func<IrExpr> lower) {
    var outer = new List<IrStmt>(this._pending);
    this._pending.Clear();
    try {
      var value = lower();
      if (this._pending.Count == 0)
        return value;

      var block = new IrBlockValue(new IrBlock([.. this._pending]), value);
      return this.IsChar(value) ? this.Char(block) : block;
    } finally {
      this._pending.Clear();
      this._pending.AddRange(outer);
    }
  }

  /// <summary><c>when</c> as a value of one expression per branch: a chain of conditional values.</summary>
  private IrExpr WhenValue(KWhen choice, IrType? expected) {
    if (this.JumpingValue(choice, [.. choice.Entries.Select(entry => entry.Body)], expected) is { } jumping)
      return jumping;

    if (choice.Entries.Any(entry => IsStatements(entry.Body)))
      throw Refuse(KotlinFrontend.Control, choice, "a when whose branches hold statements has a value only as an initializer, an assignment or a return");

    // The variable a subject declares is the when's own.
    var outerSubject = this._whenSubject;
    this._whenSubject = choice.Subject switch {
      KName { Name: var subjectName } => subjectName,
      KWhenVariable { Name: var variableName } => variableName,
      _ => null
    };
    try {
      return this.Scoped(() => {
        var subject = choice.Subject is { } expression ? this.Subject(expression) : null;
        choice = this.Exhaustive(choice, subject);
        var otherwise = choice.Entries.FirstOrDefault(entry => entry.Conditions.Count == 0)
          ?? throw Refuse(KotlinFrontend.Control, choice, "a when whose value is used needs an else branch in the imported subset");
        var fallback = this.Branch(() => this.Narrowed(this.Proven(otherwise, subject is not null), () => this.Expression(Last(otherwise.Body)!, expected)));
        var type = fallback.Type;
        var result = fallback;
        var tested = choice.Entries.Where(entry => entry.Conditions.Count > 0).ToList();
        foreach (var entry in Enumerable.Reverse(tested)) {
          var value = this.Branch(() => this.Narrowed(this.Proven(entry, subject is not null), () => this.Coerce(this.Expression(Last(entry.Body)!, type), type, entry)));
          // The first test runs whenever the when does; any other only where those before it fail.
          var condition = entry.Conditions.Select((test, index) => entry == tested[0] && index == 0 ? this.Test(test, subject) : this.Branch(() => this.Test(test, subject)))
            .Aggregate((x, y) => new IrBinary(IrBinaryOp.LogicalOr, x, y));
          result = this.Choice(condition, value, result);
        }

        return result;
      });
    } finally {
      this._whenSubject = outerSubject;
    }
  }

  #endregion

}
