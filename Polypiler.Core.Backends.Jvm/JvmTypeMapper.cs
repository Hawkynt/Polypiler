using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Maps IR types, declarations, and exception classes to JVM descriptors, verification types,
/// array element tags, synthetic helper class names, and JDK exception internal names.
/// </summary>
internal static class JvmTypeMapper {

  /// <summary>The class of the arbitrary-precision integer.</summary>
  public const string BigIntegerClass = "java/math/BigInteger";

  /// <summary>The class of the exceptions a method need not declare.</summary>
  public const string RuntimeExceptionClass = "java/lang/RuntimeException";

  /// <summary>Whether an <see cref="IrType"/> is supported by the JVM backend: every type but the dynamic one.</summary>
  public static bool IsSupportedType(IrType type) => type.Kind switch {
    IrTypeKind.Variant => false,
    IrTypeKind.Optional => IsSupportedType(type.Underlying!),
    IrTypeKind.Array or IrTypeKind.List or IrTypeKind.Set or IrTypeKind.Sequence or IrTypeKind.Async => IsSupportedType(type.Element!),
    IrTypeKind.Map => IsSupportedType(type.Key!) && IsSupportedType(type.Element!),
    IrTypeKind.Function => IsSupportedType(type.Signature!.Result) && type.Signature.Parameters.All(IsSupportedType),
    IrTypeKind.Union => type.UnionType!.Members.All(IsSupportedType),
    _ => true
  };

  /// <summary>Whether an IR type is represented as a JVM primitive (non-reference) value.</summary>
  public static bool IsJvmPrimitive(IrType type) {
    var integral = type.Integral;
    return integral.Representation == IrType.Bool || integral.IsNumeric;
  }

  /// <summary>Returns the number of JVM local/stack slots occupied by a non-void IR type (2 for 64-bit, 1 otherwise).</summary>
  public static int SlotCount(IrType type) => type.Integral.Kind is IrTypeKind.I64 or IrTypeKind.U64 or IrTypeKind.F64 ? 2 : 1;

  /// <summary>Returns the JVM boxed wrapper internal class name and unbox method name for a primitive/enum IR type.</summary>
  public static (string BoxInternalName, string UnboxMethod) BoxInfo(IrType underlying) => underlying.Integral.Kind switch {
    IrTypeKind.Bool => ("java/lang/Boolean", "booleanValue"),
    IrTypeKind.I8 or IrTypeKind.U8 => ("java/lang/Byte", "byteValue"),
    IrTypeKind.I16 => ("java/lang/Short", "shortValue"),
    IrTypeKind.U16 => ("java/lang/Character", "charValue"),
    IrTypeKind.I64 or IrTypeKind.U64 => ("java/lang/Long", "longValue"),
    IrTypeKind.F32 => ("java/lang/Float", "floatValue"),
    IrTypeKind.F64 => ("java/lang/Double", "doubleValue"),
    _ => ("java/lang/Integer", "intValue")
  };

  /// <summary>Returns the JVMS <c>newarray</c> type code for a primitive array element type.</summary>
  public static JvmArrayType PrimitiveArrayType(IrType element) => element.Integral.Kind switch {
    IrTypeKind.Bool => JvmArrayType.Boolean,
    IrTypeKind.I8 or IrTypeKind.U8 => JvmArrayType.Byte,
    IrTypeKind.I16 => JvmArrayType.Short,
    IrTypeKind.U16 => JvmArrayType.Char,
    IrTypeKind.I32 or IrTypeKind.U32 => JvmArrayType.Int,
    IrTypeKind.I64 or IrTypeKind.U64 => JvmArrayType.Long,
    IrTypeKind.F32 => JvmArrayType.Float,
    _ => JvmArrayType.Double
  };

  /// <summary>Returns the JVM array load opcode for an element type.</summary>
  public static JvmOpcode ArrayLoadOpcode(IrType element) => element.Integral.Kind switch {
    IrTypeKind.Bool or IrTypeKind.I8 or IrTypeKind.U8 => JvmOpcode.Baload,
    IrTypeKind.I16 => JvmOpcode.Saload,
    IrTypeKind.U16 => JvmOpcode.Caload,
    IrTypeKind.I32 or IrTypeKind.U32 => JvmOpcode.Iaload,
    IrTypeKind.I64 or IrTypeKind.U64 => JvmOpcode.Laload,
    IrTypeKind.F32 => JvmOpcode.Faload,
    IrTypeKind.F64 => JvmOpcode.Daload,
    _ => JvmOpcode.Aaload
  };

  /// <summary>Returns the JVM array store opcode for an element type.</summary>
  public static JvmOpcode ArrayStoreOpcode(IrType element) => element.Integral.Kind switch {
    IrTypeKind.Bool or IrTypeKind.I8 or IrTypeKind.U8 => JvmOpcode.Bastore,
    IrTypeKind.I16 => JvmOpcode.Sastore,
    IrTypeKind.U16 => JvmOpcode.Castore,
    IrTypeKind.I32 or IrTypeKind.U32 => JvmOpcode.Iastore,
    IrTypeKind.I64 or IrTypeKind.U64 => JvmOpcode.Lastore,
    IrTypeKind.F32 => JvmOpcode.Fastore,
    IrTypeKind.F64 => JvmOpcode.Dastore,
    _ => JvmOpcode.Aastore
  };

  /// <summary>Returns the JVM return opcode for a return type.</summary>
  public static JvmOpcode ReturnOpcode(IrType type) {
    if (type.Representation == IrType.Void)
      return JvmOpcode.Return;
    if (!IsJvmPrimitive(type))
      return JvmOpcode.Areturn;

    return type.Integral.Kind switch {
      IrTypeKind.I64 or IrTypeKind.U64 => JvmOpcode.Lreturn,
      IrTypeKind.F32 => JvmOpcode.Freturn,
      IrTypeKind.F64 => JvmOpcode.Dreturn,
      _ => JvmOpcode.Ireturn
    };
  }

  /// <summary>Maps an IR library exception class to its corresponding JDK exception internal name.</summary>
  public static string ExceptionInternalName(IrClassType cls) => cls.Name switch {
    "ArithmeticException" or "DivideByZeroException" or "OverflowException" => "java/lang/ArithmeticException",
    "IndexOutOfRangeException" => "java/lang/IndexOutOfBoundsException",
    "NullReferenceException" => "java/lang/NullPointerException",
    "InvalidCastException" => "java/lang/ClassCastException",
    "InvalidOperationException" => "java/lang/IllegalStateException",
    "ArgumentException" or "ArgumentOutOfRangeException" => "java/lang/IllegalArgumentException",
    "KeyNotFoundException" => "java/util/NoSuchElementException",
    "FormatException" => "java/lang/NumberFormatException",
    "AssertionException" => RuntimeExceptionClass,
    "NotSupportedException" => "java/lang/UnsupportedOperationException",
    "IoError" => "java/io/IOException",
    _ => "java/lang/Exception"
  };

  /// <summary>Whether the JDK exception class has a direct <c>(String, Throwable)</c> constructor in Java 8+.</summary>
  public static bool HasMessageAndCauseCtor(string internalName)
    => internalName is "java/lang/Exception" or RuntimeExceptionClass or "java/lang/IllegalArgumentException" or "java/lang/IllegalStateException"
      or "java/lang/UnsupportedOperationException" or "java/io/IOException";

  /// <summary>Sanitizes an IR module name into a valid JVM simple class identifier.</summary>
  public static string ClassName(string moduleName) {
    var sb = new StringBuilder(moduleName.Length);
    foreach (var ch in moduleName)
      if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '$')
        sb.Append(ch);

    if (sb.Length == 0 || char.IsDigit(sb[0]))
      sb.Insert(0, '_');

    return sb.ToString();
  }

  /// <summary>Sanitizes a type, method, or field name into a valid, collision-free JVMS unqualified identifier.</summary>
  public static string SanitizeIdentifier(string name) {
    var sb = new StringBuilder(name.Length);
    foreach (var ch in name) {
      if (char.IsLetterOrDigit(ch) || ch is '_' or '$')
        sb.Append(ch);
      else
        sb.Append("$x").Append(((int)ch).ToString("X2", CultureInfo.InvariantCulture));
    }

    return sb.ToString();
  }

}

/// <summary>
/// Resolves JVM internal class names, field/method descriptors, and verification types within one IR module.
/// </summary>
internal sealed class JvmModuleNames {

  private readonly string _packagePrefix;
  private readonly string _moduleSimpleName;
  private readonly Dictionary<IrTypeDeclaration, string> _declNames = new(ReferenceEqualityComparer.Instance);

  /// <summary>Initializes name resolution for <paramref name="module"/> with optional <paramref name="packageName"/>.</summary>
  public JvmModuleNames(IrModule module, string? packageName) {
    this._moduleSimpleName = JvmTypeMapper.ClassName(module.Name);
    this._packagePrefix = string.IsNullOrWhiteSpace(packageName) ? "" : packageName.Trim().Replace('.', '/') + "/";
    this.ModuleInternalName = this._packagePrefix + this._moduleSimpleName;
    this._changedTypes = JvmLinkedTables.Of(module);
    var named = JvmExceptionSelection.Named(module);
    this._ownBases = JvmExceptionSelection.OwnClasses(named);
    this.ChangedCollectionName = named.Contains(IrExceptionClass.InvalidOperationException)
      ? JvmTypeMapper.ExceptionInternalName(IrExceptionClass.InvalidOperationException)
      : "java/util/ConcurrentModificationException";

    var used = this._used;
    used.Add(this.ModuleInternalName);
    foreach (var decl in module.Types) {
      if (decl is IrEnumType)
        continue;

      var simple = JvmTypeMapper.SanitizeIdentifier(decl.Name);
      var candidate = this._packagePrefix + simple;
      if (!used.Add(candidate)) {
        candidate = this._packagePrefix + simple + "$Type";
        used.Add(candidate);
      }

      this._declNames[decl] = candidate;
    }

    foreach (var union in IrUnions.Named(module)) {
      var simple = string.Join("Or", union.Members.Select(ReadableName));
      var candidate = this.ModuleInternalName + "$" + simple;
      for (var number = 2; !used.Add(candidate); ++number)
        candidate = this.ModuleInternalName + "$" + simple + number.ToString(CultureInfo.InvariantCulture);

      this._unions[union] = candidate;
    }
  }

  private readonly Dictionary<IrUnionType, string> _unions = [];

  /// <summary>The names of the module's class, of its declared types and unions, and of the lists of numbers.</summary>
  private readonly HashSet<string> _used = new(StringComparer.Ordinal);

  /// <summary>The lists of numbers named so far, by the descriptor of their elements.</summary>
  private readonly SortedDictionary<string, (IrType Element, string Name)> _numberLists = new(StringComparer.Ordinal);

  /// <summary>An element type and the internal name of its list class, for every list of numbers named so far (#3054).</summary>
  public IEnumerable<(IrType Element, string Name)> NumberLists => this._numberLists.Values;

  /// <summary>
  /// The internal name of the class of a list whose elements are primitives of the JVM: the module's class, <c>$</c> and the
  /// JVM's name of the element, <c>IntList</c>; <see langword="null"/> for any other type, a list of references among them.
  /// </summary>
  public string? NumberListName(IrType type) {
    if (!type.IsList || !JvmTypeMapper.IsJvmPrimitive(type.Element!))
      return null;

    var descriptor = this.Descriptor(type.Element!);
    if (this._numberLists.TryGetValue(descriptor, out var known))
      return known.Name;

    var name = this.Unused(JvmTypeMapper.PrimitiveArrayType(type.Element!) + "List");
    this._numberLists[descriptor] = (type.Element!, name);
    return name;
  }

  /// <summary>
  /// The collections the JDK has no class for: maps and sets whose loops may change them (#3078) or with slots (#3076), and lists
  /// of references whose checked loops may change them (#3077).
  /// </summary>
  private readonly HashSet<IrType> _changedTypes;

  private readonly SortedDictionary<MapOrder, (string Table, string Entry)> _linkedTables = [];

  /// <summary>The internal names of the class of the tables and of their entries, for each order a type has named one for.</summary>
  public IReadOnlyDictionary<MapOrder, (string Table, string Entry)> LinkedTables => this._linkedTables;

  /// <summary>
  /// The internal name of the class of a map or a set the JDK has none for: <c>$LinkedTable</c> behind the module's in the order
  /// of insertion, <c>$SlotTable</c> in that of .NET's slots; <see langword="null"/> for any other type.
  /// </summary>
  public string? LinkedTableName(IrType type) {
    if (type.IsList || !this._changedTypes.Contains(type))
      return null;

    if (!this._linkedTables.TryGetValue(type.Order, out var names)) {
      var kind = type.Order == MapOrder.SlotReuse ? "Slot" : "Linked";
      this._linkedTables[type.Order] = names = (this.Unused(kind + "Table"), this.Unused(kind + "Entry"));
    }

    return names.Table;
  }

  /// <summary>The internal name of the class of the lists that count their changes, once a type has named it (#3077).</summary>
  public string? CountedList { get; private set; }

  /// <summary>
  /// The internal name of the class of a list of references: <c>$CountedList</c> behind the module's where a checked loop may
  /// change one of the type, else <c>ArrayList</c>, which the former extends.
  /// </summary>
  private string ReferenceListName(IrType type)
    => this._changedTypes.Contains(type) ? this.CountedList ??= this.Unused("CountedList") : "java/util/ArrayList";

  /// <summary>The library exceptions the module has a class of its own for, with the class of the JDK it extends (#3086, #3094).</summary>
  private readonly IReadOnlyDictionary<IrClassType, string> _ownBases;

  private readonly SortedDictionary<string, (string Name, string Base)> _ownExceptions = new(StringComparer.Ordinal);

  /// <summary>The internal names of the module's own exceptions that a class file has named so far, and of their bases.</summary>
  public IEnumerable<(string Name, string Base)> OwnExceptions => this._ownExceptions.Values;

  /// <summary>Whether the module has a class of its own for a library exception, which the JDK does not throw.</summary>
  /// <param name="library">The library class.</param>
  /// <returns><see langword="true"/> where a handler, a type test or a cast tells it from the exceptions around it.</returns>
  public bool HasOwn(IrClassType library) => this._ownBases.ContainsKey(library);

  /// <summary>
  /// The internal name of the exception of an index outside a list: the module's own <c>ArgumentOutOfRangeException</c> where it
  /// has one, else <c>IndexOutOfBoundsException</c>, which the lists of the JDK throw.
  /// </summary>
  public string ListFailureName
    => this.DeclarationInternalName(this.HasOwn(IrExceptionClass.ArgumentOutOfRangeException) ? IrExceptionClass.ArgumentOutOfRangeException : IrExceptionClass.IndexOutOfRangeException);

  /// <summary>
  /// The internal name of the exception of a collection changed in a checked loop: that of <c>InvalidOperationException</c> where
  /// the module names the class, else the one the JDK has for it.
  /// </summary>
  public string ChangedCollectionName { get; }

  /// <summary>Whether an exception class has a <c>(String, Throwable)</c> constructor: some of the JDK's, and the module's own that extend one of them.</summary>
  public bool HasMessageAndCauseCtor(string internalName)
    => JvmTypeMapper.HasMessageAndCauseCtor(internalName) || this._ownExceptions.Values.Any(own => own.Name == internalName && JvmTypeMapper.HasMessageAndCauseCtor(own.Base));

  /// <summary>A name of a class of the module no other class has: the module's class, <c>$</c>, the name, and a number where it is taken.</summary>
  private string Unused(string name) {
    var simple = this.ModuleInternalName + "$" + name;
    var unused = simple;
    for (var number = 2; !this._used.Add(unused); ++number)
      unused = simple + number.ToString(CultureInfo.InvariantCulture);

    return unused;
  }

  /// <summary>Every union type the module uses, with the internal name of its interface or abstract class, in the order of first use.</summary>
  public IEnumerable<KeyValuePair<IrUnionType, string>> Unions => this._unions;

  /// <summary>The internal name of the sealed interface (or abstract class) of a union: the module's class, <c>$</c>, the members' names joined by <c>Or</c>.</summary>
  public string UnionInternalName(IrUnionType union) => this._unions[union];

  /// <summary>The internal name of the record (or final class) of a member of a union: the union's, <c>$</c>, the member's name.</summary>
  public string UnionMemberInternalName(IrUnionType union, int member) => this._unions[union] + "$" + ReadableName(union.Members[member]);

  /// <summary>The name of a member type in the name of a union: <c>Int32</c>, <c>String</c>, <c>OptionalInt32</c>, the name of a struct or class.</summary>
  public static string ReadableName(IrType type) => type switch {
    { IsOptional: true, Underlying: { } held } => "Optional" + ReadableName(held),
    { Declaration: { } declaration } => JvmTypeMapper.SanitizeIdentifier(declaration.Name),
    { IsString: true } => "String",
    { IsArray: true, Element: { } element } => "ArrayOf" + ReadableName(element),
    _ => _scalarNames.GetValueOrDefault(type.Integral.Kind, type.Integral.Kind.ToString())
  };

  private static readonly Dictionary<IrTypeKind, string> _scalarNames = new() {
    [IrTypeKind.Bool] = "Boolean",
    [IrTypeKind.I8] = "Int8",
    [IrTypeKind.U8] = "UInt8",
    [IrTypeKind.I16] = "Int16",
    [IrTypeKind.U16] = "UInt16",
    [IrTypeKind.I32] = "Int32",
    [IrTypeKind.U32] = "UInt32",
    [IrTypeKind.I64] = "Int64",
    [IrTypeKind.U64] = "UInt64",
    [IrTypeKind.F32] = "Single",
    [IrTypeKind.F64] = "Double"
  };

  /// <summary>The internal JVM name of the main module class.</summary>
  public string ModuleInternalName { get; }

  /// <summary>The internal JVM name of the interface of the module's sequences of <paramref name="element"/> (#4400).</summary>
  public string SequenceInterfaceName(IrType element) => this.ModuleInternalName + "$Seq_" + this.TypeKey(element);

  /// <summary>The internal JVM name of the class of the cursors over the module's sequences of <paramref name="element"/>.</summary>
  public string CursorClassName(IrType element) => this.ModuleInternalName + "$Cursor_" + this.TypeKey(element);

  /// <summary>Returns the internal JVM name for a declared struct, class, interface, or library exception class.</summary>
  public string DeclarationInternalName(IrTypeDeclaration decl) {
    if (decl is not IrClassType cls || !IrExceptionClass.IsLibrary(cls))
      return this._declNames[decl];
    if (!this.HasOwn(cls))
      return JvmTypeMapper.ExceptionInternalName(cls);
    if (!this._ownExceptions.TryGetValue(cls.Name, out var own))
      this._ownExceptions[cls.Name] = own = (this.Unused(cls.Name), this._ownBases[cls]);

    return own.Name;
  }

  /// <summary>Returns the JVM superclass internal name for a user <see cref="IrClassType"/>.</summary>
  public string SuperClassInternalName(IrClassType cls) {
    if (cls.Base is null)
      return "java/lang/Object";
    if (cls.Base == IrExceptionClass.Exception)
      return JvmTypeMapper.RuntimeExceptionClass;

    return this.DeclarationInternalName(cls.Base);
  }

  /// <summary>Builds a deterministic short key for an IR type used in synthetic helper class names.</summary>
  public string TypeKey(IrType type) {
    if (type.IsFunction)
      return "Fn_" + this.FunctionKey(type.Signature!);

    return JvmTypeMapper.SanitizeIdentifier(this.Descriptor(type));
  }

  /// <summary>Builds a deterministic signature key for an <see cref="IrFunctionType"/>.</summary>
  public string FunctionKey(IrFunctionType sig)
    => string.Join("_", sig.Parameters.Select(this.TypeKey)) + "__" + this.TypeKey(sig.Result);

  /// <summary>Returns the internal JVM name of the functional interface for <paramref name="signature"/>.</summary>
  public string FunctionInterfaceName(IrFunctionType signature)
    => this.ModuleInternalName + "$Fn_" + this.FunctionKey(signature);

  /// <summary>Returns the internal JVM name of the mutable capture cell class for <paramref name="type"/>.</summary>
  public string CellClassName(IrType type)
    => this.ModuleInternalName + "$Cell_" + this.TypeKey(type);

  /// <summary>Returns the internal JVM name of the array-sequence wrapper class for <paramref name="element"/>.</summary>
  public string ArraySequenceClassName(IrType element)
    => this.ModuleInternalName + "$ArrSeq_" + this.TypeKey(element);

  /// <summary>Returns the internal JVM name of the span/memory slice helper class for <paramref name="element"/>.</summary>
  public string SpanClassName(IrType element)
    => this.ModuleInternalName + "$Span_" + this.TypeKey(element);

  /// <summary>Returns the internal JVM name of the bounded pointer helper class for <paramref name="element"/>.</summary>
  public string PointerClassName(IrType element)
    => element.Representation == IrType.Void ? "java/lang/Object" : this.ModuleInternalName + "$Ptr_" + this.TypeKey(element);

  /// <summary>Returns the internal JVM class/array name representing a non-primitive IR type.</summary>
  public string ReferenceInternalName(IrType type) {
    if (type.IsString)
      return "java/lang/String";
    if (type.IsBigInt)
      return JvmTypeMapper.BigIntegerClass;
    // An optional reference is the reference itself, null for none (#1756).
    if (type.IsOptional && type.Underlying!.IsOptionalReference)
      return this.ReferenceInternalName(type.Underlying);
    // So is an optional arbitrary-precision integer, which is no primitive a box holds (#2850).
    if (type is { IsOptional: true, Underlying.IsBigInt: true })
      return JvmTypeMapper.BigIntegerClass;
    // And an optional view a variable or a field keeps, which is a reference to the class of its span (#4110, #4256).
    if (type is { IsOptional: true, Underlying.IsMemory: true })
      return this.SpanClassName(type.Underlying.Element!);
    if (type.IsOptional)
      return type.Underlying!.IsStruct ? this.DeclarationInternalName(type.Underlying.Declaration!) : JvmTypeMapper.BoxInfo(type.Underlying).BoxInternalName;
    if (type.IsArray)
      return this.Descriptor(type);
    if (type.UnionType is { } union)
      return this.UnionInternalName(union);
    if (type.IsStruct || type.IsObject)
      return this.DeclarationInternalName(type.Declaration!);
    if (type.IsFunction)
      return this.FunctionInterfaceName(type.Signature!);
    if (type.IsList)
      return this.NumberListName(type) ?? this.ReferenceListName(type);
    if (type.Kind == IrTypeKind.Map)
      return this.LinkedTableName(type) ?? "java/util/LinkedHashMap";
    if (type.Kind == IrTypeKind.Set)
      return this.LinkedTableName(type) ?? "java/util/LinkedHashSet";
    if (type.IsLazySequence)
      return this.SequenceInterfaceName(type.Element!);
    if (type.IsAsync)
      return "java/util/concurrent/CompletableFuture";
    if (type.IsView || type.IsMemory)
      return this.SpanClassName(type.Element!);

    return this.PointerClassName(type.Element!);
  }

  /// <summary>Returns the JVM field/parameter/return descriptor for a supported IR type.</summary>
  public string Descriptor(IrType type) {
    if (type.IsOptional && type.Underlying!.IsOptionalReference)
      return this.Descriptor(type.Underlying);
    if (type.IsEnum)
      return this.Descriptor(type.Integral);
    if (type.IsArray)
      return "[" + this.Descriptor(type.Element!);
    if (type.Representation == IrType.Void)
      return "V";
    if (!JvmTypeMapper.IsJvmPrimitive(type))
      return "L" + this.ReferenceInternalName(type) + ";";

    return type.Kind switch {
      IrTypeKind.Bool => "Z",
      IrTypeKind.I8 or IrTypeKind.U8 => "B",
      IrTypeKind.I16 => "S",
      IrTypeKind.U16 => "C",
      IrTypeKind.I32 or IrTypeKind.U32 => "I",
      IrTypeKind.I64 or IrTypeKind.U64 => "J",
      IrTypeKind.F32 => "F",
      _ => "D"
    };
  }

  /// <summary>Returns the JVM method descriptor for parameter types and a return type.</summary>
  public string MethodDescriptor(IReadOnlyList<IrType> parameterTypes, IrType returnType) {
    var sb = new StringBuilder("(");
    foreach (var param in parameterTypes)
      sb.Append(this.Descriptor(param));
    sb.Append(')').Append(this.Descriptor(returnType));
    return sb.ToString();
  }

  /// <summary>Returns the JVM method descriptor for an <see cref="IrFunction"/>, optionally skipping the receiver parameter.</summary>
  public string MethodDescriptor(IrFunction function, bool skipFirstParam = false) {
    var sb = new StringBuilder("(");
    for (var i = skipFirstParam ? 1 : 0; i < function.Parameters.Count; ++i)
      sb.Append(this.Descriptor(function.Parameters[i].Type));
    sb.Append(')').Append(this.Descriptor(function.ReturnType));
    return sb.ToString();
  }

  /// <summary>Returns the JVM method descriptor for a foreign function declaration.</summary>
  public string MethodDescriptor(IrForeignFunction foreign) {
    var sb = new StringBuilder("(");
    foreach (var param in foreign.Parameters)
      sb.Append(this.Descriptor(param.Type));
    sb.Append(')').Append(this.Descriptor(foreign.ReturnType));
    return sb.ToString();
  }

  /// <summary>Returns the JVMS §4.7.4 verification type for a supported non-void IR type.</summary>
  public VType VerificationType(IrType type, ConstantPool pool) {
    if (type.IsEnum)
      return this.VerificationType(type.Integral, pool);
    if (!JvmTypeMapper.IsJvmPrimitive(type))
      return VType.Object(pool.AddClass(this.ReferenceInternalName(type)));

    return type.Kind switch {
      IrTypeKind.I64 or IrTypeKind.U64 => VType.Long,
      IrTypeKind.F32 => VType.Float,
      IrTypeKind.F64 => VType.Double,
      _ => VType.Int
    };
  }

}
