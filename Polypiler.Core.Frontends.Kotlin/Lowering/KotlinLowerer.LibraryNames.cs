using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The functions and properties the standard library gives a value of its own types, whether the subset has them or not,
/// with the least and the most arguments each takes: the names of the class files of <c>kotlin-stdlib</c> 2.4.21 in the
/// packages every file imports, and the members of the built-in classes. In the body of an extension such a name is the
/// receiver's before it is one of the class or the file around it, so one the subset lacks is refused there and not
/// taken for theirs (#4301).
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The functions of every value.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _anyFunctions = Counts(
    "also:1 apply:1 equals:1 hashCode:0 let:1 run:1 runCatching:1 takeIf:1 takeUnless:1 toString:0"
  );

  /// <summary>The functions of a string.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _textFunctions = Counts(
    "all:1 any:0-1 asIterable:0 asSequence:0 associate:1 associateBy:1-2 associateByTo:2-3 associateTo:2 associateWith:1 associateWithTo:2 " +
    "byteInputStream:0-1 capitalize:0-1 chunked:1-2 chunkedSequence:1-2 codePointAt:1 codePointBefore:1 codePointCount:2 coerceAtLeast:1 " +
    "coerceAtMost:1 coerceIn:1-2 commonPrefixWith:0-2 commonSuffixWith:0-2 compareTo:0-2 contains:0-2 contentEquals:1-2 count:0-1 " +
    "decapitalize:0-1 drop:1 dropLast:1 dropLastWhile:1 dropWhile:1 elementAtOrNull:1 encodeToByteArray:0-3 endsWith:0-2 equals:0-2 filter:1 " +
    "filterIndexed:1 filterIndexedTo:2 filterNot:1 filterNotTo:2 filterTo:2 find:1 findAnyOf:0-4 findLast:1 findLastAnyOf:0-3 first:0-1 " +
    "firstNotNullOf:1 firstNotNullOfOrNull:1 firstOrNull:0-1 flatMap:1 flatMapIndexed:1 flatMapIndexedTo:2 flatMapTo:2 fold:2 foldIndexed:2 " +
    "foldRight:2 foldRightIndexed:2 forEach:1 forEachIndexed:1 format:1-2 get:1 getOrElse:2 getOrNull:1 groupBy:1-2 groupByTo:2-3 groupingBy:1 " +
    "hasSurrogatePairAt:1 hexToByte:0-3 hexToByteArray:0-3 hexToInt:0-3 hexToLong:0-3 hexToShort:0-3 hexToUByte:0-1 hexToUByteArray:0-1 " +
    "hexToUInt:0-1 hexToULong:0-1 hexToUShort:0-1 ifBlank:1 ifEmpty:1 indexOf:0-5 indexOfAny:0-3 indexOfFirst:1 indexOfLast:1 intern:0 isBlank:0 " +
    "isEmpty:0 isNotBlank:0 isNotEmpty:0 isNullOrBlank:0 isNullOrEmpty:0 iterator:0 last:0-1 lastIndexOf:0-3 lastIndexOfAny:0-3 lastOrNull:0-1 " +
    "lineSequence:0 lines:0 lowercase:0-1 map:1 mapIndexed:1 mapIndexedNotNull:1 mapIndexedNotNullTo:2 mapIndexedTo:2 mapNotNull:1 mapNotNullTo:2 " +
    "mapTo:2 matches:1 max:0 maxBy:1 maxByOrNull:1 maxOf:1 maxOfOrNull:1 maxOfWith:2 maxOfWithOrNull:2 maxOrNull:0 maxWith:1 maxWithOrNull:1 " +
    "min:0 minBy:1 minByOrNull:1 minOf:1 minOfOrNull:1 minOfWith:2 minOfWithOrNull:2 minOrNull:0 minWith:1 minWithOrNull:1 nativeIndexOf:2 " +
    "nativeLastIndexOf:2 none:0-1 offsetByCodePoints:2 onEach:1 onEachIndexed:1 orEmpty:0 padEnd:0-2 padStart:0-2 partition:1 plus:1 " +
    "prependIndent:0-1 random:0-1 randomOrNull:0-1 rangeUntil:1 rangesDelimitedBy:0-4 reader:0 reduce:1 reduceIndexed:1 reduceIndexedOrNull:1 " +
    "reduceOrNull:1 reduceRight:1 reduceRightIndexed:1 reduceRightIndexedOrNull:1 reduceRightOrNull:1 regionMatches:0-5 removePrefix:1 " +
    "removeRange:1-2 removeSuffix:1 removeSurrounding:1-2 repeat:1 replace:0-3 replaceAfter:0-3 replaceAfterLast:0-3 replaceBefore:0-3 " +
    "replaceBeforeLast:0-3 replaceFirst:0-3 replaceFirstChar:1 replaceIndent:0-1 replaceIndentByMargin:0-2 replaceRange:2-3 reversed:0 " +
    "runningFold:2 runningFoldIndexed:2 runningReduce:1 runningReduceIndexed:1 scan:2 scanIndexed:2 single:0-1 singleOrNull:0-1 slice:1 split:0-3 " +
    "splitToSequence:0-3 startsWith:0-3 subSequence:1-2 substring:0-2 substringAfter:0-2 substringAfterLast:0-2 substringBefore:0-2 " +
    "substringBeforeLast:0-2 sumBy:1 sumByDouble:1 sumOf:1 take:1 takeLast:1 takeLastWhile:1 takeWhile:1 toBigDecimal:0-1 toBigDecimalOrNull:0-1 " +
    "toBigInteger:0-1 toBigIntegerOrNull:0-1 toBoolean:0 toBooleanStrict:0 toBooleanStrictOrNull:0 toByte:0-1 toByteArray:0-1 toByteOrNull:1 " +
    "toCharArray:0-4 toCollection:1 toDouble:0 toDoubleOrNull:0 toFloat:0 toFloatOrNull:0 toHashSet:0 toInt:0-1 toIntOrNull:0-1 toList:0 " +
    "toLong:0-1 toLongOrNull:0-1 toLowerCase:0-1 toMutableList:0 toPattern:0-1 toRegex:1 toSet:0 toShort:0-1 toShortOrNull:0-1 toSortedSet:0 " +
    "toUByte:0-1 toUByteOrNull:0-1 toUInt:0-1 toUIntOrNull:0-1 toULong:0-1 toULongOrNull:0-1 toUShort:0-1 toUShortOrNull:0-1 toUpperCase:0-1 " +
    "trim:0-1 trimEnd:0-1 trimIndent:0 trimStart:0-1 uppercase:0-1 windowed:0-4 windowedSequence:0-4 withIndex:0 zip:1-2 zipWithNext:0-1"
  );

  /// <summary>The functions of a number.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _numberFunctions = Counts(
    "and:1 coerceAtLeast:1 coerceAtMost:1 coerceIn:1-2 compareTo:1 countLeadingZeroBits:0 countOneBits:0 countTrailingZeroBits:0 dec:0 " +
    "digitToChar:0-1 div:1 downTo:1 floorDiv:1 inc:0 inv:0 isFinite:0 isInfinite:0 isNaN:0 minus:1 mod:1 or:1 plus:1 rangeTo:1 rangeUntil:1 rem:1 " +
    "rotateLeft:1 rotateRight:1 shl:1 shr:1 takeHighestOneBit:0 takeLowestOneBit:0 times:1 toBigDecimal:0-1 toBigInteger:0 toBits:0 toByte:0 " +
    "toChar:0 toDouble:0 toFloat:0 toHexString:0-1 toInt:0 toLong:0 toRawBits:0 toShort:0 toString:1 toUByte:0 toUInt:0 toULong:0 toUShort:0 " +
    "unaryMinus:0 unaryPlus:0 until:1 ushr:1 xor:1"
  );

  /// <summary>The functions of a character.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _characterFunctions = Counts(
    "coerceAtLeast:1 coerceAtMost:1 coerceIn:1-2 compareTo:1 dec:0 digitToInt:1 digitToIntOrNull:0-1 downTo:1 equals:0-2 inc:0 isDefined:0 " +
    "isDigit:0 isHighSurrogate:0 isISOControl:0 isIdentifierIgnorable:0 isJavaIdentifierPart:0 isJavaIdentifierStart:0 isLetter:0 " +
    "isLetterOrDigit:0 isLowSurrogate:0 isLowerCase:0 isSurrogate:0 isTitleCase:0 isUpperCase:0 isWhitespace:0 lowercase:0-1 lowercaseChar:0 " +
    "minus:1 plus:1 rangeTo:1 rangeUntil:1 titlecase:0-1 titlecaseChar:0 toByte:0 toChar:0 toDouble:0 toFloat:0 toInt:0 toLong:0 toLowerCase:0 " +
    "toShort:0 toTitleCase:0 toUpperCase:0 until:1 uppercase:0-1 uppercaseChar:0"
  );

  /// <summary>The functions of a Boolean.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _truthFunctions = Counts(
    "and:1 compareTo:1 not:0 or:1 xor:1"
  );

  /// <summary>The functions of an array.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _arrayFunctions = Counts(
    "all:1 allDistinct:0 allDistinctBy:1 allEqual:0 allEqualBy:1 any:0-1 asIterable:0 asList:0 asSequence:0 asUIntArray:0 associate:1 " +
    "associateBy:1-2 associateByTo:2-3 associateTo:2 associateWith:1 associateWithTo:2 average:0 binarySearch:0-4 component1:0 component2:0 " +
    "component3:0 component4:0 component5:0 contains:1 contentDeepEquals:1 contentDeepHashCode:0 contentDeepToString:0 contentEquals:1 " +
    "contentHashCode:0 contentToString:0 copyInto:0-4 copyOf:0-2 copyOfRange:2 count:0-1 distinct:0 distinctBy:1 drop:1 dropLast:1 " +
    "dropLastWhile:1 dropWhile:1 elementAt:1 elementAtOrElse:2 elementAtOrNull:1 fill:0-3 filter:1 filterIndexed:1 filterIndexedTo:2 " +
    "filterIsInstance:0-1 filterIsInstanceTo:1-2 filterNot:1 filterNotNull:0 filterNotNullTo:1 filterNotTo:2 filterTo:2 find:1 findLast:1 " +
    "first:0-1 firstNotNullOf:1 firstNotNullOfOrNull:1 firstOrNull:0-1 flatMap:1 flatMapIndexed:1 flatMapIndexedTo:2 flatMapTo:2 fold:2 " +
    "foldIndexed:2 foldRight:2 foldRightIndexed:2 forEach:1 forEachIndexed:1 get:1 getOrElse:2 getOrNull:1 groupBy:1-2 groupByTo:2-3 groupingBy:1 " +
    "ifEmpty:1 indexOf:1 indexOfFirst:1 indexOfLast:1 indices:0 intersect:1 isEmpty:0 isNotEmpty:0 isNullOrEmpty:0 isSorted:0 isSortedBy:1 " +
    "isSortedByDescending:1 isSortedDescending:0 isSortedWith:1 iterator:0 joinTo:0-7 joinToString:0-6 last:0-1 lastIndex:0 lastIndexOf:1 " +
    "lastOrNull:0-1 map:1 mapIndexed:1 mapIndexedNotNull:1 mapIndexedNotNullTo:2 mapIndexedTo:2 mapNotNull:1 mapNotNullTo:2 mapTo:2 max:0 maxBy:1 " +
    "maxByOrNull:1 maxOf:1 maxOfOrNull:1 maxOfWith:2 maxOfWithOrNull:2 maxOrNull:0 maxWith:1 maxWithOrNull:1 min:0 minBy:1 minByOrNull:1 minOf:1 " +
    "minOfOrNull:1 minOfWith:2 minOfWithOrNull:2 minOrNull:0 minWith:1 minWithOrNull:1 none:0-1 onEach:1 onEachIndexed:1 partition:1 plus:1 " +
    "plusElement:1 random:0-1 randomOrNull:0-1 reduce:1 reduceIndexed:1 reduceIndexedOrNull:1 reduceOrNull:1 reduceRight:1 reduceRightIndexed:1 " +
    "reduceRightIndexedOrNull:1 reduceRightOrNull:1 requireNoNulls:0 reverse:0-2 reversed:0 reversedArray:0 runningFold:2 runningFoldIndexed:2 " +
    "runningReduce:1 runningReduceIndexed:1 scan:2 scanIndexed:2 set:2 shuffle:0-1 single:0-1 singleOrNull:0-1 slice:1 sliceArray:1 sort:0-2 " +
    "sortBy:1 sortByDescending:1 sortDescending:0-2 sortWith:0-3 sorted:0 sortedArray:0 sortedArrayDescending:0 sortedArrayWith:1 sortedBy:1 " +
    "sortedByDescending:1 sortedDescending:0 sortedWith:1 subtract:1 sum:0 sumBy:1 sumByDouble:1 sumOf:1 take:1 takeLast:1 takeLastWhile:1 " +
    "takeWhile:1 toBooleanArray:0 toByteArray:0 toCharArray:0 toCollection:1 toDoubleArray:0 toFloatArray:0 toHashSet:0 toIntArray:0 toList:0 " +
    "toLongArray:0 toMap:0-1 toMutableList:0 toMutableSet:0 toSet:0 toShortArray:0 toSortedSet:0-1 toString:1 toTypedArray:0 toUByteArray:0 " +
    "toUIntArray:0 toULongArray:0 toUShortArray:0 union:1 unzip:0 withIndex:0 zip:1-2"
  );

  /// <summary>The functions of a list or a set.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _collectionFunctions = Counts(
    "add:1-2 addAll:1-2 all:1 allDistinct:0 allDistinctBy:1 allEqual:0 allEqualBy:1 any:0-1 asIterable:0 asReversed:0 asSequence:0 associate:1 " +
    "associateBy:1-2 associateByTo:2-3 associateTo:2 associateWith:1 associateWithTo:2 average:0 binarySearch:0-4 binarySearchBy:0-4 chunked:1-2 " +
    "clear:0 component2:0 component3:0 component4:0 component5:0 contains:1 containsAll:1 count:0-1 distinct:0 distinctBy:1 drop:1 dropLast:1 " +
    "dropLastWhile:1 dropWhile:1 elementAt:1 elementAtOrElse:2 elementAtOrNull:1 fill:1 filter:1 filterIndexed:1 filterIndexedTo:2 " +
    "filterIsInstance:0 filterIsInstanceTo:1-2 filterNot:1 filterNotNull:0 filterNotNullTo:1 filterNotTo:2 filterTo:2 find:1 findLast:1 first:0-1 " +
    "firstNotNullOf:1 firstNotNullOfOrNull:1 firstOrNull:0-1 flatMap:1 flatMapIndexed:1 flatMapIndexedTo:2 flatMapTo:2 flatten:0 fold:2 " +
    "foldIndexed:2 foldRight:2 foldRightIndexed:2 forEach:1 forEachIndexed:1 get:1 getOrElse:2 getOrNull:1 groupBy:1-2 groupByTo:2-3 groupingBy:1 " +
    "ifEmpty:1 indexOf:1 indexOfFirst:1 indexOfLast:1 intersect:1 isEmpty:0 isNotEmpty:0 isNullOrEmpty:0 isSorted:0 isSortedBy:1 " +
    "isSortedByDescending:1 isSortedDescending:0 isSortedWith:1 iterator:0 joinTo:0-7 joinToString:0-6 last:0-1 lastIndexOf:1 lastOrNull:0-1 " +
    "listIterator:0-1 map:1 mapIndexed:1 mapIndexedNotNull:1 mapIndexedNotNullTo:2 mapIndexedTo:2 mapNotNull:1 mapNotNullTo:2 mapTo:2 max:0 " +
    "maxBy:1 maxByOrNull:1 maxOf:1 maxOfOrNull:1 maxOfWith:2 maxOfWithOrNull:2 maxOrNull:0 maxWith:1 maxWithOrNull:1 min:0 minBy:1 minByOrNull:1 " +
    "minOf:1 minOfOrNull:1 minOfWith:2 minOfWithOrNull:2 minOrNull:0 minWith:1 minWithOrNull:1 minus:1 minusAssign:1 minusElement:1 none:0-1 " +
    "normalize:0 onEach:1 onEachIndexed:1 orEmpty:0 partition:1 plus:1 plusAssign:1 plusElement:1 random:0-1 randomOrNull:0-1 reduce:1 " +
    "reduceIndexed:1 reduceIndexedOrNull:1 reduceOrNull:1 reduceRight:1 reduceRightIndexed:1 reduceRightIndexedOrNull:1 reduceRightOrNull:1 " +
    "reindent:3 remove:1 removeAll:1 removeAt:1 removeFirst:0 removeFirstOrNull:0 removeLast:0 removeLastOrNull:0 requireNoNulls:0 retainAll:1 " +
    "reverse:0 reversed:0 runningFold:2 runningFoldIndexed:2 runningReduce:1 runningReduceIndexed:1 scan:2 scanIndexed:2 set:2 shuffle:0-1 " +
    "shuffled:0-1 single:0-1 singleOrNull:0-1 slice:1 sort:0-1 sortBy:1 sortByDescending:1 sortDescending:0 sortWith:1 sorted:0 sortedBy:1 " +
    "sortedByDescending:1 sortedDescending:0 sortedWith:1 subList:2 subtract:1 sum:0 sumBy:1 sumByDouble:1 sumOf:1 take:1 takeLast:1 " +
    "takeLastWhile:1 takeWhile:1 toBooleanArray:0 toByteArray:0 toCharArray:0 toCollection:1 toDoubleArray:0 toFloatArray:0 toHashSet:0 " +
    "toIntArray:0 toList:0 toLongArray:0 toMap:0-1 toMutableList:0 toMutableSet:0 toSet:0 toShortArray:0 toSortedSet:0-1 toTypedArray:0 " +
    "toUIntArray:0 toULongArray:0 toUShortArray:0 union:1 unzip:0 windowed:0-4 withIndex:0 zip:1-2 zipWithNext:0-1"
  );

  /// <summary>The functions of a map.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _mapFunctions = Counts(
    "all:1 any:0-1 asIterable:0 asSequence:0 clear:0 contains:1 containsKey:1 containsValue:1 count:0-1 filter:1 filterKeys:1 filterNot:1 " +
    "filterNotTo:2 filterTo:2 filterValues:1 firstNotNullOfOrNull:1 flatMap:1 flatMapTo:2 forEach:1 get:1 getOrDefault:2 getOrElse:2 " +
    "getOrElseIfMissing:2 getOrElseIfNull:2 getOrPut:2 getOrPutIfMissing:2 getOrPutIfNull:2 getValue:1-2 ifEmpty:1 isEmpty:0 isNotEmpty:0 " +
    "isNullOrEmpty:0 iterator:0 map:1 mapKeys:1 mapKeysTo:2 mapNotNull:1 mapNotNullTo:2 mapTo:2 mapValues:1 mapValuesTo:2 maxBy:1 maxByOrNull:1 " +
    "maxOf:1 maxOfOrNull:1 maxOfWith:2 maxOfWithOrNull:2 maxWith:1 maxWithOrNull:1 minBy:1 minByOrNull:1 minOf:1 minOfOrNull:1 minOfWith:2 " +
    "minOfWithOrNull:2 minWith:1 minWithOrNull:1 minus:1 minusAssign:1 none:0-1 onEach:1 onEachIndexed:1 orEmpty:0 plus:1 plusAssign:1 put:2 " +
    "putAll:1 putIfAbsent:2 remove:1-2 set:2 setValue:3 toList:0 toMap:0-1 toMutableMap:0 toProperties:0 toSortedMap:0-1 withDefault:1"
  );

  /// <summary>The functions and the properties the library gives a value of a type beside those of every value; <see langword="null"/> for a type of the module.</summary>
  private (Dictionary<string, (int Least, int Most)> Functions, string[] Properties)? LibraryNames(IrLocal receiver) => (receiver.Type.IsOptional ? receiver.Type.Underlying! : receiver.Type) switch {
    { IsString: true } => (_textFunctions, ["length", "indices", "lastIndex"]),
    { IsArray: true } => (_arrayFunctions, ["size", "indices", "lastIndex"]),
    { Kind: IrTypeKind.Map } => (_mapFunctions, ["size", "keys", "values", "entries"]),
    { IsCollection: true } => (_collectionFunctions, ["size", "indices", "lastIndex"]),
    { Kind: IrTypeKind.Bool } => (_truthFunctions, []),
    { IsNumeric: true } => this.IsChar(new IrLocalRef(receiver)) ? (_characterFunctions, ["code", "category", "directionality"]) : (_numberFunctions, []),
    // The classes of the JDK whose lacking members are known: those the subset has are looked up before (#4410).
    var type when this.IsStringBuilder(type) => (_lackingTextFunctions, [.. _lackingTextProperties]),
    var type when this.IsJavaFile(type) => (_lackingFileFunctions, [.. _lackingFileProperties]),
    var type when this.IsJavaProperties(type) => (_lackingPropertiesFunctions, [.. _lackingPropertiesProperties]),
    _ => null
  };

  /// <summary>
  /// Whether a name the receiver of a lambda does not have may be one of the class around (#4410): only where everything Kotlin gives
  /// the receiver is known, so that a member the subset lacks is refused and not taken for the class's. It is of a class of the
  /// program and of a type with names of its own here; a 16-bit receiver may be a <c>Char</c> or a <c>UShort</c>, which its type does not tell.
  /// </summary>
  private bool KnowsMembers(IrLocal receiver)
    => receiver.Type.Kind != IrTypeKind.U16 && (this.ContainerOf(receiver.Type) is { } container && !this._libraryClasses.Contains(container) || this.LibraryNames(receiver) is not null);

}
