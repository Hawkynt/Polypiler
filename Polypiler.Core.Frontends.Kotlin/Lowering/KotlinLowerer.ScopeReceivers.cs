using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>x.run { … }</c>, <c>x.apply { … }</c> and <c>with(x) { … }</c> over a <c>java.io.File</c>, a
/// <c>StringBuilder</c> (#3760), a <c>java.util.Properties</c> (#4032) or a <c>java.nio.ByteBuffer</c> (#4409): the receiver evaluated once and held, the lambda inlined with it as its implicit
/// receiver, as the builders of #2835 and #3395 have theirs. In the lambda an unqualified member of the receiver -
/// <c>mkdirs()</c>, <c>name</c>, <c>append(x)</c>, <c>length</c>, <c>setProperty(k, v)</c>, <c>size</c>, <c>putInt(x)</c>, <c>int</c> - and <c>this</c>, <c>this@run</c>, <c>this@apply</c>,
/// <c>this@with</c> name the receiver before a property or a function of the file or a class around it; a variable
/// or a local function still hides it, and an inner receiver that has the member takes it before an outer one.
/// <c>apply</c> gives the receiver, <c>run</c> and <c>with</c> the lambda's result. A receiver of a class of the program, a
/// text, a number, a collection or a <c>MessageDigest</c> is one of any type (#3145, <see cref="HasProperty"/>); one of a type
/// whose members the subset does not know is refused by name.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Scope receivers

  /// <summary>The functions of a file an unqualified call in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names.</summary>
  private static readonly HashSet<string> _fileReceiverMembers = new(System.StringComparer.Ordinal) {
    "exists", "length", "lastModified", "listFiles", "list", "mkdir", "mkdirs", "delete", "renameTo", "readText", "writeText", "readBytes",
    "writeBytes", "inputStream", "outputStream", "copyTo", "toString", "hashCode"
  };

  /// <summary>The properties of a file an unqualified name in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names.</summary>
  private static readonly HashSet<string> _fileReceiverProperties = new(System.StringComparer.Ordinal) {
    "path", "name", "parent", "parentFile", "isAbsolute", "absolutePath", "absoluteFile", "isDirectory", "isFile", "isHidden", "extension",
    "nameWithoutExtension"
  };

  /// <summary>
  /// The functions of a file the subset lacks, each with the numbers of arguments it takes: the public methods of
  /// <c>java.io.File</c> of JDK 27 and the extensions of <c>kotlin.io</c> 2.4.21. An unqualified call of one in the lambda
  /// is the receiver's under kotlinc, whatever the file or a class around it declares.
  /// </summary>
  private static readonly Dictionary<string, (int Least, int Most)> _lackingFileFunctions = Counts(
    "appendBytes:1 appendText:1-2 bufferedReader:0-2 bufferedWriter:0-2 canExecute:0 canRead:0 canWrite:0 compareTo:1 copyRecursively:1-3 " +
    "createNewFile:0 deleteOnExit:0 deleteRecursively:0 endsWith:1 equals:1 forEachBlock:1-2 forEachLine:1-2 getAbsoluteFile:0 getAbsolutePath:0 " +
    "getCanonicalFile:0 getCanonicalPath:0 getFreeSpace:0 getName:0 getParent:0 getParentFile:0 getPath:0 getTotalSpace:0 getUsableSpace:0 " +
    "isAbsolute:0 isDirectory:0 isFile:0 isHidden:0 normalize:0 printWriter:0-1 readLines:0-1 reader:0-1 relativeTo:1 relativeToOrNull:1 " +
    "relativeToOrSelf:1 resolve:1 resolveSibling:1 setExecutable:1-2 setLastModified:1 setReadOnly:0 setReadable:1-2 setWritable:1-2 startsWith:1 " +
    "subPath:2 toPath:0 toRelativeString:1 toURI:0 toURL:0 useLines:1-2 walk:0-1 walkBottomUp:0 walkTopDown:0 writer:0-1"
  );

  /// <summary>The functions of a <c>StringBuilder</c> the subset lacks: those of the JDK's class and the extensions of <c>kotlin.text</c> on it and on a <c>CharSequence</c>.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _lackingTextFunctions = Counts(
    "all:1 any:0-1 appendCodePoint:1 appendRange:3 appendln:0-1 asIterable:0 asSequence:0 associate:1 associateBy:1-2 associateByTo:2-3 " +
    "associateTo:2 associateWith:1 associateWithTo:2 capacity:0 chars:0 chunked:1-2 chunkedSequence:1-2 codePointAt:1 codePointBefore:1 " +
    "codePointCount:2 codePoints:0 commonPrefixWith:1-2 commonSuffixWith:1-2 compareTo:1 contains:1-2 contentEquals:1-2 count:0-1 delete:2 " +
    "deleteAt:1 deleteRange:2 drop:1 dropLast:1 dropLastWhile:1 dropWhile:1 elementAt:1 elementAtOrElse:2 elementAtOrNull:1 endsWith:1-2 " +
    "ensureCapacity:1 equals:1 filter:1 filterIndexed:1 filterIndexedTo:2 filterNot:1 filterNotTo:2 filterTo:2 find:1 findAnyOf:1-3 findLast:1 " +
    "findLastAnyOf:1-3 first:0-1 firstNotNullOf:1 firstNotNullOfOrNull:1 firstOrNull:0-1 flatMap:1 flatMapIndexed:1 flatMapIndexedTo:2 " +
    "flatMapTo:2 fold:2 foldIndexed:2 foldRight:2 foldRightIndexed:2 forEach:1 forEachIndexed:1 getChars:4 getOrElse:2 getOrNull:1 groupBy:1-2 " +
    "groupByTo:2-3 groupingBy:1 hasSurrogatePairAt:1 ifBlank:1 ifEmpty:1 indexOf:1-3 indexOfAny:1-3 indexOfFirst:1 indexOfLast:1 insertRange:4 " +
    "isBlank:0 isNotBlank:0 isNullOrBlank:0 isNullOrEmpty:0 iterator:0 last:0-1 lastIndexOf:1-3 lastIndexOfAny:1-3 lastOrNull:0-1 lineSequence:0 " +
    "lines:0 map:1 mapIndexed:1 mapIndexedNotNull:1 mapIndexedNotNullTo:2 mapIndexedTo:2 mapNotNull:1 mapNotNullTo:2 mapTo:2 matches:1 max:0 " +
    "maxBy:1 maxByOrNull:1 maxOf:1 maxOfOrNull:1 maxOfWith:1 maxOfWithOrNull:1 maxOrNull:0 maxWith:1 maxWithOrNull:1 min:0 minBy:1 minByOrNull:1 " +
    "minOf:1 minOfOrNull:1 minOfWith:1 minOfWithOrNull:1 minOrNull:0 minWith:1 minWithOrNull:1 none:0-1 offsetByCodePoints:2 onEach:1 " +
    "onEachIndexed:1 padEnd:1-2 padStart:1-2 partition:1 random:0-1 randomOrNull:0-1 reduce:1 reduceIndexed:1 reduceIndexedOrNull:1 " +
    "reduceOrNull:1 reduceRight:1 reduceRightIndexed:1 reduceRightIndexedOrNull:1 reduceRightOrNull:1 regionMatches:1-5 removePrefix:1 " +
    "removeRange:1-2 removeSuffix:1 removeSurrounding:1-2 repeat:1-2 replace:2-3 replaceFirst:2 replaceRange:2-3 reversed:0 runningFold:2 " +
    "runningFoldIndexed:2 runningReduce:1 runningReduceIndexed:1 scan:2 scanIndexed:2 set:2 setCharAt:2 setRange:3 single:0-1 singleOrNull:0-1 " +
    "slice:1 split:1-3 splitToSequence:1-3 startsWith:1-3 subSequence:1-2 substring:1-2 sumBy:1 sumByDouble:1 sumOf:1 take:1 takeLast:1 " +
    "takeLastWhile:1 takeWhile:1 toCharArray:0-4 toCollection:1 toHashSet:0 toList:0 toMutableList:0 toSet:0 toSortedSet:0 trim:0-9 trimEnd:0-9 " +
    "trimStart:0-9 trimToSize:0 windowed:1-4 windowedSequence:1-4 withIndex:0 zip:1-2 zipWithNext:0-1"
  );

  /// <summary>The functions of a <c>Properties</c> an unqualified call in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names (#4032).</summary>
  private static readonly HashSet<string> _propertiesReceiverMembers = new(System.StringComparer.Ordinal) {
    "getProperty", "setProperty", "remove", "containsKey", "isEmpty", "stringPropertyNames", "load"
  };

  /// <summary>The properties of a <c>Properties</c> an unqualified name in the lambda names.</summary>
  private static readonly HashSet<string> _propertiesReceiverProperties = new(System.StringComparer.Ordinal) { "size" };

  /// <summary>
  /// The functions of a <c>Properties</c> the subset lacks, each with the numbers of arguments it takes: the public
  /// methods of <c>java.util.Properties</c>, <c>Hashtable</c> and <c>Map</c> of JDK 27 and the extensions of
  /// <c>kotlin.collections</c> 2.4.21 on a map (#4032).
  /// </summary>
  private static readonly Dictionary<string, (int Least, int Most)> _lackingPropertiesFunctions = Counts(
    "all:1 any:0-1 asIterable:0 asSequence:0 clear:0 clone:0 compute:2 computeIfAbsent:2 computeIfPresent:2 contains:1 containsValue:1 count:0-1 " +
    "elements:0 entrySet:0 equals:1 filter:1 filterKeys:1 filterNot:1 filterNotTo:2 filterTo:2 filterValues:1 firstNotNullOf:1 " +
    "firstNotNullOfOrNull:1 flatMap:1 flatMapTo:2 forEach:1 get:1 getOrDefault:2 getOrElse:2 getOrPut:2 getValue:1 ifEmpty:1 isNotEmpty:0 " +
    "isNullOrEmpty:0 iterator:0 keySet:0 keys:0 list:1 loadFromXML:1 map:1 mapKeys:1 mapKeysTo:2 mapNotNull:1 mapNotNullTo:2 mapTo:2 " +
    "mapValues:1 mapValuesTo:2 maxBy:1 maxByOrNull:1 maxOf:1 maxOfOrNull:1 maxOfWith:2 maxOfWithOrNull:2 maxWith:1 maxWithOrNull:1 merge:3 " +
    "minBy:1 minByOrNull:1 minOf:1 minOfOrNull:1 minOfWith:2 minOfWithOrNull:2 minWith:1 minWithOrNull:1 minus:1 minusAssign:1 none:0-1 " +
    "onEach:1 onEachIndexed:1 orEmpty:0 plus:1 plusAssign:1 propertyNames:0 put:2 putAll:1 putIfAbsent:2 remove:2 replace:2-3 replaceAll:1 " +
    "save:2 set:2 store:2 storeToXML:2-3 toList:0 toMap:0-1 toMutableMap:0 toSortedMap:0-1 toString:0 values:0 withDefault:1"
  );

  /// <summary>The properties of a <c>Properties</c> the subset lacks: those of a Kotlin map.</summary>
  private static readonly HashSet<string> _lackingPropertiesProperties = new(System.StringComparer.Ordinal) { "keys", "values", "entries" };

  /// <summary>Whether a receiver is a <c>Properties</c>: of the kind of a file, its local of the type of the properties.</summary>
  private bool IsPropertiesReceiver(Builder builder) => builder.Kind == IrTypeKind.Object && builder.Collection is { } held && this.IsJavaProperties(held.Type);

  /// <summary>Whether a receiver is a <c>ByteBuffer</c>: of the kind of a file, its local of the type of the buffers.</summary>
  private bool IsBufferReceiver(Builder builder) => builder.Kind == IrTypeKind.Object && builder.Collection is { } held && this.IsByteBuffer(held.Type);

  /// <summary>Whether a receiver is a <c>java.io.File</c>.</summary>
  private bool IsFileReceiver(Builder builder) => builder.Kind == IrTypeKind.Object && !this.IsPropertiesReceiver(builder) && !this.IsBufferReceiver(builder);

  /// <summary>The functions of a <c>ByteBuffer</c> an unqualified call in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names (#4409).</summary>
  private static readonly HashSet<string> _bufferReceiverMembers = new(System.StringComparer.Ordinal) {
    "order", "position", "limit", "capacity", "remaining", "hasRemaining", "rewind", "clear", "flip", "array", "arrayOffset", "hasArray", "isDirect", "toString", "hashCode",
    "duplicate", "asShortBuffer", "asIntBuffer", "asLongBuffer", "asFloatBuffer", "asDoubleBuffer", "get", "getShort", "getInt", "getLong", "getFloat", "getDouble",
    "put", "putShort", "putInt", "putLong", "putFloat", "putDouble"
  };

  /// <summary>The properties of a <c>ByteBuffer</c> an unqualified name in the lambda names: those Kotlin makes of its getters.</summary>
  private static readonly HashSet<string> _bufferReceiverProperties = new(System.StringComparer.Ordinal) { "isDirect", "short", "int", "long", "float", "double" };

  /// <summary>
  /// The functions of a <c>ByteBuffer</c> the subset lacks, each with the numbers of arguments it takes: the public methods of
  /// <c>java.nio.ByteBuffer</c> and <c>java.nio.Buffer</c> of JDK 27; <c>kotlin-stdlib</c> 2.4.21 has no extension on either.
  /// </summary>
  private static readonly Dictionary<string, (int Least, int Most)> _lackingBufferFunctions = Counts(
    "alignedSlice:1 alignmentOffset:2 asCharBuffer:0 asReadOnlyBuffer:0 compact:0 compareTo:1 equals:1 getChar:0-1 isReadOnly:0 mark:0 mismatch:1 putChar:1-2 reset:0 slice:0-2"
  );

  /// <summary>The properties of a <c>ByteBuffer</c> the subset lacks.</summary>
  private static readonly HashSet<string> _lackingBufferProperties = new(System.StringComparer.Ordinal) { "char", "isReadOnly" };

  /// <summary>The properties of a file the subset lacks.</summary>
  private static readonly HashSet<string> _lackingFileProperties = new(System.StringComparer.Ordinal) {
    "canonicalPath", "canonicalFile", "totalSpace", "freeSpace", "usableSpace", "invariantSeparatorsPath"
  };

  /// <summary>The properties of a <c>StringBuilder</c> the subset lacks.</summary>
  private static readonly HashSet<string> _lackingTextProperties = new(System.StringComparer.Ordinal) { "indices", "lastIndex" };

  /// <summary>A table of functions from its text, <c>name:count</c> or <c>name:least-most</c> each.</summary>
  private static Dictionary<string, (int Least, int Most)> Counts(string table) => table.Split(' ').Select(entry => entry.Split(':', '-'))
    .ToDictionary(parts => parts[0], parts => (int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[^1], CultureInfo.InvariantCulture)), System.StringComparer.Ordinal);

  /// <summary>Whether a call names a function of a receiver that the subset lacks: one of the name that takes as many arguments.</summary>
  private bool LacksFunction(Builder builder, string name, KCall call) {
    var table = builder.Kind switch {
      IrTypeKind.Object => this.IsPropertiesReceiver(builder) ? _lackingPropertiesFunctions : this.IsBufferReceiver(builder) ? _lackingBufferFunctions : _lackingFileFunctions,
      IrTypeKind.String => _lackingTextFunctions,
      _ => null
    };
    var count = call.Arguments.Count + (call.Trailing is null ? 0 : 1);
    return table is not null && table.TryGetValue(name, out var takes) && count >= takes.Least && count <= takes.Most;
  }

  /// <summary>The properties of a <c>StringBuilder</c> an unqualified name in the lambda names.</summary>
  private static readonly HashSet<string> _textReceiverProperties = new(System.StringComparer.Ordinal) { "length" };

  /// <summary>The functions every object has: an unqualified call of one goes to the innermost receiver alone.</summary>
  private static bool OfEveryObject(string name) => name is "toString" or "hashCode";

  /// <summary>The functions of a receiver a name in its lambda may call without <c>this.</c>.</summary>
  private HashSet<string> MembersOf(Builder builder) => builder.Kind switch {
    Builder.Any => this.NamesOf(builder.Collection!).Functions,
    IrTypeKind.String => _textBuilderMembers,
    IrTypeKind.Object => this.IsPropertiesReceiver(builder) ? _propertiesReceiverMembers : this.IsBufferReceiver(builder) ? _bufferReceiverMembers : _fileReceiverMembers,
    _ => _builderMembers
  };

  /// <summary>Whether a name is a function of some receiver, which a call in a receiver's lambda may name without <c>this.</c>.</summary>
  private static bool AnyReceiverMember(string name) => _builderMembers.Contains(name) || _textBuilderMembers.Contains(name) || _fileReceiverMembers.Contains(name)
    || _propertiesReceiverMembers.Contains(name) || _bufferReceiverMembers.Contains(name);

  /// <summary>
  /// <c>with(x) { … }</c>: the lambda over <c>x</c> as its implicit receiver; <see langword="null"/> where the call is
  /// no such call or a declaration of the file named <c>with</c> takes it.
  /// </summary>
  private IrExpr? WithCall(string name, KCall call) {
    if (name != "with" || LambdaOf(call) is not { } lambda || this.Scope.FindFunction(name) is not null || this._functions.ContainsKey(name))
      return null;

    var others = call.Trailing is null ? call.Arguments.Take(call.Arguments.Count - 1).ToList() : call.Arguments.ToList();
    if (others is not [var receiver] || receiver is KNamedArgument or KSpread or KLambda)
      throw Refuse(KotlinFrontend.Function, call, "with with these arguments is outside the imported subset: it takes a receiver and a lambda");

    return this.ScopeInPlace(call) ?? this.ReceiverScope("with", receiver, lambda, call, ReferenceEquals(call, this._discarded));
  }

  /// <summary>Whether a call is <c>run</c>, <c>apply</c> or <c>with</c> by its name, whose lambda is inlined.</summary>
  private static bool IsReceiverScope(KCall call) => call.Callee is KMember { Name: "run" or "apply" } or KName { Name: "with" };

  /// <summary>
  /// <c>run</c>, <c>apply</c> or <c>with</c> as a lambda called where it stands, where Kotlin evaluates something before it in
  /// its statement (<see cref="CalledInPlace"/>); a <c>null</c> it gives stays one, and a character a character.
  /// </summary>
  private IrExpr? ScopeInPlace(KCall call) {
    var isChar = false;
    var inPlace = this.CalledInPlace(call, _ => {
      (var type, isChar) = this.Probe(() => this.Scoped(() => {
        var value = this.Expression(call, null);
        return (value.Type, this.IsChar(value));
      }));
      return type;
    });
    return inPlace is not null && isChar ? this.Char(inPlace) : inPlace;
  }

  /// <summary>
  /// Whether a lambda proves its nullable receiver to hold a value: it calls or reads a member of it, <c>this.path</c> or
  /// <c>path</c>, which kotlinc takes only where a smart cast made the receiver no <c>null</c>. Only a variable or a property
  /// is cast so; any other expression of a nullable type may be <c>null</c>. A name something else may have - the class
  /// around it, a receiver further out or in, a declaration of the lambda - proves nothing: of a <c>null</c> kotlinc takes that.
  /// </summary>
  private bool ProvesReceiver(KExpression receiver, KLambda lambda, HashSet<string> functions, HashSet<string> properties) {
    return receiver is KName or KMember { Safe: false } && Proves(lambda, true, []);

    // Whether a node calls or reads a member of the receiver, which this names where innermost; hidden are the names something in the lambda takes.
    bool Proves(KNode node, bool innermost, HashSet<string> hidden) => node switch {
      KMember { Safe: false, Receiver: KName { Name: "this" }, Name: var member } when innermost && !this.TakesNull(member) => true,
      KCall { Callee: KName { Name: var called } } when functions.Contains(called) && !hidden.Contains(called) && !this.CallsAnother(called) => true,
      KName { Name: var used } name when properties.Contains(used) && !hidden.Contains(used) && !this.NamesAnother(name) => true,
      KCall call when LambdaOf(call) is { } inner && (IsReceiverScope(call) || call.Callee is KName { Name: "buildString" } || call.Callee is KName { Name: var builder } && BuilderKind(builder) is not null)
        => KotlinAstWalker.Children(call).Where(child => !ReferenceEquals(child, inner)).Any(child => Proves(child, innermost, hidden))
          || this.InnerMembers(call) is { } members && Proves(inner, false, [.. hidden, .. members]),
      KLambda body => InTurn(body.Body, innermost, [.. hidden, .. body.Parameters.Select(parameter => parameter.Name)]),
      KBlock block => InTurn(block.Statements, innermost, [.. hidden]),
      KFor loop => Proves(loop.Range, innermost, hidden) || Proves(loop.Body, innermost, [.. hidden, loop.Variable]),
      KCatch clause => Proves(clause.Body, innermost, [.. hidden, clause.Name]),
      KFunction { Receiver: not null } or KObjectExpression or KLocalClass => false,
      KFunction function => KotlinAstWalker.Children(function).Any(child => Proves(child, innermost, [.. hidden, .. function.Parameters.Select(parameter => parameter.Name)])),
      _ => KotlinAstWalker.Children(node).Any(child => Proves(child, innermost, hidden))
    };

    // The statements of a block: a name one declares is hidden in those after it, a function's in its own body too.
    bool InTurn(IReadOnlyList<KStatement> statements, bool innermost, HashSet<string> hidden) {
      foreach (var statement in statements) {
        if (statement is KLocalFunction { Function: var function })
          hidden.Add(function.Name);

        if (Proves(statement, innermost, hidden))
          return true;

        if (statement is KVariable variable)
          hidden.Add(variable.Name);
        else if (statement is KDestructuring destructuring)
          hidden.UnionWith(destructuring.Names);
      }

      return false;
    }
  }

  /// <summary>Whether <c>this.name</c> is a call or a read a <c>null</c> takes too: a function every value has, or an extension of the file on a nullable type.</summary>
  private bool TakesNull(string name) => OfEveryObject(name) || name == "equals"
    || new[] { this._extensions, this._extensionProperties }.Any(table => table.TryGetValue(name, out var extensions) && extensions.Any(extension => extension.Receiver is { IsOptional: true }));

  /// <summary>Whether an unqualified call in a receiver's lambda may be of something but the receiver: a variable, a function of the file or of a class or an object around it, a receiver further out, or what every value has.</summary>
  private bool CallsAnother(string name) => OfEveryObject(name) || this.Scope.Find(name) is not null || this.Scope.FindFunction(name) is not null || this._functions.ContainsKey(name)
    || this._builders.Any(builder => this.MembersOf(builder).Contains(name))
    || this.Containers.Any(container => this.MethodsOf(container, name) is not null || container.Functions.ContainsKey(name) || container.Generics.ContainsKey(name)
      || container.Statics.OfType<KFunction>().Any(function => function.Name == name));

  /// <summary>Whether an unqualified name in a receiver's lambda may be of something but the receiver: a variable, a property around it, or a receiver further out.</summary>
  private bool NamesAnother(KName name) => this.Scope.Find(name.Name) is not null || this.PropertyName(name) is not null
    || this._builders.Any(builder => builder.Kind switch {
      Builder.Any => this.NamesOf(builder.Collection!).Properties,
      IrTypeKind.String => _textReceiverProperties,
      IrTypeKind.Object when this.IsFileReceiver(builder) => _fileReceiverProperties,
      IrTypeKind.Object when this.IsBufferReceiver(builder) => _bufferReceiverProperties,
      _ => _propertiesReceiverProperties
    } is var properties && properties.Contains(name.Name));

  /// <summary>
  /// The names the receiver of a builder or of <c>run</c>, <c>apply</c> or <c>with</c> in a lambda has, which it takes before
  /// one further out; <see langword="null"/> where the receiver is not a variable, a property or a new object whose type is known.
  /// </summary>
  private IEnumerable<string>? InnerMembers(KCall call) {
    if (call.Callee is KName { Name: "buildString" })
      return _textBuilderMembers.Concat(_textReceiverProperties);

    if (call.Callee is KName { Name: not "with" })
      return _builderMembers.Append("size");

    var receiver = call.Callee is KMember member ? member.Receiver : call.Arguments.FirstOrDefault();
    var type = receiver is KName name ? this.Scope.Find(name.Name)?.Local.Type ?? this.PropertyName(name)?.Type : null;
    var made = receiver is KCall { Callee: KName { Name: var constructor } } ? constructor : null;
    var held = type is { IsOptional: true, Underlying: { } value } ? value : type;
    return made is not null && this.IsStringBuilderConstructor(made) || held is not null && this.IsStringBuilder(held) ? _textBuilderMembers.Concat(_textReceiverProperties)
      : made is not null && this.IsJavaFileConstructor(made) || held is not null && this.IsJavaFile(held) ? _fileReceiverMembers.Concat(_fileReceiverProperties)
      : made is not null && this.IsJavaPropertiesConstructor(made) || held is not null && this.IsJavaProperties(held) ? _propertiesReceiverMembers.Concat(_propertiesReceiverProperties)
      : held is not null && this.IsByteBuffer(held) || receiver is KCall { Callee: KMember { Name: "allocate" or "allocateDirect" or "wrap", Receiver: KName { Name: "ByteBuffer" } } } && this.ImportsJavaNio("ByteBuffer")
        ? _bufferReceiverMembers.Concat(_bufferReceiverProperties)
      : null;
  }

  /// <summary>
  /// <c>run</c>, <c>apply</c> or <c>with</c> of <paramref name="receiver"/>: the receiver held in a local the lambda sees as
  /// <c>this</c>, the result the receiver for <c>apply</c>, else the lambda's, which an <paramref name="unread"/> call does not need.
  /// </summary>
  private IrExpr ReceiverScope(string name, KExpression receiver, KLambda lambda, KNode at, bool unread) {
    if (lambda.Parameters.Count > 0)
      throw Refuse(KotlinFrontend.Function, lambda, $"{name} with a lambda of parameters is outside the imported subset: its lambda sees its receiver as this");

    var given = this.Expression(receiver, null);
    var value = this.Value(given);
    var kind = this.ReceiverKind(value.Type);
    var held = this.NewLocal("receiver", value.Type);
    if (this.IsChar(value))
      this._charLocals.Add(held);

    if (kind == Builder.Any && !this.KnowsReceiver(held))
      throw Refuse(KotlinFrontend.Function, at, $"{name} of {this.An(value)}, whose lambda sees its receiver as this, is outside the imported subset: the members of its type are not known");

    var (functions, properties) = kind == Builder.Any ? this.NamesOf(held) : kind == IrTypeKind.String ? (_textBuilderMembers, _textReceiverProperties)
      : this.IsJavaProperties(value.Type) ? (_propertiesReceiverMembers, _propertiesReceiverProperties)
      : this.IsByteBuffer(value.Type) ? (_bufferReceiverMembers, _bufferReceiverProperties)
      : (_fileReceiverMembers, _fileReceiverProperties);
    // The receiver of ?.run holds a value: the lambda runs only where it does.
    if (given.Type.IsOptional && !(receiver is KName { Name: var tested } && tested.StartsWith(SafeName, StringComparison.Ordinal)) && !this.ProvesReceiver(receiver, lambda, functions, properties))
      throw Refuse(KotlinFrontend.Function, at, $"{name} of a receiver that may be null is outside the imported subset: test it first, or call ?.{(name == "with" ? "run" : name)}");

    this._pending.Add(new IrDeclare(held, value));
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var hidden = $"{HiddenMark}receiver{++this._hiddenNames}";
    this.Scope.Add(hidden, new Variable(held, false));
    this._builders.Add(new Builder(lambda.Label ?? name, kind, held, hidden));
    IrExpr result;
    try {
      if (name == "apply") {
        this.Inline(lambda, name, [], IrType.Void, statements);
        result = new IrLocalRef(held);
      } else {
        var type = unread ? IrType.Void : this.InferResult(lambda, [], name, nullable: true);
        var produced = this.Inline(lambda, name, [], type, statements);
        result = produced is null ? Unit : new IrLocalRef(produced);
      }
    } finally {
      this._builders.RemoveAt(this._builders.Count - 1);
    }

    this.Restore(saved, statements);
    return result;
  }

  /// <summary>A property of the innermost file among the receivers, as an unqualified name in its lambda; <see langword="null"/> for any other name.</summary>
  private IrExpr? FileReceiverProperty(KName name) {
    if (!_fileReceiverProperties.Contains(name.Name) || this.Receivers.LastOrDefault(this.IsFileReceiver) is not { } file)
      return null;

    return this.JavaFileProperty(new IrLocalRef(this.LocalOf(file)!), new KMember(new KName("this") { At = name.At }, name.Name, false) { At = name.At });
  }

  /// <summary>A property of the innermost buffer among the receivers, as an unqualified name in its lambda (#4409); <see langword="null"/> for any other name.</summary>
  private IrExpr? BufferReceiverProperty(KName name) {
    if (this.Receivers.LastOrDefault(this.IsBufferReceiver) is not { } buffer)
      return null;

    if (_lackingBufferProperties.Contains(name.Name))
      throw JavaNioMemberRefused(name, "ByteBuffer", name.Name);

    return _bufferReceiverProperties.Contains(name.Name)
      ? this.ByteBufferProperty(new IrLocalRef(this.LocalOf(buffer)!), new KMember(new KName("this") { At = name.At }, name.Name, false) { At = name.At })
      : null;
  }

  #endregion

}
