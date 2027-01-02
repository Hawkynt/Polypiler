using System.Collections.Generic;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>The conversion JavaScript applies to a value where it stands, so that only the value modulo a power of two matters.</summary>
internal enum Coercion {

  /// <summary>None: the value itself is used.</summary>
  None,

  /// <summary><c>ToInt32</c>: a bitwise operand, <c>| 0</c>, an argument of <c>Math.imul</c>.</summary>
  Int32,

  /// <summary><c>ToUint32</c>: the left operand of <c>&gt;&gt;&gt;</c>, the argument of <c>Math.clz32</c>.</summary>
  Uint32,

  /// <summary>An operand of a <c>+</c> or <c>-</c> that stands under <c>ToInt32</c>: only its value modulo 2^32 matters, but it is not converted itself.</summary>
  Modulo32,

  /// <summary>An operand of a <c>+</c> or <c>-</c> that stands under <c>ToUint32</c>.</summary>
  ModuloU32,

  /// <summary><c>BigInt.asIntN(64, …)</c>.</summary>
  Int64,

  /// <summary><c>BigInt.asUintN(64, …)</c>.</summary>
  Uint64

}

/// <summary>A parameter or a declared local of a function, with what the inference knows about it.</summary>
/// <param name="name">The name.</param>
/// <param name="declaration">The identifier that declares it.</param>
/// <param name="isParameter">Whether it is a parameter.</param>
internal sealed class Variable(string name, Node declaration, bool isParameter) {

  /// <summary>The name.</summary>
  public string Name { get; } = name;

  /// <summary>The identifier that declares the variable.</summary>
  public Node Declaration { get; } = declaration;

  /// <summary>Whether the variable is a parameter.</summary>
  public bool IsParameter { get; } = isParameter;

  /// <summary>Whether the variable is declared with <c>const</c>.</summary>
  public bool IsConstant { get; init; }

  /// <summary>Whether the variable is declared without a value, so that an assignment must precede every read.</summary>
  public bool IsUninitialized { get; init; }

  /// <summary>
  /// The number of a <c>let</c> or <c>const</c> of an inner block that hides a variable of the same name
  /// (#2374), which its local carries to be one of its own; 0 for any other variable.
  /// </summary>
  public int Shadow { get; init; }

  /// <summary>Whether the variable is one a <c>for (var …)</c> header declares that is used outside the loops of its name (#3685).</summary>
  public bool Outlives { get; set; }

  /// <summary>The spelling of the type a <c>@type</c> tag states before the declaration of a local, or <see langword="null"/> (#1416).</summary>
  public string? Spelling { get; set; }

  /// <summary>The integer or the array of integers JSDoc states for a local, which takes exact integers, checked; <see langword="null"/> for any other local (#1416).</summary>
  public JsType? Stated { get; set; }

  /// <summary>The type JSDoc states for a parameter, or <see langword="null"/>.</summary>
  public JsType? Declared { get; set; }

  /// <summary>The literal a parameter takes when a call leaves it out, <c>f(a = 1)</c>, or <see langword="null"/> (#1365).</summary>
  public Expression? Default { get; init; }

  /// <summary>
  /// The default of a parameter that is no literal, <c>f(a, n = a.length)</c>, which the function evaluates
  /// where the argument is <c>undefined</c>, or <see langword="null"/> (#2422).
  /// </summary>
  public Expression? Computed { get; init; }

  /// <summary>
  /// Whether a parameter holds wider numbers than its callers' arrays, which its entry then takes (#2428): their arrays become
  /// those, rather than a copy of the function for each (#2611).
  /// </summary>
  public bool HoldsWider { get; set; }

  /// <summary>
  /// Whether an Array no element had reached was stored into a place, through which its elements are stored (#2632): it is
  /// the array of the place, whatever the place grows to.
  /// </summary>
  public bool IsFilledThrough { get; set; }

  /// <summary>The type of every value that reaches the variable.</summary>
  public JsType Type { get; set; } = JsType.Unknown;

  /// <summary>
  /// The type of every value a parameter is called with: what JSDoc states, or what the function and
  /// its callers in the file show. It is the type of the parameter in the IR; when the body assigns
  /// the parameter something else, the body has a variable of its own for it.
  /// </summary>
  public JsType Entry { get; set; } = JsType.Unknown;

  /// <summary>The expression that decided <see cref="Entry"/>, or <see langword="null"/> when <see cref="Reason"/> did.</summary>
  public Node? EntryEvidence { get; set; }

  /// <summary>The parameter in the IR, once the function is lowered.</summary>
  public IrLocal? Parameter { get; set; }

  /// <summary>The expression that decided the type: the first one whose value made it what it is.</summary>
  public Node? Evidence { get; set; }

  /// <summary>What decided the type when it was no expression of the body: JSDoc, or the lack of it.</summary>
  public string? Reason { get; set; }

  /// <summary>The coercions under which a parameter is read, with the expression that applies each; <see cref="Coercion.None"/> for any other read.</summary>
  public List<(Coercion Coercion, Node Use)> Uses { get; } = [];

  /// <summary>Whether a list and a typed array both reach the parameter, which the function only reads: a typed array passed is the list of its elements (#2431).</summary>
  public bool IsCopiedIn { get; set; }

  /// <summary>The coercion with which the first statements of the function re-assign a parameter to itself, as <c>x = x | 0</c> does.</summary>
  public (Coercion Coercion, Node Use)? Prologue { get; set; }

  /// <summary>The first expression that takes an element or the length of the variable, or <see langword="null"/>.</summary>
  public Node? UsedAsArray { get; set; }

  /// <summary>
  /// A call of a method of the variable that no Number has, <c>k.slice()</c>, or <see langword="null"/> (#2617): what the calls
  /// pass decides a parameter such a call is made of, as no Number can be it.
  /// </summary>
  public Node? CalledAsObject { get; set; }

  /// <summary>The first expression that uses the variable as only a string can be used - a method only strings have, or the iterable of a <c>for…of</c> - or <see langword="null"/>.</summary>
  public Node? UsedAsString { get; set; }

  /// <summary>Whether a parameter without a JSDoc type is an integer because of how the function reads it.</summary>
  public bool IsIntegerByUse { get; set; }

  /// <summary>
  /// Whether a parameter JSDoc states an integer is never assigned and read only as the argument of
  /// <c>BigInt(…)</c>, which makes the same <c>BigInt</c> of a Number and of a <c>BigInt</c>: it takes a
  /// <c>BigInt</c> argument as the integer it states, where that holds it (#2383).
  /// </summary>
  public bool IsBigIntOnly { get; set; }

  /// <summary>
  /// Whether a parameter JSDoc states an integer of up to 32 bits is read only under <c>ToInt32</c> or
  /// <c>ToUint32</c>, which see the low 32 bits of whatever integer a call passes: it is the 32-bit
  /// integer of its signedness, and takes any integer of up to 32 bits wrapped into it.
  /// </summary>
  public bool IsCoercedOnly { get; set; }

  /// <summary>
  /// Whether a parameter <see cref="IsCoercedOnly"/> also stands alone as a test, which sees whether it is
  /// zero: an integer wrapped into 32 bits is zero where it was, a fraction cut to an integer may not be.
  /// </summary>
  public bool IsTested { get; set; }

  /// <summary>For a <c>const</c> declared with <c>new C(…)</c>, that expression: the one object the variable holds (#1388); <see langword="null"/> for any other variable.</summary>
  public NewExpression? Creation { get; set; }

  /// <summary>For the key of a loop over <c>Object.keys(o)</c>, the object <c>o</c> (#1373); <see langword="null"/> for any other variable.</summary>
  public Node? KeysOf { get; set; }

  /// <summary>The first <c>Array.isArray</c> of the variable, which a function that requires an <c>Array</c> makes, or <c>concat</c> of it, which only an <c>Array</c> has (#2657); <see langword="null"/> for none.</summary>
  public Node? TestedAsArray { get; set; }

  /// <summary>Whether a call of the file has decided which array a parameter JSDoc states as <c>T[]</c> is (#1374).</summary>
  public bool IsShaped { get; set; }

  /// <summary>
  /// Whether a parameter without a JSDoc type, of a function whose callers are not all known, is used
  /// as an array: its type is then the type of the arrays the file itself passes to it.
  /// </summary>
  public bool IsArrayByCall { get; set; }

  /// <summary>Whether the parameter is one a method only stores into fields, which takes what the calls of the file pass rather than a double.</summary>
  public bool IsStoredByCall { get; set; }

  /// <summary>
  /// Whether JSDoc states a parameter as a function, <c>function(byte[]):void</c> (#1408): it takes the
  /// function values the calls of the file pass, and a function whose callers are not all known cannot
  /// be imported, since nothing makes a value of the type.
  /// </summary>
  public bool StatesFunction { get; init; }

  /// <summary>Whether the function compares the variable with <c>null</c>, or reads it through <c>??</c>: a parameter is then one null may reach.</summary>
  public bool ComparedWithNull { get; set; }

  /// <summary>Whether the function compares the variable with <c>undefined</c>: a parameter is then one undefined may reach.</summary>
  public bool ComparedWithUndefined { get; set; }

  /// <summary>
  /// Whether the function compares the variable with <c>null</c> or <c>undefined</c> by <c>===</c>, <c>!==</c>, <c>==</c> or
  /// <c>!=</c> (#2818): a parameter JSDoc states is then one a caller may pass either as, since a JSDoc type is a hint.
  /// </summary>
  public bool ComparedWithAbsent { get; set; }

  /// <summary>
  /// Whether the parameter is one JSDoc states of a function called from outside that a call of the file leaves out (#2828): the
  /// function keeps the contract it states, and the calls that leave it out call a copy for their shape, where it is undefined.
  /// </summary>
  public bool IsLeftOutByFile { get; set; }

  /// <summary>
  /// Whether a call of the file leaves the parameter out (#2407), so that undefined itself reaches it: a test of it for null alone is
  /// then no test for both absent values, as one of a parameter only null is passed for is (#2818, #2828).
  /// </summary>
  public bool IsLeftOut { get; set; }

  /// <summary>The variable in the IR, once the function is lowered.</summary>
  public IrLocal? Local { get; set; }

  /// <summary>Whether the variable is declared at the top level of the module, so that every function shares it.</summary>
  public bool IsGlobal { get; init; }

  /// <summary>The value the declaration of a variable of the module gives it, or <see langword="null"/>.</summary>
  public Node? Initializer { get; init; }

  /// <summary>Why a variable of the module cannot be imported, whoever uses it, or <see langword="null"/>.</summary>
  public string? Problem { get; set; }

  /// <summary>
  /// Whether the module exports the variable (#3783) - where it declares it, by name, or as a name of what a CommonJS or UMD module hands
  /// out - so that it is a member of the translation, read or not.
  /// </summary>
  public bool IsExported { get; set; }

  /// <summary>The global in the IR, once the variable of the module is lowered.</summary>
  public IrGlobal? Global { get; set; }

}

/// <summary>The ways a value reaches a place.</summary>
internal enum FlowKind {

  /// <summary>The value of the node is assigned to the variable: an initializer, or the right side of <c>=</c>.</summary>
  Assign,

  /// <summary>The node is a compound assignment to the variable.</summary>
  Compound,

  /// <summary>The node steps the variable with <c>++</c> or <c>--</c>.</summary>
  Step,

  /// <summary>The node is an assignment to an element of the array the variable holds.</summary>
  Store,

  /// <summary>The node is a call of <c>fill</c> on the variable: where it holds an Array, its value is stored into every element (#2500).</summary>
  Fill,

  /// <summary>The node is a call of <c>fill</c> on the array a field holds, the field <see cref="Flow.Source"/> reads (#4957).</summary>
  FieldFill,

  /// <summary>
  /// The node is a call of <c>fill</c> on an array an element of another holds - <c>rows[r].fill(null)</c> -, whose value the arrays of the
  /// holder hold; <see cref="Flow.Source"/> is the holder, a variable or a field (#4957).
  /// </summary>
  ElementFill,

  /// <summary>The node steps an element of the array the variable holds.</summary>
  StepElement,

  /// <summary>The node is an assignment to an element of the array a field holds, the field <see cref="Flow.Source"/> reads (#2438).</summary>
  FieldElement,

  /// <summary>The node steps an element of the array a field holds, the field <see cref="Flow.Source"/> reads (#4394).</summary>
  FieldStepElement,

  /// <summary>The node is a <c>return</c>.</summary>
  Return,

  /// <summary>The node is an argument of a call of a function of the file.</summary>
  Argument,

  /// <summary>The node is a property of a destructuring declaration: the variable gets the value of that key of the record the source holds.</summary>
  Field,

  /// <summary>The node is an assignment to a property of an object: a field, or the value of a setter.</summary>
  FieldStore,

  /// <summary>The node steps a field of an object.</summary>
  FieldStep,

  /// <summary>The node is <c>delete o.k</c>: the field of the key may hold undefined and lack the key from then on (#3834).</summary>
  Delete,

  /// <summary>The node is an argument of a call of a method on an object, whose class decides the method.</summary>
  MethodArgument,

  /// <summary>
  /// A change of the length of the array a variable holds - <c>push</c>, <c>pop</c>, <c>splice</c>, a
  /// write of <c>length</c> or at <c>a[a.length]</c> - which makes it a list and adds what is pushed
  /// or inserted to its elements (#1328).
  /// </summary>
  Grow,

  /// <summary>
  /// The key (<see cref="Flow.Index"/> 0) or the value (1) of an entry of a <c>Map</c> that a
  /// <c>for…of</c> destructures into a variable (#1328).
  /// </summary>
  Entry,

  /// <summary>
  /// A <see cref="Grow"/> of the array a field holds - <c>o.items.push(x)</c>, <c>this.buffer.length = 0</c>
  /// - whose class the type of the object says; <see cref="Flow.Source"/> is the member that names the field (#1365).
  /// </summary>
  FieldGrow,

  /// <summary>
  /// A <see cref="Grow"/> of an array an element of another holds - <c>rows[r].push(x)</c>, <c>this.rows[r].splice(i, 1)</c> - which makes
  /// the arrays of the holder lists; <see cref="Flow.Source"/> is the holder, a variable or a field (#2532). So does a write into
  /// a row of a variable, <c>rows[r][c] = x</c>, that is not proven inside the row (#2513).
  /// </summary>
  ElementGrow,

  /// <summary>The node is a call of a function value, whose arguments reach the parameters of every function the value may be.</summary>
  Invoke,

  /// <summary>The node is the value a generator yields - with <see cref="Flow.Index"/> 1 the iterable of a <c>yield*</c>, whose values it yields (#1327).</summary>
  Yield,

  /// <summary>
  /// The node is <c>r[key] = v</c> of the key of a loop over <c>Object.keys(o)</c>, <see cref="Flow.Source"/>
  /// the object <c>o</c>, <see cref="Flow.Target"/> the variable <c>r</c>: a key the class of <c>r</c> lacks
  /// becomes a field of the class synthesized for the object <c>r</c> holds (#1388).
  /// </summary>
  KeyedStore

}

/// <summary>One way a value reaches a variable, a result or a parameter of another function.</summary>
/// <param name="Kind">How.</param>
/// <param name="Node">The expression or statement, as <paramref name="Kind"/> says.</param>
/// <param name="Target">The variable, or <see langword="null"/> for a result and an argument.</param>
/// <param name="Callee">The function called, for an argument.</param>
/// <param name="Index">The position of an argument.</param>
/// <param name="Source">The record a destructuring declaration takes the value of a key of.</param>
internal sealed record Flow(FlowKind Kind, Node Node, Variable? Target = null, Candidate? Callee = null, int Index = 0, Node? Source = null) {

  /// <summary>Whether an argument is missing from the call, so that the parameter is <c>undefined</c> (#1322).</summary>
  public bool Missing { get; init; }

  /// <summary>The <c>Array.isArray</c> tests the flow lies behind, each with the side it needs (#2650).</summary>
  public IReadOnlyList<KindGuard> Guards { get; init; } = [];

}

/// <summary>A branch an <c>Array.isArray</c> (#2650), a <c>typeof</c> comparison (#2849) or the truth (#2912) of a variable guards.</summary>
/// <param name="Tested">The variable tested.</param>
/// <param name="Holds">Whether the branch runs where the test holds - the variable is an <c>Array</c>, or of the kind - or where it does not.</param>
/// <param name="Typeof">The kind a <c>typeof</c> comparison names, such as <c>number</c>; <see langword="null"/> for <c>Array.isArray</c>.</param>
/// <param name="Member">The member of the variable <c>typeof</c> tests, <c>length</c> of <c>typeof x.length</c> (#2912); <see langword="null"/> for the variable itself.</param>
/// <param name="Truth">Whether the test is the truth of the variable, <c>if (x)</c> (#2912).</param>
/// <param name="Parts">The guards of an <c>&amp;&amp;</c> or <c>||</c> of tests (#2912): the branch runs where all of them do, or any of them; <see langword="null"/> for a single test.</param>
/// <param name="All">Whether every one of <paramref name="Parts"/> runs the branch, or any one.</param>
internal sealed record KindGuard(Variable Tested, bool Holds, string? Typeof = null, string? Member = null, bool Truth = false, IReadOnlyList<KindGuard>? Parts = null, bool All = false);

/// <summary>A constant of the scope that encloses the functions: a number, or a table of numbers.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type of the value, an array type for a table.</param>
/// <param name="Constant">The constant in the IR.</param>
internal sealed record ModuleConstant(string Name, JsType Type, IrModuleConst Constant) {

  /// <summary>
  /// The declarator of the <c>const</c>, before which the module finds it in its temporal dead zone (#3841); <see langword="null"/>
  /// for a constant no declaration of the source makes.
  /// </summary>
  public Node? Declaration { get; init; }

}

/// <summary>What the inference knows about one function.</summary>
/// <param name="candidate">The function.</param>
internal sealed class FunctionModel(Candidate candidate) {

  /// <summary>The function.</summary>
  public Candidate Candidate { get; } = candidate;

  /// <summary>Why the function cannot be imported whatever its body is, or <see langword="null"/>.</summary>
  public Diagnostic? Problem { get; set; }

  /// <summary>The parameters, in call order.</summary>
  public List<Variable> Parameters { get; } = [];

  /// <summary>The declared locals, in source order.</summary>
  public List<Variable> Locals { get; } = [];

  /// <summary>The variable or constant every identifier of the body names; an identifier that names neither is not in it.</summary>
  public Dictionary<Node, object> Bindings { get; } = [];

  /// <summary>The declarations that the scoping rules refuse, each with what it is.</summary>
  public Dictionary<Node, string> Refused { get; } = [];

  /// <summary>The names the var declarations of the body declare (#3685).</summary>
  public VarNames Vars { get; set; } = VarNames.None;

  /// <summary>
  /// Whether a var of the function, or of one around it, declares a name (#3685). Where the scope has no such variable, the
  /// name still is that of the var, whose value is not followed there, and none of the module.
  /// </summary>
  public bool IsVar(string name) => this.Vars.Declares(name) || this.Candidate.Parent?.IsVar(name) == true;

  /// <summary>The names of var declarations that declare a variable again, which are assignments to it or nothing (#3685).</summary>
  public HashSet<Identifier> Redeclared { get; } = [];

  /// <summary>How values reach the variables, the result and the parameters of called functions.</summary>
  public List<Flow> Flows { get; } = [];

  /// <summary>The branch each <c>if</c> and each <c>?:</c> of a specialisation takes that a test of its own parameter decides (#2744, #4759): the other never runs.</summary>
  public Dictionary<Node, bool> Taken { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>The <c>if</c> statements of <see cref="Taken"/> whose branch leaves the block, so that what stands behind them in it never runs (#4759).</summary>
  public HashSet<Statement> Closing { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>The branch of a <c>?:</c> that always runs, as a test of the parameter of a specialisation decides it; <see langword="null"/> for any other node.</summary>
  public Expression? Chosen(Node node)
    => node is ConditionalExpression choice && this.Taken.TryGetValue(choice, out var decided) ? decided ? choice.Consequent : choice.Alternate : null;

  /// <summary>The variables that stand alone as the test of an <c>if</c>, a <c>while</c>, a <c>do</c> or a <c>for</c>: only whether they are zero is read there.</summary>
  public HashSet<Identifier> Tests { get; } = [];

  /// <summary>
  /// The counters of the <c>for</c> loops of the body, by their update (#2398): <c>for (let i = s; i &lt; b; i++)</c>
  /// and the forms that count down, whose variable nothing but the update writes, and <c>i += c</c> or <c>i -= c</c> by a
  /// positive integer literal (#3196).
  /// </summary>
  public Dictionary<Expression, LoopCounter> Counters { get; } = [];

  /// <summary>
  /// The element reads of the array destructuring declarations of the body (#2524), by the name each declares:
  /// <c>const [a, b] = s</c> reads <c>s[0]</c> into <c>a</c> and <c>s[1]</c> into <c>b</c>.
  /// </summary>
  public Dictionary<Identifier, MemberExpression> Elements { get; } = [];

  /// <summary>The functions of the file the body calls, each once.</summary>
  public List<Candidate> Callees { get; } = [];

  /// <summary>The classes of the file the body makes objects of with <c>new</c> (#2931).</summary>
  public HashSet<ClassModel> Made { get; } = [];

  /// <summary>The functions nested in the body - arrows, function expressions, function declarations - by their node.</summary>
  public Dictionary<Node, Candidate> Nested { get; } = [];

  /// <summary>The names of functions of the file the body uses as values, by the identifier or the member expression of an object of functions.</summary>
  public Dictionary<Node, Candidate> FunctionValues { get; } = [];

  /// <summary>The assignments of <c>null</c> another assignment takes its value from, <c>b = null</c> of <c>a = b = null</c>: their value is <c>null</c>, whatever the place holds (#3711).</summary>
  public HashSet<Node> NullLinks { get; } = [];

  /// <summary>The type JSDoc states for the result, one for all methods of a slot, or <see langword="null"/>.</summary>
  public IrType? DeclaredResult { get; set; }

  /// <summary>
  /// The type JSDoc states for the result as the values it admits, or that of the method it overrides or
  /// that overrides it, or <see langword="null"/>: a list returned where it states integer elements takes
  /// them where its whole doubles fit (#1413).
  /// </summary>
  public JsType? StatedResult { get; set; }

  /// <summary>The type of every value the function returns; undefined when it returns none.</summary>
  public JsType Result { get; set; } = JsType.Unknown;

  /// <summary>
  /// The type of what the function's own <c>return</c>s give, without what the overrides of its slot join into <see cref="Result"/>:
  /// a getter that gives another type than the one it replaces leaves the slot by it (#4158).
  /// </summary>
  public JsType Returned { get; set; } = JsType.Unknown;

  /// <summary>
  /// Whether the function returns an Array no element had reached, which a caller stored into a place its elements are stored
  /// through (#2632): it returns the array of the place, whatever the place grows to.
  /// </summary>
  public bool IsFilledThrough { get; set; }

  /// <summary>The <c>return</c> that decided the type of the result.</summary>
  public Node? ResultEvidence { get; set; }

  /// <summary>Whether the function is visible outside the module, so that its callers are not all known.</summary>
  public bool IsPublic { get; set; }

  /// <summary>The type of the result in the IR.</summary>
  public IrType ReturnType {
    get {
      // A function that only ever returns null - a getter of a seed that cannot be read back - returns the
      // reference type JSDoc states, of which null is a value (#1365).
      if (this.Result is { Kind: JsKind.Null } && (this.StatedResult?.Ir ?? this.DeclaredResult) is { IsNullable: true } reference)
        return reference;

      var inferred = this.Result.Ir ?? IrType.Void;
      // A result keeps its own type whatever @returns states: an uncoerced sum is the double node returns (#1416).
      return this.DeclaredResult is { } declared && Holds(declared, inferred) ? declared : inferred;
    }
  }

  /// <summary>Whether a stated type holds every value of an inferred one, so that stating it changes no value.</summary>
  private static bool Holds(IrType declared, IrType inferred)
    => declared == inferred
      || (inferred == IrType.F32 && declared == IrType.F64)
      || (inferred.IsInteger && !inferred.IsLong && (declared == IrType.F64 || (declared.IsInteger && !declared.IsLong && IrOperators.Contains(declared, inferred))));

}

/// <summary>
/// The counter of a <c>for</c> loop (#2398): the variable its declaration starts at <paramref name="Start"/>,
/// its test bounds by <paramref name="Bound"/> before every pass and its update alone steps by <paramref name="By"/>.
/// </summary>
/// <param name="Start">The value the declaration gives the counter.</param>
/// <param name="Bound">The other operand of the test.</param>
/// <param name="Up">Whether the update increments; the test is then <c>&lt;</c> or <c>&lt;=</c>, otherwise <c>&gt;</c> or <c>&gt;=</c>.</param>
/// <param name="Inclusive">Whether the test admits the bound itself: <c>&lt;=</c> or <c>&gt;=</c>.</param>
/// <param name="Variable">The counter.</param>
/// <param name="By">The amount of a step: 1 for <c>++</c> and <c>--</c>, the literal of <c>+=</c> or <c>-=</c> (#3196).</param>
internal sealed record LoopCounter(Expression Start, Expression Bound, bool Up, bool Inclusive, Variable Variable, long By);
