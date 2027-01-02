using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Which function of a name a call with a receiver means: a member of the receiver's type first, then an extension the
/// program declares, then one of the library (Kotlin specification, "Overload resolution", call with an explicit
/// receiver). A candidate that does not take the arguments leaves the call to the next.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Declared functions before the library's

  /// <summary>
  /// The members of the library's own types, each with what it takes: <c>n</c> a number, <c>i</c> an <c>Int</c>, <c>s</c> the
  /// receiver's type, <c>a</c> anything, <c>e</c> an element, <c>k</c> a key, <c>v</c> a value, <c>c</c> a collection, <c>f</c> a
  /// function: those for which <c>kotlinc</c> 2.4.21 on JDK 27 passes an extension of the program over, methods of the JDK's
  /// collections among them. Every other
  /// function of the library is an extension, before which one of the program comes (#4553).
  /// </summary>
  private static readonly ILookup<string, string> _numberMembers = Members(
    "compareTo:n plus:n minus:n times:n div:n rem:n inc: dec: toByte: toShort: toInt: toLong: toFloat: toDouble:");

  /// <summary>The members of the signed numbers, of the integers, and of the integers with bit functions of their own - a <c>Byte</c> and a <c>Short</c> have them as extensions - beside <see cref="_numberMembers"/>.</summary>
  private static readonly ILookup<string, string> _signedMembers = Members("unaryMinus: unaryPlus: toChar:");

  private static readonly ILookup<string, string> _integerMembers = Members("rangeTo:n rangeUntil:n");
  private static readonly ILookup<string, string> _bitMembers = Members("inv: and:s or:s xor:s");
  private static readonly ILookup<string, string> _shiftMembers = Members("shl:i shr:i");
  private static readonly ILookup<string, string> _signedShiftMembers = Members("ushr:i");
  private static readonly ILookup<string, string> _unsignedMembers = Members("toUByte: toUShort: toUInt: toULong:");
  private static readonly ILookup<string, string> _characterMembers = Members("compareTo:s plus:i minus:s minus:i rangeTo:s rangeUntil:s inc: dec: toByte: toShort: toInt: toLong: toFloat: toDouble: toChar:");
  private static readonly ILookup<string, string> _truthMembers = Members("not: and:s or:s xor:s compareTo:s");
  private static readonly ILookup<string, string> _textMembers = Members("get:i subSequence:ii compareTo:s plus:a chars: codePoints:");
  private static readonly ILookup<string, string> _arrayMembers = Members("get:i set:ie iterator: clone:");
  private static readonly ILookup<string, string> _listMembers = Members("get:i contains:e containsAll:c indexOf:e lastIndexOf:e isEmpty: iterator: listIterator: listIterator:i subList:ii forEach:f stream: parallelStream: spliterator:");
  private static readonly ILookup<string, string> _setMembers = Members("contains:e containsAll:c isEmpty: iterator: forEach:f stream: parallelStream: spliterator:");
  private static readonly ILookup<string, string> _mapMembers = Members("get:k containsKey:k containsValue:v isEmpty: getOrDefault:kv forEach:f");

  /// <summary>The members a collection has only where it is mutable, which its type in the IR does not tell.</summary>
  private static readonly ILookup<string, string> _listWriters = Members(
    "add:e add:ie addAll:c addAll:ic remove:e removeAt:i removeAll:c retainAll:c clear: set:ie addFirst:e addLast:e removeFirst: removeLast: removeIf:f replaceAll:f");

  private static readonly ILookup<string, string> _setWriters = Members("add:e addAll:c remove:e removeAll:c retainAll:c clear: removeIf:f");
  private static readonly ILookup<string, string> _mapWriters = Members("put:kv remove:k remove:kv putAll:c clear: putIfAbsent:kv computeIfAbsent:kf computeIfPresent:kf compute:kf merge:kvf replace:kv replace:kvv replaceAll:f");

  private static readonly HashSet<string> _mutableCollections = new(StringComparer.Ordinal) {
    "MutableList", "MutableSet", "MutableMap", "MutableCollection", "ArrayList", "ArrayDeque", "HashSet", "LinkedHashSet", "HashMap", "LinkedHashMap"
  };

  private static ILookup<string, string> Members(string table) => table.Split(' ').Select(entry => entry.Split(':')).ToLookup(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

  /// <summary>The properties that are members of the library's own types, which win over an extension property of the program.</summary>
  private static bool IsLibraryMember(IrType type, string name) => type switch {
    { IsString: true } => name == "length",
    { Kind: IrTypeKind.Map } => name is "size" or "keys" or "values" or "entries", { IsArray: true } or { IsCollection: true } => name == "size",
    _ => false
  };

  /// <summary>
  /// Whether a call that the library's functions with a lambda are inlined for by their name alone is of a method of the
  /// receiver's class or of an extension of the program (#4493). Only a name the program declares is asked for, so any
  /// other call costs nothing.
  /// </summary>
  private bool CallsDeclared(KMember member, KCall call) {
    if (!this._declaredMembers.Contains(member.Name) || member.Receiver is KSuper || !InlinedByName(member.Name, call))
      return false;

    if (this.StaticContainer(member.Receiver) is { } owner)
      return owner.Functions.ContainsKey(member.Name) || owner.Generics.ContainsKey(member.Name);

    if (this.ProbedType(member.Receiver) is not { } type)
      return false;

    var held = type.IsOptional ? type.Underlying! : type;
    return this.ContainerOf(held) is { } container && this.HasMethod(container, member.Name, call) || this.DeclaredExtension(held, member.Name, call) is not null;
  }

  /// <summary>The names of the functions the program declares in a class or for a receiver.</summary>
  private HashSet<string> _declaredMembers = [];

  /// <summary>The names of the functions among declarations and in the classes and objects among them, those of local classes and object expressions in a body too.</summary>
  private static IEnumerable<string> MemberNames(IEnumerable<KDeclaration> declarations) => declarations.SelectMany(declaration => declaration switch {
    KClass type => MemberNames(type.Members),
    KObject single => MemberNames(single.Members),
    KFunction function => InBody(function).Prepend(function.Name),
    _ => InBody(declaration)
  });

  private static IEnumerable<string> InBody(KNode node) => KotlinAstWalker.Descendants(node).SelectMany(pair => pair.Node switch {
    KLocalClass local => MemberNames([local.Class]),
    KObjectExpression value => MemberNames(value.Members),
    _ => []
  });

  /// <summary>Whether a call may be one the library's function of the name is inlined for before the receiver is looked at: one with a lambda, a reference or a comparator.</summary>
  private static bool InlinedByName(string name, KCall call)
    => call.Trailing is not null || name == "joinToString" || name.Contains("With", StringComparison.Ordinal) || call.Arguments.Any(argument => argument is KLambda or KReference or KNamedArgument { Value: KLambda or KReference });

  /// <summary>Whether a class has a method of a name, its own or inherited, that takes the arguments of a call.</summary>
  private bool HasMethod(Container container, string name, KCall call)
    => this.MethodsOf(container, name)?.Any(method => this.Takes(method, call)) == true
      || container.Supers.Any(super => super.Generics.GetValueOrDefault(name) is { Instance: true } generic && generic.Function.Parameters.Count == Count(call));

  private static int Count(KCall call) => call.Arguments.Count + (call.Trailing is null ? 0 : 1);

  /// <summary>
  /// The extensions of the program a call means of a receiver of a type: <see langword="null"/> where a member of the
  /// library's type or one every object has takes the arguments (#4553), or where no extension does and the library has a
  /// function of the name. A value that may be <c>null</c> has no members, so an extension of the nullable type is called.
  /// </summary>
  private List<Signature>? DeclaredExtension(IrType type, string name, KCall call) {
    if (this.ExtensionsOf(this._extensions, type, name) is not { } extensions)
      return null;

    if (type.IsOptional)
      return extensions;

    if (OfEveryObject(name) && Count(call) == 0)
      return null;

    if (this.LibraryNames(new IrLocal("receiver", type)) is not { } library)
      return extensions;

    if (this.MemberTakes(type, name, call, extensions))
      return null;

    return !library.Functions.ContainsKey(name) && !_anyFunctions.ContainsKey(name) || extensions.Any(extension => this.Takes(extension, call)) ? extensions : null;
  }

  /// <summary>Whether a member of a library's type takes the arguments of a call, so that it wins over the extensions of the program.</summary>
  private bool MemberTakes(IrType type, string name, KCall call, List<Signature> extensions) {
    if (call.Arguments.Any(argument => argument is KNamedArgument or KSpread))
      return false;

    if (name == "equals" && Count(call) == 1)
      return true;

    var (members, writers) = type switch {
      { IsString: true } => (_textMembers, null),
      { Kind: IrTypeKind.Bool } => (_truthMembers, null),
      { IsNumeric: true } when extensions.Any(extension => extension.Declaration.Receiver is { Name: "Char" }) => (_characterMembers, null),
      { IsNumeric: true } => (_numberMembers, null),
      { IsArray: true } => (_arrayMembers, null),
      { Kind: IrTypeKind.Map } => (_mapMembers, _mapWriters),
      { Kind: IrTypeKind.Set } => (_setMembers, _setWriters),
      _ => (_listMembers, (ILookup<string, string>?)_listWriters)
    };
    bool Suits(string takes) => takes.Length == Count(call) && takes.Select((kind, index) => (kind, index)).All(pair => this.SuitsMember(type, pair.kind, index: pair.index, call));
    if (members[name].Any(Suits) || ReferenceEquals(members, _numberMembers) && OfNumber(type).Any(table => table[name].Any(Suits)))
      return true;

    if (writers?[name].Any(Suits) != true)
      return false;

    // An extension of a mutable collection is called on one; of a read-only one, or under a name that does not say, the type does not tell which the value is.
    var declared = extensions[0].Declaration.Receiver!.Name;
    return _mutableCollections.Contains(declared) ? true
      : throw Refuse(KotlinFrontend.Function, call, $"'{name}', an extension the program declares for a {declared}, is outside the imported subset: of a mutable one Kotlin calls the member of the name");
  }

  /// <summary>The members a number of a type has beside those of every number.</summary>
  private static IEnumerable<ILookup<string, string>> OfNumber(IrType type) => type switch {
    { IsFloat: true } => [_signedMembers],
    { IsSigned: true, IsWideInteger: true } => [_integerMembers, _signedMembers, _bitMembers, _shiftMembers, _signedShiftMembers],
    { IsSigned: true } => [_integerMembers, _signedMembers],
    { IsWideInteger: true } => [_integerMembers, _unsignedMembers, _bitMembers, _shiftMembers],
    _ => [_integerMembers, _unsignedMembers, _bitMembers]
  };

  /// <summary>Whether an argument of a call is what a member of a library's type takes.</summary>
  private bool SuitsMember(IrType type, char kind, int index, KCall call) {
    var argument = index < call.Arguments.Count ? call.Arguments[index] : call.Trailing!;
    if (argument is KLambda or KReference { Name: not "class" })
      return kind is 'f' or 'a';

    return kind switch {
      'f' => SignatureOf(this.ProbedType(argument)) is not null,
      'a' => true,
      'n' => this.Lowers(() => this.Value(this.Expression(argument, null)) is { Type.IsNumeric: true } value && !this.IsChar(value) && (value.Type.IsFloat || value.Type.IsSigned) == (type.IsFloat || type.IsSigned) ? value : throw Refuse(KotlinFrontend.Scalar, argument, "no number")),
      'c' => this.ProbedType(argument) is { IsCollection: true },
      _ => this.Fits(argument, kind switch { 'i' => IrType.I32, 's' => type, 'k' => type.Key!, _ => type.Element! })
    };
  }

  /// <summary>Whether an argument is a value a parameter of a type takes: of the integer constants only a literal without a suffix is of another type than its own.</summary>
  private bool Fits(KExpression argument, IrType type) => this.Lowers(() => {
    var value = this.Expression(argument, type);
    return value is IrConst && type.IsNumeric && value.Type != type && !IsPlainLiteral(argument) ? throw Refuse(KotlinFrontend.Scalar, argument, "a constant of another type") : this.Coerce(value, type, argument);
  });

  private static bool IsPlainLiteral(KExpression argument) => argument is KInteger { Long: false, Unsigned: false } || argument is KPrefix { Operator: "-" or "+", Operand: var operand } && IsPlainLiteral(operand);

  /// <summary>
  /// Whether a function of the program takes the arguments of a call: as many as it has parameters without a default, each
  /// of the parameter's type. Of a lambda the number of its parameters is asked for alone, as its body says nothing of the
  /// function it is for; what the subset lacks in it is then refused there.
  /// </summary>
  private bool Takes(Signature signature, KCall call) {
    var parameters = signature.Declaration.Parameters;
    var folded = call.Trailing is { } trailing ? Packed(parameters, call with { Arguments = Trailed(parameters, call.Arguments, trailing), Trailing = null }) : Packed(parameters, call);
    var given = new bool[parameters.Count];
    for (var position = 0; position < folded.Arguments.Count; ++position) {
      var (index, argument) = folded.Arguments[position] is KNamedArgument named
        ? (Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1), named.Value)
        : (position, folded.Arguments[position]);
      if (index < 0 || index >= parameters.Count || given[index] || !this.Suits(argument, parameters[index], signature.Parameters[index]))
        return false;

      given[index] = true;
    }

    return !given.Where((present, index) => !present && signature.Defaults[index] is null).Any();
  }

  private bool Suits(KExpression argument, KParameter parameter, IrType type) {
    if (argument is not KLambda lambda)
      return this.Fits(argument, type);

    if (SignatureOf(type) is not { } function)
      return false;

    var count = function.Parameters.Count - (parameter.Type!.Receiver is null ? 0 : 1);
    return lambda.Parameters.Count == count || lambda.Parameters.Count == 0 && count <= 1;
  }

  #endregion

}
