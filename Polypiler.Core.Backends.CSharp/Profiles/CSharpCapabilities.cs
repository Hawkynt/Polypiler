using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>A feature of the C# language the emitter decides on by the language version.</summary>
public enum CSharpFeature {

  /// <summary><c>var</c> for a local whose initializer has its type (C# 3).</summary>
  ImplicitlyTypedLocal,

  /// <summary>A member whose body is <c>=&gt; expression;</c> (C# 6).</summary>
  ExpressionBody,

  /// <summary>A function declared inside a method (C# 7).</summary>
  LocalFunction,

  /// <summary>The discard <c>_ = expression;</c> (C# 7).</summary>
  Discard,

  /// <summary>A literal of binary digits, <c>0b1010</c> (C# 7).</summary>
  BinaryLiteral,

  /// <summary>The underscore between the digits of a literal (C# 7).</summary>
  DigitSeparator,

  /// <summary>The literal <c>default</c> without a type (C# 7.1).</summary>
  DefaultLiteral,

  /// <summary>A local function that captures nothing, marked <c>static</c> (C# 8).</summary>
  StaticLocalFunction,

  /// <summary>The integers of the size of a pointer, <c>nint</c> and <c>nuint</c> (C# 9).</summary>
  NativeInteger,

  /// <summary>A namespace that ends in a semicolon and holds the rest of the file (C# 10).</summary>
  FileScopedNamespace,

  /// <summary>The logical shift <c>&gt;&gt;&gt;</c> of a signed integer (C# 11).</summary>
  UnsignedRightShift,

  /// <summary>
  /// An object initializer <c>new T { F = v }</c> (C# 3). Recorded for the table; the emitter builds a
  /// struct with its constructor, which every version has.
  /// </summary>
  ObjectInitializer,

  /// <summary>A <c>readonly struct</c>, whose fields are all read-only (C# 7.2).</summary>
  ReadOnlyStruct,

  /// <summary>A <c>record struct</c> with its positional parameters and the equality the compiler gives it (C# 10).</summary>
  RecordStruct,

  /// <summary><c>stackalloc</c> anywhere an expression stands, not only as the initializer of a local (C# 8).</summary>
  StackAllocExpression,

  /// <summary>The ranges and indices <c>v[a..b]</c> and <c>v[^n]</c> (C# 8).</summary>
  Ranges,

  /// <summary>An auto-implemented property <c>{ get; set; }</c>, whose field the compiler declares (C# 3).</summary>
  AutoProperty,

  /// <summary>A get-only auto-property <c>{ get; }</c>, assigned in a constructor (C# 6).</summary>
  GetOnlyAutoProperty,

  /// <summary>An <c>init</c> accessor, for constructors and object initializers only (C# 9); it needs the type <c>IsExternalInit</c> of the framework.</summary>
  InitAccessor,

  /// <summary>A <c>record</c> class with its positional parameters and the value equality the compiler gives it (C# 9); its init accessors need <c>IsExternalInit</c>.</summary>
  Record,

  /// <summary>A type pattern that declares a variable, <c>x is T t</c> (C# 7).</summary>
  PatternDeclaration,

  /// <summary>The null-conditional operators <c>r?.m</c> and <c>r?[i]</c> (C# 6); below, a temporary and a conditional.</summary>
  NullConditional,

  /// <summary>The null-coalescing assignment <c>x ??= v</c> (C# 8); below, <c>if (x == null) x = v;</c>.</summary>
  NullCoalescingAssignment,

  /// <summary>
  /// Nullable reference types, <c>#nullable enable</c> and <c>T?</c> on a reference (C# 8). Recorded for
  /// the table: the IR carries no annotation of a reference, so the emitter writes none in any profile.
  /// </summary>
  NullableReferenceTypes,

  /// <summary>The constraint <c>where T : unmanaged</c> of a type parameter (C# 7.3).</summary>
  UnmanagedConstraint,

  /// <summary>The constraint <c>where T : notnull</c> of a type parameter (C# 8).</summary>
  NotNullConstraint,

  /// <summary>
  /// An exception filter <c>catch (T e) when (c)</c> (C# 6; CS8026 at C# 5); below, the test at the
  /// start of the catch block where the filter may run late (<see cref="IrExceptionFilter.MayRunLate"/>).
  /// </summary>
  ExceptionFilter,

  /// <summary>A throw expression <c>x ?? throw e</c>, <c>c ? v : throw e</c> (C# 7; CS8059 at C# 6); below, the helper <c>Throw&lt;T&gt;(e)</c>.</summary>
  ThrowExpression,

  /// <summary>A using declaration <c>using var r = e;</c> (C# 8; CS8370 at C# 7.3); below, a using statement around the rest of the block.</summary>
  UsingDeclaration,

  /// <summary>An optional parameter, <c>int x = 0</c>, which a call may leave out (C# 4; CS0241 at C# 3); below, an overload without it passes its value (#2601).</summary>
  OptionalParameter,

  /// <summary>A type declared inside an interface, <c>interface I { class C : I { } }</c> (C# 8; CS8652 before); below, the type stands beside the interface (#2601).</summary>
  NestedTypeInInterface,

  /// <summary>An anonymous method, <c>delegate (int x) { … }</c> (C# 2).</summary>
  AnonymousMethod,

  /// <summary>A lambda expression, <c>x =&gt; …</c> (C# 3).</summary>
  LambdaExpression,

  /// <summary>
  /// The iteration variable of a <c>foreach</c> is a new variable every pass (C# 5); a closure made
  /// in a pass of a C# 2 to 4 compiler's foreach shares one. Recorded for the table: the emitter reads
  /// an element into a local of the loop body, which is a variable of its own every pass in every version.
  /// </summary>
  ForEachIterationVariable,

  /// <summary>A lambda that captures nothing, marked <c>static</c> (C# 9).</summary>
  StaticAnonymousFunction,

  /// <summary>An iterator method, <c>yield return</c> and <c>yield break</c> (C# 2).</summary>
  Iterator,

  /// <summary>
  /// Unsafe code (C# 1): <c>unsafe</c>, pointer types, <c>fixed</c>, <c>&amp;</c>, <c>*p</c>, <c>p[i]</c> and the arithmetic
  /// of pointers, which every profile has; a profile without it refuses a module with pointers (#1331).
  /// </summary>
  UnsafeCode,

  /// <summary><c>T* p = stackalloc T[n];</c> (C# 1); without it the pointer is that of a pinned <c>new T[n]</c>.</summary>
  StackAllocPointer,

  /// <summary>
  /// An <c>async</c> method and <c>await</c> (C# 5, with the builders of .NET Framework 4.5); a profile without
  /// it refuses a module with async functions (#1330).
  /// </summary>
  AsyncAwait

}

/// <summary>A defect of the runtime that generated code is written around (docs/reference/known-runtime-defects.md).</summary>
public enum CSharpRuntimeDefect {

  /// <summary>
  /// RyuJIT compiles <c>(v &lt;&lt; y) ^ (v &gt;&gt; (w - y))</c> on a 32- or 64-bit value to a rotation by
  /// <c>y</c>, also where <c>y</c> is 0 modulo the width <c>w</c>: C# takes both counts modulo the width and
  /// computes <c>v ^ v = 0</c> there, the rotation gives <c>v</c>.
  /// </summary>
  ShiftXorRotation

}

/// <summary>
/// How a call is written: an optional cast, a method, the arguments, an optional last argument - or
/// a template, which says the whole expression.
/// </summary>
/// <param name="Method">The method by its full name, or <see langword="null"/> for the helper of the row or for a template that calls no method.</param>
/// <param name="Cast">The type the result is cast to, or <see langword="null"/> for no cast.</param>
/// <param name="Further">What follows the arguments of the IR in the argument list, or <see langword="null"/>.</param>
/// <param name="Template">
/// The expression, with <c>{0}</c>, <c>{1}</c> and so on for the arguments in their order, each once
/// - a form for constant arguments only may name a constant twice - and <c>{h}</c> for the helper of
/// the row; or <see langword="null"/> for a call. It is a primary
/// expression and stands where overflow is not checked, so its casts keep the low bits.
/// </param>
public sealed record CSharpForm(string? Method, string? Cast = null, string? Further = null, string? Template = null) {

  /// <summary>
  /// The form as a fragment of the syntax tree: the template with its places filled, or the call of
  /// the method - the helper's where it has none - with the arguments and the further ones, cast where
  /// the form says so.
  /// </summary>
  /// <param name="arguments">The arguments in their order; for a template each written as an operand that may stand where a primary expression does.</param>
  /// <param name="helper">Gives the name of the row's helper; asked only when the form calls it.</param>
  /// <returns>The expression.</returns>
  public CsExpression Build(IReadOnlyList<CsExpression> arguments, Func<string> helper) {
    if (this.Template is not null)
      return CSharpFragments.Fill(this.Template, arguments, helper);

    var target = this.Method is null ? CSharpFragments.Name(helper()) : CSharpFragments.Expression(this.Method);
    var call = new CsInvocation(target, this.Further is null ? arguments : [.. arguments, .. CSharpFragments.Arguments(this.Further)]);
    return this.Cast is null ? call : new CsCast(new CsType(this.Cast), call);
  }

}

/// <summary>
/// One row of the capability table: something the emitter may want to write, the first profile or
/// the first language version that has it, how it is written there and what replaces it elsewhere.
/// </summary>
public sealed class CSharpCapability {

  private CSharpCapability(string name) => this.Name = name;

  /// <summary>What the row is about, as the documentation of .NET or of C# names it.</summary>
  public string Name { get; }

  /// <summary>
  /// The first profile whose framework has the API - for a defect of the runtime, the first profile
  /// whose runtime has it - or <see langword="null"/> for a language feature and for what no framework has.
  /// </summary>
  public CSharpProfile? Since { get; private init; }

  /// <summary>The first language version that has the feature, or <see langword="null"/> for an API.</summary>
  public Version? Language { get; private init; }

  /// <summary>The language feature the row is about, or <see langword="null"/>.</summary>
  public CSharpFeature? Feature { get; private init; }

  /// <summary>The defect of the runtime the row writes around, or <see langword="null"/>.</summary>
  public CSharpRuntimeDefect? Defect { get; private init; }

  /// <summary>The intrinsic operation of the IR the row writes, or <see langword="null"/>.</summary>
  public IrIntrinsicOp? Operation { get; private init; }

  /// <summary>The types of the first argument the row is for; empty for every type.</summary>
  public IReadOnlyList<IrTypeKind> Operands { get; private init; } = [];

  /// <summary>The integer type a floating-point number is converted to with saturation, or <see langword="null"/>.</summary>
  public IrTypeKind? Saturates { get; private init; }

  /// <summary>How the framework's own API is called, or <see langword="null"/> where the emitter knows the form itself.</summary>
  public CSharpForm? Native { get; private init; }

  /// <summary>What is written where the profile lacks the row, or <see langword="null"/> when nothing can be.</summary>
  public CSharpForm? Replacement { get; private init; }

  /// <summary>The helper the replacement calls, or <see langword="null"/> when it calls the base library.</summary>
  public CSharpHelper? Helper { get; private init; }

  /// <summary>
  /// The form for arguments with which the operation cannot trap - a bit position that is a constant
  /// inside the width or masked to it, constant bounds in order - in every profile, or <see langword="null"/>.
  /// It writes what the operation computes there with the operators of the language, which costs
  /// no more than the idiom a recognition rule found, where the helper would check what cannot fail.
  /// </summary>
  public CSharpForm? Total { get; private init; }

  /// <summary>Whether the arguments of an operation are such that <see cref="Total"/> applies.</summary>
  public Func<IReadOnlyList<IrExpr>, bool>? IsTotal { get; private init; }

  /// <summary>
  /// The operation as other operations of the IR, each written by its own row, where the profile
  /// lacks the row and it has no <see cref="Replacement"/>; or <see langword="null"/>. It takes the
  /// node and gives an expression of the same type that evaluates the same arguments in the same order.
  /// </summary>
  public Func<IrIntrinsic, IrExpr>? Rewrite { get; private init; }

  /// <summary>
  /// Which nodes of the operation the row is for, beyond the type of their operand, or
  /// <see langword="null"/> for every node: a constant argument that selects a form, such as the
  /// white-space set of a trim.
  /// </summary>
  public Func<IrIntrinsic, bool>? Condition { get; private init; }

  /// <summary>Whether the row is for a node of its operation: <see cref="Condition"/> holds for it, or the row has none.</summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns><see langword="true"/> when the row writes the node.</returns>
  public bool IsFor(IrIntrinsic intrinsic) => this.Condition?.Invoke(intrinsic) ?? true;

  /// <summary>The row for the nodes of its operation a condition accepts.</summary>
  /// <param name="condition">The condition; see <see cref="Condition"/>.</param>
  /// <returns>The row extended.</returns>
  public CSharpCapability When(Func<IrIntrinsic, bool> condition) => new(this.Name) {
    Since = this.Since, Language = this.Language, Feature = this.Feature, Defect = this.Defect, Operation = this.Operation, Operands = this.Operands, Saturates = this.Saturates,
    Native = this.Native, Replacement = this.Replacement, Helper = this.Helper, Total = this.Total, IsTotal = this.IsTotal, Rewrite = this.Rewrite, Condition = condition, Library = this.Library
  };

  /// <summary>The row with a form for arguments with which the operation cannot trap.</summary>
  /// <param name="form">The form, a template.</param>
  /// <param name="holds">Whether given arguments are such.</param>
  /// <returns>The row extended.</returns>
  public CSharpCapability WithTotal(CSharpForm form, Func<IReadOnlyList<IrExpr>, bool> holds) => new(this.Name) {
    Since = this.Since, Language = this.Language, Feature = this.Feature, Defect = this.Defect, Operation = this.Operation, Operands = this.Operands, Saturates = this.Saturates,
    Native = this.Native, Replacement = this.Replacement, Helper = this.Helper, Total = form, IsTotal = holds, Rewrite = this.Rewrite, Condition = this.Condition, Library = this.Library
  };

  /// <summary>The row written as other operations of the IR where the profile lacks it.</summary>
  /// <param name="rewrite">The operation as others, from its node; see <see cref="Rewrite"/>.</param>
  /// <returns>The row extended.</returns>
  public CSharpCapability WithRewrite(Func<IrIntrinsic, IrExpr> rewrite) => new(this.Name) {
    Since = this.Since, Language = this.Language, Feature = this.Feature, Defect = this.Defect, Operation = this.Operation, Operands = this.Operands, Saturates = this.Saturates,
    Native = this.Native, Replacement = this.Replacement, Helper = this.Helper, Total = this.Total, IsTotal = this.IsTotal, Rewrite = rewrite, Condition = this.Condition, Library = this.Library
  };

  /// <summary>
  /// The operation as a call of a helper of the library (<see cref="HelperOperations"/>) where the
  /// profile lacks the row, or <see langword="null"/>: legalization puts it in before the module is
  /// written, so the helper is emitted, and optimised, as code of the module. It takes the node, its
  /// operands legalized, and gives an expression of the same type.
  /// </summary>
  public Func<IrExpr, LibraryCalls, IrExpr?>? Library { get; private init; }

  /// <summary>The row written as a call of a helper of the library where the profile lacks it.</summary>
  /// <param name="library">The call, from the node; see <see cref="Library"/>.</param>
  /// <returns>The row extended.</returns>
  public CSharpCapability WithLibrary(Func<IrExpr, LibraryCalls, IrExpr?> library) => new(this.Name) {
    Since = this.Since, Language = this.Language, Feature = this.Feature, Defect = this.Defect, Operation = this.Operation, Operands = this.Operands, Saturates = this.Saturates,
    Native = this.Native, Replacement = this.Replacement, Helper = this.Helper, Total = this.Total, IsTotal = this.IsTotal, Rewrite = this.Rewrite, Condition = this.Condition, Library = library
  };

  /// <summary>The row written as the helper of the library of a name, with the arguments of the node, where the profile lacks it.</summary>
  /// <param name="helper">The name of the helper in <see cref="HelperOperations"/>.</param>
  /// <returns>The row extended.</returns>
  public CSharpCapability WithLibrary(string helper) => this.WithLibrary((node, calls) => calls.Call(helper, node.Type, ((IrIntrinsic)node).Arguments));

  /// <summary>Whether legalization replaces the operation of the row by a helper of the library in a profile.</summary>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the profile lacks the row and the row has a helper of the library.</returns>
  public bool IsLibraryIn(CSharpProfile profile) => this.Library is not null && !this.IsIn(profile);

  /// <summary>Whether a profile writes the operation of the row as the others of <see cref="Rewrite"/>.</summary>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the profile lacks the row, the row has no replacement and it has a rewrite.</returns>
  public bool IsRewrittenIn(CSharpProfile profile) => this.Rewrite is not null && this.Replacement is null && !this.IsIn(profile);

  /// <summary>A feature of the language.</summary>
  /// <param name="name">The feature as the language reference names it.</param>
  /// <param name="feature">The feature.</param>
  /// <param name="language">The first language version that has it.</param>
  /// <param name="helper">The helper that is called where the language lacks the feature, or <see langword="null"/>.</param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfLanguage(string name, CSharpFeature feature, Version language, CSharpHelper? helper = null)
    => new(name) { Feature = feature, Language = language, Helper = helper, Replacement = helper is null ? null : new CSharpForm(null) };

  /// <summary>An API the table records and no operation of the IR uses yet.</summary>
  /// <param name="name">The API as the .NET API reference names it.</param>
  /// <param name="since">The first profile whose framework has it.</param>
  /// <param name="helper">The helper that stands in for it elsewhere, or <see langword="null"/>.</param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfApi(string name, CSharpProfile since, CSharpHelper? helper = null)
    => new(name) { Since = since, Helper = helper, Replacement = helper is null ? null : new CSharpForm(null) };

  /// <summary>A defect of the runtime, which the emitter writes around in every profile from the first one whose runtime has it.</summary>
  /// <param name="name">What the defect does.</param>
  /// <param name="defect">The defect.</param>
  /// <param name="since">The first profile whose runtime has it.</param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfRuntimeDefect(string name, CSharpRuntimeDefect defect, CSharpProfile since)
    => new(name) { Defect = defect, Since = since };

  /// <summary>An intrinsic operation of the IR that is a call of the base library.</summary>
  /// <param name="name">The API as the .NET API reference names it.</param>
  /// <param name="since">The first profile whose framework has it, or <see langword="null"/> when none has.</param>
  /// <param name="operation">The operation.</param>
  /// <param name="operands">The types of the first argument the row is for; empty for every type.</param>
  /// <param name="native">How the API is called, or <see langword="null"/> when no framework has it.</param>
  /// <param name="replacement">What is written in an earlier profile, or <see langword="null"/> when nothing can be.</param>
  /// <param name="helper">The helper the replacement calls, when its method is <see langword="null"/>.</param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfOperation(
    string name, CSharpProfile? since, IrIntrinsicOp operation, IReadOnlyList<IrTypeKind> operands, CSharpForm? native,
    CSharpForm? replacement = null, CSharpHelper? helper = null)
    => new(name) { Since = since, Operation = operation, Operands = operands, Native = native, Replacement = replacement, Helper = helper };

  /// <summary>The conversion of a floating-point number to an integer type that saturates.</summary>
  /// <param name="name">What the row is about.</param>
  /// <param name="since">The first profile in which a cast saturates, or <see langword="null"/> when none does.</param>
  /// <param name="target">The integer type.</param>
  /// <param name="helper">
  /// The helper of the library that saturates elsewhere, on the number as a <c>double</c>:
  /// <c>SaturateToInt32</c>, told the bounds of the type, for <c>int</c> and the narrower types.
  /// </param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfSaturation(string name, CSharpProfile? since, IrTypeKind target, string helper)
    => new CSharpCapability(name) { Since = since, Saturates = target }.WithLibrary((node, calls) => {
      var conversion = (IrConvert)node;
      var value = conversion.Operand.Type.Representation == IrType.F64 ? conversion.Operand : new IrConvert(IrType.F64, conversion.Operand);
      return helper != "SaturateToInt32"
        ? calls.Call(helper, conversion.Type, value)
        : calls.Call(helper, conversion.Type, value,
          new IrConst(IrType.I32, (long)IrOperators.Minimum(conversion.Type)), new IrConst(IrType.I32, (long)IrOperators.Maximum(conversion.Type)));
    });

  /// <summary>Whether a profile has what the row is about.</summary>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the profile's language version or framework is at or above the row's.</returns>
  public bool IsIn(CSharpProfile profile)
    => this.Language is { } language ? profile.LanguageVersion >= language : this.Since is { } since && profile.Rank >= since.Rank && !this.Lacking.Any(lacking => lacking.Rank == profile.Rank);

  /// <summary>
  /// The profiles after <see cref="Since"/> whose framework lacks the API all the same: .NET Standard 2.0 after .NET
  /// Framework 4.8, for an API that came with .NET Framework 4.7 and .NET Standard 2.1 (#1332). Empty for most rows.
  /// </summary>
  public IReadOnlyList<CSharpProfile> Lacking { get; private init; } = [];

  /// <summary>An API that a later profile lacks all the same, which no operation of the IR uses yet.</summary>
  /// <param name="name">The API as the .NET API reference names it.</param>
  /// <param name="since">The first profile whose framework has it.</param>
  /// <param name="lacking">The later profiles whose framework lacks it.</param>
  /// <returns>The row.</returns>
  public static CSharpCapability OfApi(string name, CSharpProfile since, IReadOnlyList<CSharpProfile> lacking) => new(name) { Since = since, Lacking = lacking };

  /// <summary>The row as a diagnostic names it.</summary>
  public override string ToString() => this.Name;

}

/// <summary>
/// The capability table of the C# backend: for every API of the base library and every feature of
/// the language the emitter may write, the first profile that has it and what replaces it elsewhere.
/// Every decision of the emitter that differs between two profiles is a row here, so a new operation
/// is one new row. The first profiles follow the "Applies to" tables of the .NET API reference and
/// the C# language version history; a profile is a floor, so an API counts from the first profile in
/// which every runtime that implements the profile has it.
/// </summary>
public sealed class CSharpCapabilities {

  private const string Base = "global::System.";
  private const string Bits = Base + "Numerics.BitOperations.";

  private static readonly IrTypeKind[] _any = [];
  private static readonly IrTypeKind[] _single = [IrTypeKind.F32];
  private static readonly IrTypeKind[] _double = [IrTypeKind.F64];
  private static readonly IrTypeKind[] _word = [IrTypeKind.U32];
  private static readonly IrTypeKind[] _long = [IrTypeKind.U64];

  /// <summary>The table the emitter uses unless it is given another.</summary>
  public static CSharpCapabilities Default { get; } = new([
    // The language, by the version that introduced each feature.
    CSharpCapability.OfLanguage("implicitly typed local variable (var)", CSharpFeature.ImplicitlyTypedLocal, new Version(3, 0)),
    CSharpCapability.OfLanguage("expression-bodied member", CSharpFeature.ExpressionBody, new Version(6, 0)),
    CSharpCapability.OfLanguage("local function", CSharpFeature.LocalFunction, new Version(7, 0)),
    CSharpCapability.OfLanguage("discard", CSharpFeature.Discard, new Version(7, 0), CSharpHelpers.Ignore),
    CSharpCapability.OfLanguage("binary literal", CSharpFeature.BinaryLiteral, new Version(7, 0)),
    CSharpCapability.OfLanguage("digit separator", CSharpFeature.DigitSeparator, new Version(7, 0)),
    CSharpCapability.OfLanguage("default literal", CSharpFeature.DefaultLiteral, new Version(7, 1)),
    CSharpCapability.OfLanguage("static local function", CSharpFeature.StaticLocalFunction, new Version(8, 0)),
    CSharpCapability.OfLanguage("native-sized integer (nint)", CSharpFeature.NativeInteger, new Version(9, 0)),
    CSharpCapability.OfLanguage("file-scoped namespace", CSharpFeature.FileScopedNamespace, new Version(10, 0)),
    CSharpCapability.OfLanguage("unsigned right shift (>>>)", CSharpFeature.UnsignedRightShift, new Version(11, 0)),
    CSharpCapability.OfLanguage("object initializer", CSharpFeature.ObjectInitializer, new Version(3, 0)),
    CSharpCapability.OfLanguage("readonly struct", CSharpFeature.ReadOnlyStruct, new Version(7, 2)),
    CSharpCapability.OfLanguage("record struct", CSharpFeature.RecordStruct, new Version(10, 0)),
    CSharpCapability.OfLanguage("auto-implemented property", CSharpFeature.AutoProperty, new Version(3, 0)),
    CSharpCapability.OfLanguage("get-only auto-property", CSharpFeature.GetOnlyAutoProperty, new Version(6, 0)),
    CSharpCapability.OfLanguage("init accessor", CSharpFeature.InitAccessor, new Version(9, 0)),
    CSharpCapability.OfLanguage("record class", CSharpFeature.Record, new Version(9, 0)),
    CSharpCapability.OfLanguage("pattern declaration", CSharpFeature.PatternDeclaration, new Version(7, 0)),
    CSharpCapability.OfLanguage("null-conditional operator", CSharpFeature.NullConditional, new Version(6, 0)),
    CSharpCapability.OfLanguage("null-coalescing assignment", CSharpFeature.NullCoalescingAssignment, new Version(8, 0)),
    CSharpCapability.OfLanguage("nullable reference types", CSharpFeature.NullableReferenceTypes, new Version(8, 0)),
    CSharpCapability.OfLanguage("generic constraint unmanaged", CSharpFeature.UnmanagedConstraint, new Version(7, 3)),
    CSharpCapability.OfLanguage("generic constraint notnull", CSharpFeature.NotNullConstraint, new Version(8, 0)),
    CSharpCapability.OfLanguage("exception filter", CSharpFeature.ExceptionFilter, new Version(6, 0)),
    CSharpCapability.OfLanguage("throw expression", CSharpFeature.ThrowExpression, new Version(7, 0), CSharpEmitter.ThrowHelper),
    CSharpCapability.OfLanguage("using declaration", CSharpFeature.UsingDeclaration, new Version(8, 0)),
    CSharpCapability.OfLanguage("optional parameter", CSharpFeature.OptionalParameter, new Version(4, 0)),
    CSharpCapability.OfLanguage("nested type in an interface", CSharpFeature.NestedTypeInInterface, new Version(8, 0)),

    // The equality members of a struct written out where the language has no record struct.
    CSharpCapability.OfApi("IEquatable<T>", CSharpProfile.Net20),
    CSharpCapability.OfApi("EqualityComparer<T>.Default", CSharpProfile.Net20),
    CSharpCapability.OfApi("HashCode.Combine", CSharpProfile.NetStandard21),
    // The init accessors of a readonly record struct need the type IsExternalInit, which the framework has from .NET 5 on.
    CSharpCapability.OfApi("IsExternalInit", CSharpProfile.Net80),

    // The host (ADR 0010): the process in every profile, and the platform by RuntimeInformation where the profile has it.
    CSharpCapability.OfApi(CSharpHostRows.Process, CSharpProfile.Net20),
    CSharpCapability.OfApi(CSharpHostRows.Files, CSharpProfile.Net20),
    CSharpCapability.OfApi(CSharpHostRows.Clock, CSharpProfile.Net20),
    CSharpCapability.OfApi(CSharpHostRows.RuntimeInformation, CSharpProfile.NetStandard20),
    CSharpCapability.OfApi(CSharpHostRows.TimeZoneInfo, CSharpProfile.Net35),
    CSharpCapability.OfApi(CSharpHostRows.Digests, CSharpProfile.Net48),

    // The defects of the runtime. RyuJIT's shift-xor rotation was measured on .NET 8.0.31 and 10.0.12, x64, in
    // every tier; the runtimes of the older profiles were not, and the form written around it costs what the
    // plain one costs on a runtime without the defect, so every profile gets it (docs/reference/known-runtime-defects.md).
    CSharpCapability.OfRuntimeDefect("RyuJIT rotation of (x << y) ^ (x >> (w - y)), also at y = 0", CSharpRuntimeDefect.ShiftXorRotation, CSharpProfile.Net20),

    // Arrays. Array.Copy throws an ArgumentException for a range outside its array, where the IR traps with an
    // index out of range: the helper checks first in every profile (#2600).
    CSharpCapability.OfOperation("Array.Copy(Array, int, Array, int, int) after the range check of the IR", null, IrIntrinsicOp.ArrayCopy, _any, null, new CSharpForm(null), CSharpHelpers.ArrayCopy),
    Call("Array.Fill<T>(T[], T)", CSharpProfile.NetStandard21, IrIntrinsicOp.ArrayFill, _any, "Array.Fill", CSharpHelpers.Fill),
    Call("Array.Clear(Array)", CSharpProfile.Net80, IrIntrinsicOp.ArrayClear, _any, "Array.Clear", CSharpHelpers.Clear),
    CSharpCapability.OfApi("Array.Empty<T>()", CSharpProfile.Net46),

    // Math. Before .NET Core 3.0 the smaller and the larger of two floating-point numbers did not order the zeros.
    Call("Math.Abs", CSharpProfile.Net20, IrIntrinsicOp.Abs, _any, "Math.Abs"),
    Call("Math.Sign", CSharpProfile.Net20, IrIntrinsicOp.Sign, _any, "Math.Sign"),
    Call("Math.Min(float, float) as the minimum of IEEE 754", CSharpProfile.NetCoreApp31, IrIntrinsicOp.Min, _single, "Math.Min").WithLibrary("MinimumSingle"),
    Call("Math.Min(double, double) as the minimum of IEEE 754", CSharpProfile.NetCoreApp31, IrIntrinsicOp.Min, _double, "Math.Min").WithLibrary("MinimumDouble"),
    Call("Math.Min", CSharpProfile.Net20, IrIntrinsicOp.Min, _any, "Math.Min"),
    Call("Math.Max(float, float) as the maximum of IEEE 754", CSharpProfile.NetCoreApp31, IrIntrinsicOp.Max, _single, "Math.Max").WithLibrary("MaximumSingle"),
    Call("Math.Max(double, double) as the maximum of IEEE 754", CSharpProfile.NetCoreApp31, IrIntrinsicOp.Max, _double, "Math.Max").WithLibrary("MaximumDouble"),
    Call("Math.Max", CSharpProfile.Net20, IrIntrinsicOp.Max, _any, "Math.Max"),
    CSharpCapability.OfApi("Math.Clamp", CSharpProfile.NetStandard21),
    Call("Math.Sqrt(double)", CSharpProfile.Net20, IrIntrinsicOp.Sqrt, _double, "Math.Sqrt"),
    Call("Math.Floor(double)", CSharpProfile.Net20, IrIntrinsicOp.Floor, _double, "Math.Floor"),
    Call("Math.Ceiling(double)", CSharpProfile.Net20, IrIntrinsicOp.Ceiling, _double, "Math.Ceiling"),
    Call("Math.Truncate(double)", CSharpProfile.Net20, IrIntrinsicOp.Truncate, _double, "Math.Truncate"),
    Call("Math.Round(double)", CSharpProfile.Net20, IrIntrinsicOp.RoundEven, _double, "Math.Round"),
    CSharpCapability.OfOperation("Math.Round(double, MidpointRounding)", CSharpProfile.Net20, IrIntrinsicOp.RoundAway, _double,
      new CSharpForm(Base + "Math.Round", Further: Base + "MidpointRounding.AwayFromZero")),

    // ECMA-262's rounding and conversions, which no framework has: a helper in every profile.
    Ecma("Math.round of ECMA-262 on float", IrIntrinsicOp.RoundHalfUp, _single, "RoundHalfUp"),
    Ecma("Math.round of ECMA-262", IrIntrinsicOp.RoundHalfUp, _double, "RoundHalfUp"),
    Ecma("ToInt32 of ECMA-262", IrIntrinsicOp.ToInt32, _double, "ToInt32"),
    Ecma("ToUint32 of ECMA-262", IrIntrinsicOp.ToUint32, _double, "ToUint32"),

    // MathF. Each of these is exact, so the operation on the double the float is, rounded back, has the same bits.
    Single("MathF.Sqrt(float)", IrIntrinsicOp.Sqrt, "Sqrt"),
    Single("MathF.Floor(float)", IrIntrinsicOp.Floor, "Floor"),
    Single("MathF.Ceiling(float)", IrIntrinsicOp.Ceiling, "Ceiling"),
    Single("MathF.Truncate(float)", IrIntrinsicOp.Truncate, "Truncate"),
    Single("MathF.Round(float)", IrIntrinsicOp.RoundEven, "Round"),
    Single("MathF.Round(float, MidpointRounding)", IrIntrinsicOp.RoundAway, "Round", Base + "MidpointRounding.AwayFromZero"),

    // The bit operations.
    Bit("BitOperations.RotateLeft(uint, int)", IrIntrinsicOp.RotateLeft, _word, "RotateLeft"),
    Bit("BitOperations.RotateLeft(ulong, int)", IrIntrinsicOp.RotateLeft, _long, "RotateLeft"),
    Bit("BitOperations.RotateRight(uint, int)", IrIntrinsicOp.RotateRight, _word, "RotateRight"),
    Bit("BitOperations.RotateRight(ulong, int)", IrIntrinsicOp.RotateRight, _long, "RotateRight"),
    Bit("BitOperations.PopCount(uint)", IrIntrinsicOp.PopCount, _word, "PopCount"),
    Bit("BitOperations.PopCount(ulong)", IrIntrinsicOp.PopCount, _long, "PopCount"),
    Bit("BitOperations.LeadingZeroCount(uint)", IrIntrinsicOp.LeadingZeroCount, _word, "LeadingZeroCount"),
    Bit("BitOperations.LeadingZeroCount(ulong)", IrIntrinsicOp.LeadingZeroCount, _long, "LeadingZeroCount"),
    Bit("BitOperations.TrailingZeroCount(uint)", IrIntrinsicOp.TrailingZeroCount, _word, "TrailingZeroCount"),
    Bit("BitOperations.TrailingZeroCount(ulong)", IrIntrinsicOp.TrailingZeroCount, _long, "TrailingZeroCount"),
    Bit("BitOperations.Log2(uint)", IrIntrinsicOp.Log2, _word, "Log2"),
    Bit("BitOperations.Log2(ulong)", IrIntrinsicOp.Log2, _long, "Log2"),
    CSharpCapability.OfOperation("Math.BigMul(uint, uint)", CSharpProfile.Net100, IrIntrinsicOp.BigMul, _word, new CSharpForm(Base + "Math.BigMul")).WithLibrary(IntegerLibrary.Call),
    CSharpCapability.OfApi("Math.BigMul(ulong, ulong, out ulong)", CSharpProfile.Net80),

    // The bits of a floating-point number.
    Call("BitConverter.DoubleToInt64Bits(double)", CSharpProfile.Net20, IrIntrinsicOp.FloatBits, _double, "BitConverter.DoubleToInt64Bits"),
    CSharpCapability.OfOperation("BitConverter.SingleToInt32Bits(float)", CSharpProfile.NetStandard21, IrIntrinsicOp.FloatBits, _single, new CSharpForm(Base + "BitConverter.SingleToInt32Bits"),
      new CSharpForm(null, Template: Base + "BitConverter.ToInt32(" + Base + "BitConverter.GetBytes({0}), 0)")),
    Call("BitConverter.Int64BitsToDouble(long)", CSharpProfile.Net20, IrIntrinsicOp.BitsFloat, [IrTypeKind.I64], "BitConverter.Int64BitsToDouble"),
    CSharpCapability.OfOperation("BitConverter.Int32BitsToSingle(int)", CSharpProfile.NetStandard21, IrIntrinsicOp.BitsFloat, [IrTypeKind.I32], new CSharpForm(Base + "BitConverter.Int32BitsToSingle"),
      new CSharpForm(null, Template: Base + "BitConverter.ToSingle(" + Base + "BitConverter.GetBytes({0}), 0)")),

    // A cast of a floating-point number to an integer saturates from .NET 9 on (ADR 0002), and to a type narrower than int never.
    Narrow("sbyte", IrTypeKind.I8),
    Narrow("byte", IrTypeKind.U8),
    Narrow("short", IrTypeKind.I16),
    Narrow("ushort", IrTypeKind.U16),
    CSharpCapability.OfSaturation("saturating cast to int", CSharpProfile.Net100, IrTypeKind.I32, "SaturateToInt32"),
    CSharpCapability.OfSaturation("saturating cast to uint", CSharpProfile.Net100, IrTypeKind.U32, "SaturateToUInt32"),
    CSharpCapability.OfSaturation("saturating cast to long", CSharpProfile.Net100, IrTypeKind.I64, "SaturateToInt64"),
    CSharpCapability.OfSaturation("saturating cast to ulong", CSharpProfile.Net100, IrTypeKind.U64, "SaturateToUInt64"),

    // The integer and bit operations of every width, one family after the other.
    .. CSharpIntegerRows.All,

    // The floating-point operations of #1301.
    .. CSharpFloatCapabilities.Rows,

    // The views of #1325.
    .. CSharpViewRows.All,
    .. CSharpViewRows.Helpers,

    // The string operations of #1314.
    .. CSharpStringRows.All,

    // The bounded pointers of #1331.
    .. CSharpPointerRows.All,

    // The collections of #1328.
    .. CSharpCollectionRows.All,

    // The function values of #1326.
    .. CSharpFunctionRows.All,

    // The conversions between numbers and text of #1315.
    .. CSharpNumberTextRows.All,

    // The enums of #1318.
    .. CSharpEnumRows.All,

    // The lazy sequences of #1327.
    .. CSharpSequenceRows.All,

    // The streams of bytes of #378 and #2745.
    .. CSharpStreamRows.All,

    // The async functions of #1330.
    .. CSharpAsyncRows.All,

    // The native calls of #1332.
    .. CSharpInteropRows.All,

    // The arbitrary-precision integer of #494, which .NET Framework 4.0 brought, and its conversion to double that rounds.
    CSharpCapability.OfApi(BigIntegerApi, CSharpProfile.Net46),
    CSharpCapability.OfApi("BigInteger to double, rounded to nearest", CSharpProfile.Net46, CSharpBigIntegerHelpers.BigToDouble),

    // The test of a regular expression of #1399: IsMatch of a static Regex field per pattern, which the emitter writes; every framework has it.
    CSharpCapability.OfOperation("Regex.IsMatch(String)", CSharpProfile.Net20, IrIntrinsicOp.RegexTest, [IrTypeKind.String], new CSharpForm("IsMatch")),

    // The first match of a pattern made at run time, of #1895: a helper over Regex, which every framework has.
    CSharpCapability.OfOperation("Regex.Match(String, Int32) of a canonical pattern", null, IrIntrinsicOp.RegexExec, [IrTypeKind.String, IrTypeKind.String, IrTypeKind.I32], null,
      new CSharpForm(null, Template: "{h}({0}, {1}, {2})"), CSharpRegexHelpers.Exec),

    // The XML of #2746: a nested class over System.Xml.
    .. CSharpXmlRows.All
  ]) { RemainderFromQuotient = true };

  /// <summary>The name of the row of the arbitrary-precision integer.</summary>
  public const string BigIntegerApi = "System.Numerics.BigInteger";

  /// <summary>Makes a table of rows.</summary>
  /// <param name="rows">The rows; of two that answer one question the earlier one wins.</param>
  public CSharpCapabilities(IEnumerable<CSharpCapability> rows) => this.Rows = [.. rows];

  /// <summary>The rows, in the order the helpers are written in.</summary>
  public IReadOnlyList<CSharpCapability> Rows { get; }

  /// <summary>
  /// Whether a remainder computed from the quotient of the same operands, <c>a - q * b</c>, is cheaper
  /// than a second division for <c>a % b</c> - which the optimization O0127 asks. It is for .NET: the
  /// JIT emits one division instruction per operator, and a multiplication and a subtraction cost a
  /// fraction of one.
  /// </summary>
  public bool RemainderFromQuotient { get; init; }

  /// <summary>Whether a profile has a feature of the language.</summary>
  /// <param name="feature">The feature.</param>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the table has a row for the feature and the profile's language version reaches it.</returns>
  public bool Has(CSharpFeature feature, CSharpProfile profile) => this.Of(feature) is { } row && row.IsIn(profile);

  /// <summary>Whether the runtime of a profile has a defect the emitter writes around.</summary>
  /// <param name="defect">The defect.</param>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the table has a row for the defect and the profile is at or after its first profile.</returns>
  public bool Suffers(CSharpRuntimeDefect defect, CSharpProfile profile) => this.Rows.FirstOrDefault(row => row.Defect == defect) is { } row && row.IsIn(profile);

  /// <summary>Whether a profile's framework has an API the table records by name.</summary>
  /// <param name="api">The name of the row, as <see cref="CSharpCapability.Name"/> has it.</param>
  /// <param name="profile">The profile.</param>
  /// <returns><see langword="true"/> when the table has the row and the profile's framework reaches it.</returns>
  public bool HasApi(string api, CSharpProfile profile) => this.Rows.FirstOrDefault(row => row.Name == api && row.Feature is null && row.Operation is null) is { } row && row.IsIn(profile);

  /// <summary>The row of a feature of the language.</summary>
  /// <param name="feature">The feature.</param>
  /// <returns>The row, or <see langword="null"/> when the table has none.</returns>
  public CSharpCapability? Of(CSharpFeature feature) => this.Rows.FirstOrDefault(row => row.Feature == feature);

  /// <summary>The row of an intrinsic operation: the one for the type of its first argument, or else the one for every type.</summary>
  /// <param name="operation">The operation.</param>
  /// <param name="operand">The type of the first argument.</param>
  /// <returns>The row, or <see langword="null"/> when the table has none.</returns>
  public CSharpCapability? Of(IrIntrinsicOp operation, IrTypeKind operand)
    => this.Rows.FirstOrDefault(row => row.Operation == operation && row.Operands.Contains(operand))
      ?? this.Rows.FirstOrDefault(row => row.Operation == operation && row.Operands.Count == 0);

  /// <summary>
  /// The row of a node of an intrinsic operation: the one for the type its row is chosen by
  /// (<see cref="OperandOf"/>) whose condition holds for it, or else the one for every type.
  /// </summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns>The row, or <see langword="null"/> when the table has none.</returns>
  public CSharpCapability? Of(IrIntrinsic intrinsic) {
    var operand = OperandOf(intrinsic);
    return this.Rows.FirstOrDefault(row => row.Operation == intrinsic.Op && row.Operands.Contains(operand) && row.IsFor(intrinsic))
      ?? this.Rows.FirstOrDefault(row => row.Operation == intrinsic.Op && row.Operands.Count == 0 && row.IsFor(intrinsic));
  }

  /// <summary>
  /// The type an intrinsic's row is chosen by: that of its first argument, but the type of the node
  /// for a mask and a load, whose first argument is the same for every width, the type of the
  /// value for a store, and the type of the needle or separator for a string operation that takes a
  /// string or a code unit there.
  /// </summary>
  /// <param name="intrinsic">The intrinsic.</param>
  /// <returns>The type of operand to look the row up with.</returns>
  public static IrTypeKind OperandOf(IrIntrinsic intrinsic) => intrinsic.Op switch {
    IrIntrinsicOp.LowMask or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig => intrinsic.Type.Kind,
    IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig => intrinsic.Arguments[2].Type.Kind,
    IrIntrinsicOp.StrIndexOf or IrIntrinsicOp.StrLastIndexOf or IrIntrinsicOp.StrStartsWith or IrIntrinsicOp.StrEndsWith or IrIntrinsicOp.StrContains
      or IrIntrinsicOp.StrReplaceAll or IrIntrinsicOp.StrSplit => intrinsic.Arguments[1].Type.Kind,
    _ => intrinsic.Arguments[0].Type.Kind
  };

  /// <summary>The row of the saturating conversion of a floating-point number to an integer type.</summary>
  /// <param name="target">The integer type.</param>
  /// <returns>The row, or <see langword="null"/> when the table has none.</returns>
  public CSharpCapability? OfSaturation(IrTypeKind target) => this.Rows.FirstOrDefault(row => row.Saturates == target);

  /// <summary>A method of the base library, replaced by a helper where there is one.</summary>
  private static CSharpCapability Call(string name, CSharpProfile since, IrIntrinsicOp operation, IrTypeKind[] operands, string method, CSharpHelper? helper = null)
    => CSharpCapability.OfOperation(name, since, operation, operands, new CSharpForm(Base + method), helper is null ? null : new CSharpForm(null), helper);

  /// <summary>A method of <c>MathF</c>, replaced by the one of <c>Math</c> with its result cast back.</summary>
  private static CSharpCapability Single(string name, IrIntrinsicOp operation, string method, string? further = null)
    => CSharpCapability.OfOperation(name, CSharpProfile.NetStandard21, operation, _single,
      new CSharpForm($"{Base}MathF.{method}", Further: further), new CSharpForm($"{Base}Math.{method}", "float", further));

  /// <summary>A method of <c>BitOperations</c>, replaced by the helper of the library (<see cref="IntegerLibrary"/>).</summary>
  private static CSharpCapability Bit(string name, IrIntrinsicOp operation, IrTypeKind[] operands, string method)
    => CSharpCapability.OfOperation(name, CSharpProfile.NetCoreApp31, operation, operands, new CSharpForm(Bits + method)).WithLibrary(IntegerLibrary.Call);

  /// <summary>An operation of ECMA-262 that no framework has, which is its helper in every profile.</summary>
  private static CSharpCapability Ecma(string name, IrIntrinsicOp operation, IrTypeKind[] operands, string helper)
    => CSharpCapability.OfOperation(name, null, operation, operands, null).WithLibrary(helper);

  /// <summary>The saturating conversion to a type narrower than <c>int</c>, which no cast is in any profile.</summary>
  private static CSharpCapability Narrow(string type, IrTypeKind target)
    => CSharpCapability.OfSaturation($"saturating cast to {type}", null, target, "SaturateToInt32");

}
