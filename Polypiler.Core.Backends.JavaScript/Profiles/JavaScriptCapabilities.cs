using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.JavaScript;

/// <summary>
/// One thing the emitter can write: a piece of syntax, a global, a function of the library or a
/// method, with the edition of ECMA-262 that introduced it and what the emitter writes below that.
/// </summary>
/// <param name="Name">
/// The thing as the code spells it: a keyword (<c>let</c>), a global (<c>BigInt</c>), a member of a
/// global (<c>Math.imul</c>), or a method of an object of the library with a leading dot (<c>.fill</c>).
/// </param>
/// <param name="Since">The edition of ECMA-262 that has it first: 5, 2015, 2016 and so on.</param>
/// <param name="Replacement">
/// What the emitter writes for it in a profile that lacks it, or <see langword="null"/> when there
/// is nothing: then a module that needs it cannot be expressed in such a profile.
/// </param>
/// <param name="TypedArray">
/// Whether it belongs to the typed arrays, which engines had before ECMAScript 2015 standardized
/// them: a profile below that level has it when it says it has typed arrays.
/// </param>
/// <param name="Emitted">Whether the emitter ever writes it. What it never writes is listed so that a check can prove it.</param>
/// <param name="Node">Whether it belongs to node's process (ADR 0010), which a profile has only on <see cref="JavaScriptHost.Node"/>.</param>
public sealed record JavaScriptCapability(string Name, int Since, string? Replacement = null, bool TypedArray = false, bool Emitted = true, bool Node = false);

/// <summary>
/// The table every decision of the emitter is taken from: what each language level has, and what
/// stands in for it where it is missing. Another operation is another entry.
/// </summary>
public sealed class JavaScriptCapabilities {

  private const string Halves = "{ hi, lo }";
  private const string PlainArray = "Array";
  private const string Portable = "the portable implementation";

  private readonly Dictionary<string, JavaScriptCapability> _byName;

  /// <summary>Makes a table.</summary>
  /// <param name="entries">The entries; a name stands in at most one of them.</param>
  /// <exception cref="ArgumentException">A name is listed twice.</exception>
  public JavaScriptCapabilities(IEnumerable<JavaScriptCapability> entries) {
    this.Entries = [.. entries];
    this._byName = [];
    foreach (var entry in this.Entries)
      if (!this._byName.TryAdd(entry.Name, entry))
        throw new ArgumentException($"The capability '{entry.Name}' is listed twice.", nameof(entries));
  }

  /// <summary>What ECMA-262 5.1, 2015, 2017, 2020 and 2022 have of the things the emitter writes.</summary>
  public static JavaScriptCapabilities Standard { get; } = new([
    // The host (ADR 0010): node's process, which a browser has not.
    new("process", 5, Node: true),
    new("process.getBuiltinModule", 5, Node: true),
    // The secure random bytes of node's crypto module (#2687).
    new(".randomBytes", 5, Node: true),

    // The clock (#2068): a sleep blocks with Atomics.wait where the thread may, else waits busily.
    new("Atomics.wait", 2017, "a busy wait on Date.now"),

    // A volatile access (#2051): Atomics.load and Atomics.store on an integer typed array are never merged or hoisted
    // (ECMA-262 §25.4); a profile without them refuses the access by name.
    new("Atomics.load", 2017),
    new("Atomics.store", 2017),

    // Syntax.
    new("var", 5),
    new("function", 5),
    new("\"use strict\"", 5),
    new("let", 2015, "var"),
    new("const", 2015, "var"),
    new("export", 2015, "exports"),
    new("=>", 2015, "function"),
    new("let per-iteration binding", 2015, "environment object"),
    new("**", 2016, "Math.pow", Emitted: false),
    new("numeric separators", 2021, "digits", Emitted: false),
    new("| 0", 5),
    new(">>> 0", 5),
    new("object literal", 5),
    new("shorthand property", 2015, "key: key"),
    new("class", 2015, "function"),
    new("class accessor", 2015, "Object.defineProperty"),
    new("class fields", 2022, "constructor assignments"),
    new("#private", 2022, "_name"),
    new("static fields", 2022, "assignment after the class"),
    new("Object", 5),
    new("Object.defineProperty", 5),
    new("extends", 2015, "Object.create chain"),
    new("super", 2015, "Base.prototype.m.call(this, …)"),
    new("Object.create", 5),
    new("instanceof", 5),
    new(".call", 5),
    new("TypeError", 5),
    // Optional values (#1322): below its level each is a conditional on a test with == null, never ||.
    new("??", 2020, "!= null ?"),
    new("?.", 2020, "== null ?"),
    new("??=", 2021, "!= null ?"),

    // Globals and the functions of Math.
    new("NaN", 5),
    new("Infinity", 5),
    new("RangeError", 5),
    new("Error", 5),
    // The prototypes of the native errors the generated error classes of ECMAScript 5 chain to (#1323).
    new("Error.prototype", 5),
    new("RangeError.prototype", 5),
    new("TypeError.prototype", 5),
    // Exceptions (#1323).
    new("optional catch binding", 2019, "catch (e)"),
    new("Error cause", 2022, ".cause ="),
    new("Math", 5),
    new("Math.abs", 5),
    new("Math.min", 5),
    new("Math.max", 5),
    new("Math.sqrt", 5),
    new("Math.floor", 5),
    new("Math.ceil", 5),
    new("Math.round", 5),
    // The random number of the host operation (#2574), the language's own since its first edition.
    new("Math.random", 5),
    new("Math.imul", 2015, "$imul"),
    new("Math.clz32", 2015, "LeadingZeroCount32"),
    new("Math.fround", 2015, "$fround"),
    new("Math.trunc", 2015, "Truncate"),
    new("Math.sign", 2015, "Sign32"),
    // The functions of Math that compute a floating-point operation with an ulp(n) contract. Below the
    // level that has one, or where its error is not admitted, the operation is its portable
    // implementation, which legalization puts in before the module is written.
    new("Math.sin", 5), new("Math.cos", 5), new("Math.tan", 5), new("Math.atan2", 5), new("Math.exp", 5), new("Math.log", 5), new("Math.pow", 5),
    new("Math.log2", 2015, Portable), new("Math.log10", 2015, Portable), new("Math.sinh", 2015, Portable), new("Math.cosh", 2015, Portable),
    new("Math.tanh", 2015, Portable), new("Math.cbrt", 2015, Portable), new("Math.hypot", 2015, Portable),
    // Without a measurement of V8's function ADR 0005 admits none of these: never written today.
    new("Math.asin", 5, Emitted: false), new("Math.acos", 5, Emitted: false), new("Math.atan", 5, Emitted: false),
    new("Math.asinh", 2015, Portable, Emitted: false), new("Math.acosh", 2015, Portable, Emitted: false), new("Math.atanh", 2015, Portable, Emitted: false),
    new("Math.expm1", 2015, Portable, Emitted: false), new("Math.log1p", 2015, Portable, Emitted: false),
    new("Number", 5),
    new("Number.isNaN", 2015, "!==", Emitted: false),
    new("globalThis", 2020, "this", Emitted: false),

    // Typed arrays, which an engine of ECMAScript 5 may or may not have.
    new("Int8Array", 2015, PlainArray, TypedArray: true),
    new("Uint8Array", 2015, PlainArray, TypedArray: true),
    new("Int16Array", 2015, PlainArray, TypedArray: true),
    new("Uint16Array", 2015, PlainArray, TypedArray: true),
    new("Int32Array", 2015, PlainArray, TypedArray: true),
    new("Uint32Array", 2015, PlainArray, TypedArray: true),
    new("Float32Array", 2015, PlainArray, TypedArray: true),
    new("Float64Array", 2015, PlainArray, TypedArray: true),
    new("ArrayBuffer", 2015, "$bits64", TypedArray: true),
    new("DataView", 2015, "$bits64", TypedArray: true),
    new(".set", 2015, "$copya", TypedArray: true),
    new(".subarray", 2015, "$copya", TypedArray: true),
    new(".setFloat64", 2015, "$bits64", TypedArray: true),
    new(".getFloat64", 2015, "$float64", TypedArray: true),
    new(".setFloat32", 2015, "$bits32", TypedArray: true),
    new(".getFloat32", 2015, "$float32", TypedArray: true),
    new(".setInt32", 2015, "$float32", TypedArray: true),
    new(".getInt32", 2015, "$bits32", TypedArray: true),
    new(".setUint32", 2015, "$float64", TypedArray: true),
    new(".getUint32", 2015, "$bits64", TypedArray: true),
    new(".fill", 2015, "$fill"),

    // 64-bit integers.
    new("BigInt", 2020, Halves),
    new("BigInt.asIntN", 2020, Halves),
    new("BigInt.asUintN", 2020, Halves),
    new("BigInt64Array", 2020, PlainArray),
    new("BigUint64Array", 2020, PlainArray),
    new(".getBigInt64", 2020, ".getUint32"),
    new(".setBigInt64", 2020, ".setUint32"),

    // The views of #1325: a subarray of a typed array, checked by $slice first, or an object { a, o, n } over a plain array.
    new("subarray as a view", 2015, "$vobj", TypedArray: true),
    new(".getInt16", 2015, "$vat", TypedArray: true),
    new(".getUint16", 2015, "$vat", TypedArray: true),
    new(".setInt16", 2015, "$vat", TypedArray: true),
    new(".setUint16", 2015, "$vat", TypedArray: true),
    new(".getBigUint64", 2020, "$load64"),
    new(".setBigUint64", 2020, "$store64"),

    // Strings (#1314): ECMAScript 5 has what is searched and cut by code unit; what came later has a helper below its level.
    new("String", 5),
    new("String.fromCharCode", 5),
    new(".charCodeAt", 5),
    new(".charAt", 5),
    new(".indexOf", 5),
    new(".lastIndexOf", 5),
    new(".substring", 5),
    new(".substr", 5),
    new(".split", 5),
    new(".join", 5),
    new(".replace", 5),
    new(".trim", 5),
    new(".startsWith", 2015, "StringStartsWith"),
    new(".endsWith", 2015, "StringEndsWith"),
    new(".includes", 2015, ".indexOf"),
    new(".repeat", 2015, "StringRepeat", Emitted: false),
    new(".codePointAt", 2015, "StringCodePointAt", Emitted: false),
    new(".padStart", 2017, "StringPad"),
    new(".padEnd", 2017, "StringPad"),
    new(".trimStart", 2019, "StringTrimEcma"),
    new(".trimEnd", 2019, "StringTrimEcma"),
    new(".replaceAll", 2021, ".split"),
    // The lists of #1328, which are arrays.
    new("Array", 5),
    new("Array.prototype", 5),
    new("Array.isArray", 5),
    new(".slice", 5),
    new(".map", 5),
    new(".push", 5),
    new(".pop", 5),
    new(".splice", 5),
    new(".includes of an array", 2016, "$lincludes"),
    // The maps and sets of #1328: Map and Set, or the slots of $Keyed, which share these methods.
    new("Map", 2015, "$Keyed"),
    new("Set", 2015, "$Keyed"),
    new(".get", 5),
    new(".has", 5),
    new(".delete", 5),
    new(".clear", 5),
    new(".add", 5),
    new(".entries", 2015, "$Keyed"),
    new(".keys", 2015, "$Keyed"),
    new(".values", 2015, "$Keyed"),
    new(".next", 2015, "$Keyed"),

    // Numbers to text and back (#1315): ECMAScript 5 has every rule of ECMA-262; the rules of .NET are helpers.
    new(".toString", 5),
    new(".toFixed", 5),
    new(".toPrecision", 5),
    new(".toUpperCase", 5),
    new("parseFloat", 5),
    new("parseInt", 5),

    // Enums (#1318): a frozen object of named numbers (Object itself is listed with the classes), ECMA-262 5.1 §15.2.3.9.
    new("Object.freeze", 5),

    // Lazy sequences (#1327): generators and the iterator protocol; below ECMAScript 2015 a state machine on $generator.
    new("function*", 2015, "state machine"),
    new("Symbol", 2015, "$iterator"),
    new("for-of", 2015, "next loop"),
    new("Symbol.iterator", 2015, "$iterator"),
    new("yield*", 2015, "nested resume point"),
    // The bounded pointers of #1331: no level of ECMAScript has pointers; a pointer is a region and a byte offset in it.
    new("*p, a pointer", int.MaxValue, "view and index", Emitted: false),
    // Async functions (#1330): a Promise from ECMAScript 2015, which ECMAScript 5 has no form of; below 2017 a generator driven by $async.
    new("Promise", 2015),
    new("Promise.resolve", 2015),
    new("Promise.all", 2015),
    new(".then", 2015),
    new("async function", 2017, "$async"),
    new("Promise.allSettled", 2020, "Promise.all"),
    // The test of a regular-expression literal (#1399), which ECMAScript 5 has with every construct of the subset.
    new(".test", 5),
    // The flag u with the property escapes of ECMAScript 2018 (#3768); below that level the pattern of code units it matches.
    new("RegExp flag u", 2018, "code-unit pattern"),
    // The first match of a pattern made at run time (#1895): the start and length of each group need the flag d.
    new("RegExp hasIndices", 2022)
  ]);

  /// <summary>The entries, in the order they were given.</summary>
  public IReadOnlyList<JavaScriptCapability> Entries { get; }

  /// <summary>
  /// Whether a remainder computed from the quotient of the same operands, <c>a - q * b</c>, is cheaper
  /// than a second division for <c>a % b</c> - which the optimization O0127 asks. The standard table
  /// says no: an engine computes the remainder of two integers in one instruction, and the product
  /// needs <c>Math.imul</c> to stay exact.
  /// </summary>
  public bool RemainderFromQuotient { get; init; }

  /// <summary>
  /// Whether <c>Math.imul</c> and an unsigned comparison are cheaper than a remainder by a constant - which the optimization
  /// O0627 asks. The standard table says yes: V8 divides by a reciprocal, which takes two multiplications and a subtraction.
  /// A level without <c>Math.imul</c> has no native form of the product and keeps the remainder.
  /// </summary>
  public bool DivisibilityByProduct { get; init; } = true;

  /// <summary>
  /// Whether <c>((x - lo) &gt;&gt;&gt; 0) &lt;= hi - lo</c> is cheaper than <c>x &gt;= lo &amp;&amp; x &lt;= hi</c> - which the
  /// optimization O0633 asks. The standard table says yes: V8 keeps two comparisons and two branches of the pair.
  /// </summary>
  public bool RangeByOneComparison { get; init; } = true;

  /// <summary>
  /// The widest integer <c>Number(c)</c> of a truth value is cheaper in than a choice between two numbers - which the optimization
  /// O0632 asks; 0 for none. The standard table says 32 bits: V8 keeps the branch of <c>c ? 1 : 0</c>. A <c>BigInt</c> adds no truth value.
  /// </summary>
  public int TruthValueBits { get; init; } = 32;

  /// <summary>
  /// The widest signed division without a remainder a shift and <c>Math.imul</c> are cheaper for - which the optimization
  /// O0628 asks; 0 for none. The standard table says 32 bits: V8 divides by a reciprocal and corrects the sign. A
  /// <c>BigInt</c> would have to be cut to 64 bits after the product.
  /// </summary>
  public int ExactDivisionBits { get; init; } = 32;

  /// <summary>
  /// The widest integer a comparison and a choice are cheaper for than a remainder - which the optimization O0625 asks; 0 for
  /// none. The standard table says 32 bits: V8 divides for a remainder by a variable, and multiplies twice for a constant.
  /// BigInts were not measured.
  /// </summary>
  public int WrapByComparisonBits { get; init; } = 32;

  /// <summary>
  /// The widest integer a comparison is cheaper for than one of a floating-point number computed from it - which the
  /// optimization O0613 asks; 0 for none. The standard table says 32 bits: V8 computes in doubles. BigInts were not measured.
  /// </summary>
  public int FloatThresholdBits { get; init; } = 32;

  /// <summary>The entry of a name.</summary>
  /// <exception cref="ArgumentException">The table has no such entry.</exception>
  public JavaScriptCapability this[string name]
    => this._byName.TryGetValue(name, out var entry) ? entry : throw new ArgumentException($"The capability table has no entry '{name}'.", nameof(name));

  /// <summary>Whether a profile has the thing an entry names.</summary>
  /// <param name="name">The name of an entry.</param>
  /// <param name="profile">The profile asked about.</param>
  /// <exception cref="ArgumentException">The table has no such entry.</exception>
  public bool Has(string name, JavaScriptProfile profile) {
    var entry = this[name];
    return entry.Node ? profile.Host == JavaScriptHost.Node : (int)profile.Level >= entry.Since || entry.TypedArray && profile.TypedArrays;
  }

  /// <summary>The table with one entry added, or put in the place of the entry of the same name.</summary>
  /// <param name="entry">The entry.</param>
  public JavaScriptCapabilities With(JavaScriptCapability entry)
    => new(this._byName.ContainsKey(entry.Name)
      ? this.Entries.Select(existing => existing.Name == entry.Name ? entry : existing)
      : this.Entries.Append(entry));

  /// <summary>
  /// The identifiers of the global object the entries name: an entry that is an identifier, and the
  /// part in front of the dot of a member. No name of the emitted code may be one of them.
  /// </summary>
  public IReadOnlySet<string> Globals()
    => this.Entries
      .Select(entry => entry.Name.Split('.')[0])
      .Where(name => JavaScriptWords.IsIdentifier(name))
      .ToHashSet();

}
