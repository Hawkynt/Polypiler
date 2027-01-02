using System.Collections.Generic;

namespace Polypiler.Core.Frontends.Kotlin.Syntax;

// The syntax tree of the Kotlin the frontend imports, after the grammar of the Kotlin language
// specification (kotlinlang.org/spec, "Syntax and grammar") for the subset it reads. Every node
// knows where it starts, line and column, so that a diagnostic names the place.

/// <summary>A position in the source: 1-based line and column.</summary>
/// <param name="Line">The line.</param>
/// <param name="Column">The column, in UTF-16 code units.</param>
public readonly record struct KPosition(int Line, int Column) {

  /// <summary>Which of the sources imported together the position is in, 0 for the first.</summary>
  public int Source { get; init; }

  /// <summary>The position as a diagnostic writes it, <c>line:column</c>.</summary>
  public override string ToString() => $"{this.Line}:{this.Column}";

}

/// <summary>A node of the tree.</summary>
public abstract record KNode {

  /// <summary>Where the node starts.</summary>
  public KPosition At { get; init; }

  /// <summary>
  /// The source whose imports the node's name is read with, where that is not the one the node stands in: a type an alias
  /// stands for is named in the file of the alias (#4320). <see cref="NoImports"/> for a name of the top level of the files.
  /// </summary>
  public int? NamedIn { get; init; }

  /// <summary>The <see cref="NamedIn"/> of a name no import gives.</summary>
  public const int NoImports = -1;

}

/// <summary>A type reference: <c>Int</c>, <c>IntArray</c>, <c>Array&lt;Int&gt;</c>, <c>Int?</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="Arguments">The type arguments.</param>
/// <param name="Nullable">Whether it is written with <c>?</c>.</param>
public sealed record KTypeRef(string Name, IReadOnlyList<KTypeRef> Arguments, bool Nullable) : KNode {

  /// <summary>
  /// Whether this is a function type, <c>(A, B) -&gt; R</c>: its <see cref="Arguments"/> are the types of
  /// the parameters followed by the type of the result, and its name is <c>-&gt;</c>.
  /// </summary>
  public bool IsFunction { get; init; }

  /// <summary>The receiver of a function type with one, <c>R.(A) -&gt; T</c>; <see langword="null"/> for any other type.</summary>
  public KTypeRef? Receiver { get; init; }

}

#region Expressions

/// <summary>An expression.</summary>
public abstract record KExpression : KNode;

/// <summary>An integer literal, its digits read in their radix: the value and the suffixes <c>u</c> and <c>L</c>.</summary>
/// <param name="Value">The value, below 2^64.</param>
/// <param name="Unsigned">Whether it has the suffix <c>u</c>.</param>
/// <param name="Long">Whether it has the suffix <c>L</c>.</param>
public sealed record KInteger(ulong Value, bool Unsigned, bool Long) : KExpression;

/// <summary>A floating-point literal: its value and whether it is a <c>Float</c> (<c>f</c>).</summary>
/// <param name="Value">The value, rounded as the type rounds it.</param>
/// <param name="Single">Whether it has the suffix <c>f</c>.</param>
public sealed record KFloat(double Value, bool Single) : KExpression;

/// <summary><c>true</c> or <c>false</c>.</summary>
/// <param name="Value">The value.</param>
public sealed record KBoolean(bool Value) : KExpression;

/// <summary>A character literal: its code unit.</summary>
/// <param name="Value">The code unit.</param>
public sealed record KChar(char Value) : KExpression;

/// <summary>A string literal without templates.</summary>
/// <param name="Value">The characters.</param>
public sealed record KString(string Value) : KExpression;

/// <summary>A string template: literal parts and expressions, in order.</summary>
/// <param name="Parts">A <see cref="KString"/> for a literal part, any other expression for <c>$name</c> or <c>${…}</c>.</param>
public sealed record KTemplate(IReadOnlyList<KExpression> Parts) : KExpression;

/// <summary><c>null</c>.</summary>
public sealed record KNull : KExpression;

/// <summary>A simple name.</summary>
/// <param name="Name">The name.</param>
public sealed record KName(string Name) : KExpression;

/// <summary><c>receiver.name</c>, or <c>receiver?.name</c>.</summary>
/// <param name="Receiver">The receiver.</param>
/// <param name="Name">The member.</param>
/// <param name="Safe">Whether it is <c>?.</c>.</param>
public sealed record KMember(KExpression Receiver, string Name, bool Safe) : KExpression;

/// <summary>A callable reference, <c>::f</c>, <c>C::f</c> or <c>c::f</c>, or a class literal, <c>C::class</c>.</summary>
/// <param name="Receiver">What stands before the <c>::</c>; <see langword="null"/> where nothing does.</param>
/// <param name="Name">The name after it; <c>class</c> for a class literal.</param>
public sealed record KReference(KExpression? Receiver, string Name) : KExpression;

/// <summary><c>callee(arguments)</c>, with a trailing lambda where one follows.</summary>
/// <param name="Callee">What is called.</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="Trailing">The lambda after the parentheses, or <see langword="null"/>.</param>
public sealed record KCall(KExpression Callee, IReadOnlyList<KExpression> Arguments, KLambda? Trailing) : KExpression {

  /// <summary>The type arguments written after the callee, <c>emptyList&lt;Int&gt;()</c>.</summary>
  public IReadOnlyList<KTypeRef> TypeArguments { get; init; } = [];

}

/// <summary>A named argument of a call, <c>name = value</c>.</summary>
/// <param name="Name">The name of the parameter.</param>
/// <param name="Value">The value.</param>
public sealed record KNamedArgument(string Name, KExpression Value) : KExpression;

/// <summary><c>receiver[index]</c>.</summary>
/// <param name="Receiver">The indexed value.</param>
/// <param name="Index">The index.</param>
public sealed record KIndex(KExpression Receiver, KExpression Index) : KExpression {

  /// <summary>The indices after the first, <c>a[i, j]</c>, which only an <c>operator fun get</c> of several parameters takes.</summary>
  public IReadOnlyList<KExpression> Rest { get; init; } = [];

}

/// <summary>A prefix operator: <c>-</c>, <c>+</c>, <c>!</c>, <c>++</c>, <c>--</c>.</summary>
/// <param name="Operator">The operator.</param>
/// <param name="Operand">The operand.</param>
public sealed record KPrefix(string Operator, KExpression Operand) : KExpression;

/// <summary>A postfix operator: <c>++</c>, <c>--</c>, <c>!!</c>.</summary>
/// <param name="Operand">The operand.</param>
/// <param name="Operator">The operator.</param>
public sealed record KPostfix(KExpression Operand, string Operator) : KExpression;

/// <summary>A binary operator, or an infix function call such as <c>a shl b</c>.</summary>
/// <param name="Left">The left operand.</param>
/// <param name="Operator">The operator or the name of the infix function.</param>
/// <param name="Right">The right operand.</param>
public sealed record KBinary(KExpression Left, string Operator, KExpression Right) : KExpression;

/// <summary><c>value is T</c>, <c>value !is T</c>.</summary>
public sealed record KIs(KExpression Value, KTypeRef Type, bool Negated) : KExpression;

/// <summary><c>value as T</c>, <c>value as? T</c>.</summary>
public sealed record KAs(KExpression Value, KTypeRef Type, bool Safe) : KExpression;

/// <summary><c>if (condition) then else otherwise</c>; as a statement the else branch may be missing.</summary>
/// <param name="Condition">The condition.</param>
/// <param name="Then">The branch taken when it holds: a block or one expression.</param>
/// <param name="Else">The other branch, or <see langword="null"/>.</param>
public sealed record KIf(KExpression Condition, KNode Then, KNode? Else) : KExpression;

/// <summary>One branch of a <c>when</c>.</summary>
/// <param name="Conditions">The conditions: values compared with the subject, <see cref="KWhenRange"/> tests, or truth values without a subject; empty for <c>else</c>.</param>
/// <param name="Body">The branch: a block or one expression.</param>
public sealed record KWhenEntry(IReadOnlyList<KExpression> Conditions, KNode Body) : KNode;

/// <summary>A condition <c>in range</c> or <c>!in range</c> of a <c>when</c> with a subject.</summary>
/// <param name="Range">The range.</param>
/// <param name="Negated">Whether it is <c>!in</c>.</param>
public sealed record KWhenRange(KExpression Range, bool Negated) : KExpression;

/// <summary>A condition of a <c>when</c> with a subject, <c>is T -&gt;</c> or <c>!is T -&gt;</c>: whether the subject is of a type.</summary>
/// <param name="Type">The type.</param>
/// <param name="Negated">Whether it is <c>!is</c>.</param>
public sealed record KWhenIs(KTypeRef Type, bool Negated) : KExpression;

/// <summary>An object expression, <c>object : I { … }</c>: an instance of a class without a name, made where it stands.</summary>
/// <param name="Supertypes">The class it derives from and the interfaces it implements.</param>
/// <param name="Members">The members of its body.</param>
public sealed record KObjectExpression(IReadOnlyList<KSupertype> Supertypes, IReadOnlyList<KDeclaration> Members) : KExpression;

/// <summary><c>try { … } catch (e: T) { … } finally { … }</c>, as a statement or a value: a catch clause or a finally block, or both.</summary>
/// <param name="Body">The block that runs first; its last expression is the value where nothing is thrown.</param>
/// <param name="Catches">The catch clauses, in the order they are tested.</param>
/// <param name="Finally">The block that runs on every way out, or <see langword="null"/>; it does not change the value.</param>
public sealed record KTry(KBlock Body, IReadOnlyList<KCatch> Catches, KBlock? Finally) : KExpression;

/// <summary>A catch clause of a <see cref="KTry"/>: the name the exception caught has, its class and the block.</summary>
/// <param name="Name">The name of the exception in <paramref name="Body"/>.</param>
/// <param name="Type">The class it catches.</param>
/// <param name="Body">The block that runs; its last expression is the value.</param>
public sealed record KCatch(string Name, KTypeRef Type, KBlock Body) : KNode;

/// <summary><c>super</c>, or <c>super&lt;T&gt;</c>, as the receiver of a member of a supertype.</summary>
/// <param name="Qualifier">The supertype named, or <see langword="null"/>.</param>
public sealed record KSuper(KTypeRef? Qualifier) : KExpression;

/// <summary><c>when (subject) { … }</c> or <c>when { … }</c>.</summary>
/// <param name="Subject">The subject, or <see langword="null"/>.</param>
/// <param name="Entries">The branches.</param>
public sealed record KWhen(KExpression? Subject, IReadOnlyList<KWhenEntry> Entries) : KExpression;

/// <summary>The subject of a <c>when</c> that declares a variable, <c>when (val x: T = value)</c>: a <c>val</c> its branches read.</summary>
/// <param name="Name">The name of the variable.</param>
/// <param name="Type">The declared type, or <see langword="null"/>.</param>
/// <param name="Value">The value, evaluated once.</param>
public sealed record KWhenVariable(string Name, KTypeRef? Type, KExpression Value) : KExpression;

/// <summary>A lambda, <c>{ a, b -&gt; … }</c>.</summary>
/// <param name="Parameters">The parameters; empty where the lambda declares none.</param>
/// <param name="Body">The statements.</param>
public sealed record KLambda(IReadOnlyList<KParameter> Parameters, IReadOnlyList<KStatement> Body) : KExpression {

  /// <summary>The label written before the lambda, <c>label@{ … }</c>; <see langword="null"/> where none is.</summary>
  public string? Label { get; init; }

  /// <summary>Whether it stands where a function type with a receiver is declared or taken, <c>val u: R.() -&gt; Unit = { … }</c>, which makes the receiver its <c>this</c>.</summary>
  public bool WithReceiver { get; init; }

}

/// <summary><c>*array</c>, an argument spread into a <c>vararg</c> parameter.</summary>
public sealed record KSpread(KExpression Value) : KExpression;

/// <summary>The arguments of a call that a <c>vararg</c> parameter takes, single values and spreads, in order; made by the lowering, never parsed.</summary>
public sealed record KVarargs(IReadOnlyList<KExpression> Parts) : KExpression;

/// <summary><c>throw value</c>.</summary>
/// <param name="Value">The exception.</param>
public sealed record KThrowExpression(KExpression Value) : KExpression;

/// <summary><c>return value</c>, <c>break</c>, <c>continue</c> where they stand as an expression, after an elvis.</summary>
/// <param name="Jump">The jump.</param>
public sealed record KJumpExpression(KStatement Jump) : KExpression;

#endregion

#region Statements

/// <summary>A statement.</summary>
public abstract record KStatement : KNode;

/// <summary>A block of statements.</summary>
/// <param name="Statements">The statements.</param>
public sealed record KBlock(IReadOnlyList<KStatement> Statements) : KStatement;

/// <summary><c>val name: T = value</c> or <c>var …</c>.</summary>
public sealed record KVariable(bool Mutable, string Name, KTypeRef? Type, KExpression? Initializer) : KStatement {

  /// <summary>The expression after <c>by</c> of a local delegated property, <c>val x by lazy { … }</c>; <see langword="null"/> for any other variable.</summary>
  public KExpression? Delegate { get; init; }

}

/// <summary>A destructuring declaration, <c>val (a, b) = value</c>: each name the value's <c>componentN()</c>, <c>_</c> none.</summary>
/// <param name="Mutable">Whether the variables are <c>var</c>.</param>
/// <param name="Names">The names, in order.</param>
/// <param name="Initializer">The value.</param>
public sealed record KDestructuring(bool Mutable, IReadOnlyList<string> Names, KExpression Initializer) : KStatement;

/// <summary><c>target = value</c> or a compound assignment.</summary>
public sealed record KAssignment(KExpression Target, string Operator, KExpression Value) : KStatement;

/// <summary>An expression evaluated for its effect.</summary>
public sealed record KExpressionStatement(KExpression Expression) : KStatement;

/// <summary><c>label@ while (condition) { … }</c>.</summary>
public sealed record KWhile(string? Label, KExpression Condition, KNode Body) : KStatement;

/// <summary><c>label@ do { … } while (condition)</c>.</summary>
public sealed record KDoWhile(string? Label, KNode Body, KExpression Condition) : KStatement;

/// <summary>
/// <c>label@ for (name in range) { … }</c>, or <c>for ((a, b) in range)</c> with the destructured
/// <see cref="Names"/>, each the element's <c>componentN()</c>, and an empty <see cref="KFor.Variable"/>.
/// </summary>
public sealed record KFor(string? Label, string Variable, KExpression Range, KNode Body) : KStatement {

  /// <summary>The names a destructuring loop declares, <c>_</c> for none; empty for a loop of one variable.</summary>
  public IReadOnlyList<string> Names { get; init; } = [];

}

/// <summary><c>break</c>, <c>break@label</c>.</summary>
public sealed record KBreak(string? Label) : KStatement;

/// <summary><c>continue</c>, <c>continue@label</c>.</summary>
public sealed record KContinue(string? Label) : KStatement;

/// <summary><c>return</c>, <c>return value</c>.</summary>
public sealed record KReturn(KExpression? Value) : KStatement {

  /// <summary>The label of <c>return@label</c>, which returns from the lambda of that label; <see langword="null"/> for a plain <c>return</c>.</summary>
  public string? Label { get; init; }

}

/// <summary>A local function.</summary>
public sealed record KLocalFunction(KFunction Function) : KStatement;

/// <summary>A class or an interface declared in a body, <c>data class P(val x: Int)</c>.</summary>
/// <param name="Class">The declaration.</param>
public sealed record KLocalClass(KClass Class) : KStatement;

#endregion

#region Declarations

/// <summary>A declaration of a file, an object or a class.</summary>
public abstract record KDeclaration : KNode {

  /// <summary>The modifiers.</summary>
  public IReadOnlyList<string> Modifiers { get; init; } = [];

  /// <summary>The names of the annotations, a use-site target's annotation by its own name.</summary>
  public IReadOnlyList<string> Annotations { get; init; } = [];

}

/// <summary>A parameter, <c>name: Type = default</c>.</summary>
public sealed record KParameter(string Name, KTypeRef? Type, KExpression? Default) : KNode {

  /// <summary>
  /// The names a destructured parameter of a lambda declares, <c>{ (a, b) -> … }</c>, <c>_</c> for
  /// none; empty for a parameter of one name.
  /// </summary>
  public IReadOnlyList<string> Destructured { get; init; } = [];

  /// <summary>Whether it is <c>vararg</c>: <see cref="KParameter.Type"/> is then the array of the declared element type.</summary>
  public bool Vararg { get; init; }

}

/// <summary>A function.</summary>
/// <param name="Name">The name.</param>
/// <param name="Parameters">The parameters.</param>
/// <param name="Result">The declared result type, or <see langword="null"/>.</param>
/// <param name="Body">The block body, or <see langword="null"/> where <see cref="Expression"/> is the body.</param>
/// <param name="Expression">The expression body, or <see langword="null"/>.</param>
public sealed record KFunction(string Name, IReadOnlyList<KParameter> Parameters, KTypeRef? Result, KBlock? Body, KExpression? Expression) : KDeclaration {

  /// <summary>The type an extension function extends, <c>fun String.f()</c>; <see langword="null"/> for any other function.</summary>
  public KTypeRef? Receiver { get; init; }

  /// <summary>The names of the type parameters of a generic function, <c>fun &lt;T&gt; f(x: T)</c>; empty for any other function.</summary>
  public IReadOnlyList<string> TypeParameters { get; init; } = [];

}

/// <summary>A property of a file, an object or a class: <c>val</c>, <c>var</c> or <c>const val</c>, with its accessors.</summary>
public sealed record KProperty(bool Mutable, string Name, KTypeRef? Type, KExpression? Initializer) : KDeclaration {

  /// <summary>The expression after <c>by</c> of a delegated property, <c>val x by lazy { … }</c>; <see langword="null"/> for any other property.</summary>
  public KExpression? Delegate { get; init; }

  /// <summary>The getter, or <see langword="null"/>.</summary>
  public KAccessor? Getter { get; init; }

  /// <summary>The setter, or <see langword="null"/>.</summary>
  public KAccessor? Setter { get; init; }

  /// <summary>The type an extension property extends, <c>val String.p</c>; <see langword="null"/> for any other property.</summary>
  public KTypeRef? Receiver { get; init; }

}

/// <summary>A getter or setter of a property: <c>get() = …</c>, <c>private set</c>, <c>set(value) { … }</c>.</summary>
/// <param name="Kind"><c>get</c> or <c>set</c>.</param>
/// <param name="Modifiers">The modifiers, such as <c>private</c>.</param>
/// <param name="Parameter">The name of a setter's parameter, or <see langword="null"/>.</param>
/// <param name="Body">The block body, or <see langword="null"/>.</param>
/// <param name="Expression">The expression body, or <see langword="null"/>; both are <see langword="null"/> for an accessor without a body.</param>
public sealed record KAccessor(string Kind, IReadOnlyList<string> Modifiers, string? Parameter, KBlock? Body, KExpression? Expression) : KNode {

  /// <summary>The names of its annotations.</summary>
  public IReadOnlyList<string> Annotations { get; init; } = [];

}

/// <summary>A parameter of a primary constructor: a property where it is <c>val</c> or <c>var</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="Binding"><c>val</c>, <c>var</c>, or <see langword="null"/> for a plain parameter.</param>
/// <param name="Type">The type.</param>
/// <param name="Default">The default value, or <see langword="null"/>.</param>
public sealed record KClassParameter(string Name, string? Binding, KTypeRef Type, KExpression? Default) : KNode {

  /// <summary>The modifiers, such as <c>private</c>.</summary>
  public IReadOnlyList<string> Modifiers { get; init; } = [];

  /// <summary>The names of the annotations.</summary>
  public IReadOnlyList<string> Annotations { get; init; } = [];

}

/// <summary>A supertype of a class or object: the type, the arguments of a superclass constructor, a delegation with <c>by</c>.</summary>
/// <param name="Type">The type.</param>
/// <param name="Arguments">The arguments of the constructor call, or <see langword="null"/> for none.</param>
/// <param name="Delegated">Whether it is implemented <c>by</c> an expression.</param>
public sealed record KSupertype(KTypeRef Type, IReadOnlyList<KExpression>? Arguments, bool Delegated) : KNode;

/// <summary>An entry of an enum class: its name, the arguments of its constructor, whether it has a body.</summary>
/// <param name="Name">The name.</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="HasBody">Whether a class body follows it.</param>
public sealed record KEnumEntry(string Name, IReadOnlyList<KExpression> Arguments, bool HasBody) : KNode;

/// <summary>A class: <c>class</c>, <c>data class</c>, <c>enum class</c> by its modifiers.</summary>
/// <param name="Name">The name.</param>
/// <param name="TypeParameters">The names of the type parameters.</param>
/// <param name="Constructor">The parameters of the primary constructor, or <see langword="null"/> where it declares none.</param>
/// <param name="Supertypes">The supertypes.</param>
/// <param name="Members">The members, in source order.</param>
/// <param name="Entries">The entries of an enum class.</param>
public sealed record KClass(string Name, IReadOnlyList<string> TypeParameters, IReadOnlyList<KClassParameter>? Constructor, IReadOnlyList<KSupertype> Supertypes,
  IReadOnlyList<KDeclaration> Members, IReadOnlyList<KEnumEntry> Entries) : KDeclaration {

  /// <summary>The names of the annotations of the primary constructor, before its keyword.</summary>
  public IReadOnlyList<string> ConstructorAnnotations { get; init; } = [];

  /// <summary>Whether the declaration is an interface, <c>interface I { … }</c>, rather than a class.</summary>
  public bool IsInterface { get; init; }

  /// <summary>The type parameters as declared, with their variance and bound.</summary>
  public IReadOnlyList<KTypeParameter> TypeParameterDeclarations { get; init; } = [];

}

/// <summary>A type parameter of a declaration, <c>out T : Bound</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="Variance">The variance or <c>reified</c> written before it, or <see langword="null"/>.</param>
/// <param name="Bound">The upper bound after <c>:</c>, or <see langword="null"/>.</param>
public sealed record KTypeParameter(string Name, string? Variance, KTypeRef? Bound) : KNode;

/// <summary>An object declaration, or a companion object.</summary>
/// <param name="Name">The name; <see langword="null"/> for a companion without one.</param>
/// <param name="Companion">Whether it is the companion of its class.</param>
/// <param name="Supertypes">The supertypes.</param>
/// <param name="Members">The members, in source order.</param>
public sealed record KObject(string? Name, bool Companion, IReadOnlyList<KSupertype> Supertypes, IReadOnlyList<KDeclaration> Members) : KDeclaration;

/// <summary>An initializer block of a class, <c>init { … }</c>.</summary>
/// <param name="Body">The block.</param>
public sealed record KInit(KBlock Body) : KDeclaration;

/// <summary>A type alias, <c>typealias Name = Target</c>, which stands for its target wherever a type is written (#3830).</summary>
/// <param name="Name">The name.</param>
/// <param name="Target">The type it stands for.</param>
public sealed record KTypeAlias(string Name, KTypeRef Target) : KDeclaration;

/// <summary>A declaration the frontend parses only to refuse it: a generic type alias, a secondary constructor.</summary>
/// <param name="Kind">The keyword.</param>
/// <param name="Name">The name.</param>
public sealed record KUnsupportedDeclaration(string Kind, string Name) : KDeclaration;

/// <summary>A file.</summary>
/// <param name="Package">The package, or <see langword="null"/>.</param>
/// <param name="Imports">The imported names.</param>
/// <param name="Declarations">The declarations.</param>
public sealed record KFile(string? Package, IReadOnlyList<string> Imports, IReadOnlyList<KDeclaration> Declarations) : KNode {

  /// <summary>Whether the file writes <c>LinkedHashSet</c> or <c>linkedSetOf</c> outside its comments (#4370).</summary>
  public bool NamesLinkedHashSet { get; init; }

  /// <summary>Whether the file writes <c>UShort</c>, <c>toUShort</c> or another name with it outside its comments: where none does, a <c>u16</c> is a <c>Char</c> (#4828).</summary>
  public bool NamesUShort { get; init; }

}

#endregion
